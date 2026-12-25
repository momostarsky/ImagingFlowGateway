using System.Data.Common;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace ImagingFlow.Gateway.IntegrationTests.Persistence;

public sealed class PostgresContainerFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:16-alpine")
        .WithDatabase("imagingflow_gateway")
        .WithUsername("imagingflow")
        .WithPassword("imagingflow")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public string ContainerId => _container.Id;

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

public sealed class GatewayMigrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly string[] ExpectedTables =
    [
        "alert_event",
        "api_token",
        "app_user",
        "archive_attempt",
        "archive_copy",
        "archive_job",
        "audit_event",
        "cleanup_job",
        "cleanup_record",
        "deident_mapping",
        "deidentification_profile",
        "dicom_node",
        "dicom_object",
        "export_cleanup_record",
        "export_item",
        "export_job",
        "research_query",
        "route_rule",
        "storage_object",
        "storage_policy",
        "storage_protection_event",
        "storage_volume",
        "system_setting",
        "transfer_attempt",
        "transfer_job",
    ];

    private static readonly string[] ReservedTables =
    [
        "archive_attempt",
        "archive_copy",
        "archive_job",
        "cleanup_job",
        "deidentification_profile",
        "deident_mapping",
        "export_cleanup_record",
        "export_item",
        "export_job",
        "research_query",
        "storage_policy",
    ];

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;

        return new GatewayDbContext(options);
    }

    [Fact]
    public async Task CleanDatabase_MigratesSuccessfully_AndCreatesAllTables()
    {
        await using var context = CreateContext();

        await context.Database.MigrateAsync();

        var tables = await GetPublicTableNamesAsync(context);
        Assert.Equal(ExpectedTables, tables);

        var appliedMigrations = await context.Database.GetAppliedMigrationsAsync();
        Assert.Contains(appliedMigrations, id => id.EndsWith("_InitialCreate", StringComparison.Ordinal));
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Migrate_IsIdempotent_WhenAppliedTwice()
    {
        await using var context = CreateContext();

        await context.Database.MigrateAsync();
        var firstApplied = (await context.Database.GetAppliedMigrationsAsync()).ToArray();

        await context.Database.MigrateAsync();
        var secondApplied = (await context.Database.GetAppliedMigrationsAsync()).ToArray();

        Assert.Equal(firstApplied, secondApplied);
        Assert.Equal(9, secondApplied.Length);
        Assert.Contains(secondApplied, id => id.EndsWith("_AddStorageLifecycleSchema", StringComparison.Ordinal));
        Assert.Contains(secondApplied, id => id.EndsWith("_AddStorageProtectionSchema", StringComparison.Ordinal));
        Assert.Contains(secondApplied, id => id.EndsWith("_AddTransferJobStateMachine", StringComparison.Ordinal));
        Assert.Contains(secondApplied, id => id.EndsWith("_AddRoutingDecisionPersistence", StringComparison.Ordinal));
        Assert.Contains(secondApplied, id => id.EndsWith("_AddAuthPersistence", StringComparison.Ordinal));
        Assert.Contains(secondApplied, id => id.EndsWith("_AddAlertEvents", StringComparison.Ordinal));
        Assert.Contains(secondApplied, id => id.EndsWith("_AddDicomNodeUseTls", StringComparison.Ordinal));
        Assert.Contains(secondApplied, id => id.EndsWith("_M6ResearchSchema", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ModelSnapshot_MatchesCurrentModel()
    {
        await using var context = CreateContext();

        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task InitialMigration_IsForwardOnly_WithoutDestructiveOperations()
    {
        await using var context = CreateContext();

        var migrationsAssembly = context.GetService<IMigrationsAssembly>();
        var migrationIds = context.Database.GetMigrations().ToArray();
        Assert.Contains(migrationIds, id => id.EndsWith("_InitialCreate", StringComparison.Ordinal));
        Assert.Contains(migrationIds, id => id.EndsWith("_AddStorageProtectionSchema", StringComparison.Ordinal));
        Assert.Contains(migrationIds, id => id.EndsWith("_AddTransferJobStateMachine", StringComparison.Ordinal));
        Assert.Contains(migrationIds, id => id.EndsWith("_AddAuthPersistence", StringComparison.Ordinal));
        Assert.Contains(migrationIds, id => id.EndsWith("_AddAlertEvents", StringComparison.Ordinal));
        Assert.Contains(migrationIds, id => id.EndsWith("_AddDicomNodeUseTls", StringComparison.Ordinal));
        Assert.Contains(migrationIds, id => id.EndsWith("_AddStorageLifecycleSchema", StringComparison.Ordinal));
        Assert.Contains(migrationIds, id => id.EndsWith("_M6ResearchSchema", StringComparison.Ordinal));

        var allUpOperations = new List<MigrationOperation>();
        foreach (var migrationId in migrationIds)
        {
            var migration = migrationsAssembly.CreateMigration(
                migrationsAssembly.Migrations[migrationId],
                context.Database.ProviderName!);
            allUpOperations.AddRange(migration.UpOperations);
        }

        var destructiveOperations = allUpOperations
            .Where(operation => operation is DropTableOperation
                or DropColumnOperation
                or DropIndexOperation
                or AlterColumnOperation
                or DeleteDataOperation)
            .ToArray();

        Assert.Empty(destructiveOperations);
        Assert.Contains(allUpOperations, operation => operation is CreateTableOperation);
    }

    [Fact]
    public async Task ReservedTables_ExistAndAreEmpty_AfterMigration()
    {
        await using var context = CreateContext();
        await context.Database.MigrateAsync();

        var tables = await GetPublicTableNamesAsync(context);
        foreach (var table in ReservedTables)
        {
            Assert.Contains(table, tables);
        }

        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();

        foreach (var table in ReservedTables)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
            var count = Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(0, count);
        }
    }

    [Fact]
    public async Task Upgrade_ReapplyingMigrations_PreservesExistingData()
    {
        await using var context = CreateContext();
        await context.Database.MigrateAsync();

        var node = new DicomNode
        {
            Name = "Existing Node",
            AeTitle = "EXISTING",
            Host = "127.0.0.1",
            Port = 11112,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        };
        context.DicomNodes.Add(node);
        await context.SaveChangesAsync();

        await context.Database.MigrateAsync();

        await using var verificationContext = CreateContext();
        var persisted = await verificationContext.DicomNodes.SingleAsync(candidate => candidate.Id == node.Id);
        Assert.Equal("EXISTING", persisted.AeTitle);
        Assert.Equal(DicomNodeRole.Remote, persisted.Role);
    }

    [Fact]
    public async Task EnumJsonbAndUuidArray_RoundTripThroughPostgres()
    {
        await using var context = CreateContext();
        await context.Database.MigrateAsync();

        var destinationId = Guid.NewGuid();
        var rule = new RouteRule
        {
            Priority = 10,
            Conditions = "{\"modality\":\"CT\"}",
            DestinationIds = [destinationId],
            Enabled = true,
        };
        context.RouteRules.Add(rule);
        await context.SaveChangesAsync();

        await using var verificationContext = CreateContext();
        var persisted = await verificationContext.RouteRules.SingleAsync(candidate => candidate.Id == rule.Id);
        using var conditions = System.Text.Json.JsonDocument.Parse(persisted.Conditions);
        Assert.Equal("CT", conditions.RootElement.GetProperty("modality").GetString());
        Assert.Equal([destinationId], persisted.DestinationIds);
    }

    private static async Task<string[]> GetPublicTableNamesAsync(GatewayDbContext context)
    {
        DbConnection connection = context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
        }

        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE' AND table_name <> '__EFMigrationsHistory' ORDER BY table_name";

        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tables.Add(reader.GetString(0));
        }

        return [.. tables];
    }
}
