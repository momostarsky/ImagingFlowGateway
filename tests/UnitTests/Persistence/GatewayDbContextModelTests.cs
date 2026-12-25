using ImagingFlow.Gateway.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class GatewayDbContextModelTests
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

    private static GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres("Host=localhost;Database=imagingflow_gateway;Username=imagingflow;Password=secret")
            .Options;

        return new GatewayDbContext(options);
    }

    [Fact]
    public void Model_ContainsAllExpectedTables()
    {
        using var context = CreateContext();

        var tables = context.Model.GetEntityTypes()
            .Select(entityType => entityType.GetTableName())
            .Where(name => name is not null)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(ExpectedTables, tables);
    }

    [Fact]
    public void Model_ContainsAllExpectedDbSets()
    {
        using var context = CreateContext();

        Assert.Equal(25, context.Model.GetEntityTypes().Count());
        Assert.NotNull(context.AppUsers);
        Assert.NotNull(context.ApiTokens);
        Assert.NotNull(context.DicomNodes);
        Assert.NotNull(context.RouteRules);
        Assert.NotNull(context.DicomObjects);
        Assert.NotNull(context.TransferJobs);
        Assert.NotNull(context.TransferAttempts);
        Assert.NotNull(context.AuditEvents);
        Assert.NotNull(context.SystemSettings);
        Assert.NotNull(context.StorageVolumes);
        Assert.NotNull(context.StorageObjects);
        Assert.NotNull(context.StorageProtectionEvents);
        Assert.NotNull(context.ArchiveJobs);
        Assert.NotNull(context.ArchiveAttempts);
        Assert.NotNull(context.ArchiveCopies);
        Assert.NotNull(context.CleanupJobs);
        Assert.NotNull(context.CleanupRecords);
        Assert.NotNull(context.StoragePolicies);
        Assert.NotNull(context.DeidentificationProfiles);
        Assert.NotNull(context.ResearchQueries);
        Assert.NotNull(context.ExportJobs);
        Assert.NotNull(context.ExportItems);
        Assert.NotNull(context.DeidentMappings);
        Assert.NotNull(context.ExportCleanupRecords);
        Assert.NotNull(context.AlertEvents);
    }

    [Theory]
    [InlineData("dicom_node", "id", "uuid")]
    [InlineData("dicom_node", "ae_title", "character varying(16)")]
    [InlineData("route_rule", "conditions", "jsonb")]
    [InlineData("route_rule", "destination_ids", "uuid[]")]
    [InlineData("dicom_object", "sop_instance_uid", "character varying(64)")]
    [InlineData("dicom_object", "routing_status", "character varying(16)")]
    [InlineData("dicom_object", "route_rule_id", "uuid")]
    [InlineData("transfer_job", "status", "character varying(16)")]
    [InlineData("transfer_job", "lease_owner", "character varying(200)")]
    [InlineData("transfer_job", "lease_expires_at", "timestamp with time zone")]
    [InlineData("transfer_job", "last_error_code", "character varying(64)")]
    [InlineData("transfer_job", "last_error_message", "text")]
    [InlineData("transfer_job", "status_changed_at", "timestamp with time zone")]
    [InlineData("transfer_job", "created_at", "timestamp with time zone")]
    [InlineData("transfer_job", "route_rule_id", "uuid")]
    [InlineData("transfer_job", "route_snapshot_hash", "character varying(128)")]
    [InlineData("transfer_attempt", "result", "character varying(16)")]
    [InlineData("audit_event", "outcome", "character varying(16)")]
    [InlineData("storage_volume", "kind", "character varying(16)")]
    [InlineData("storage_object", "local_storage_status", "character varying(16)")]
    [InlineData("storage_object", "archive_status", "character varying(16)")]
    [InlineData("cleanup_job", "mode", "character varying(32)")]
    [InlineData("storage_protection_event", "event_type", "character varying(32)")]
    [InlineData("storage_protection_event", "occurred_at", "timestamp with time zone")]
    [InlineData("archive_job", "status", "character varying(16)")]
    [InlineData("archive_attempt", "result", "character varying(16)")]
    [InlineData("archive_copy", "status", "character varying(16)")]
    [InlineData("cleanup_job", "status", "character varying(16)")]
    [InlineData("deidentification_profile", "profile_type", "character varying(32)")]
    [InlineData("deidentification_profile", "option_flags", "jsonb")]
    [InlineData("research_query", "filter_expression", "jsonb")]
    [InlineData("export_job", "status", "character varying(16)")]
    [InlineData("export_item", "status", "character varying(16)")]
    [InlineData("export_item", "validation_result", "jsonb")]
    [InlineData("deident_mapping", "entity_type", "character varying(16)")]
    [InlineData("alert_event", "id", "uuid")]
    [InlineData("alert_event", "alert_type", "character varying(64)")]
    [InlineData("alert_event", "dedup_key", "character varying(200)")]
    [InlineData("alert_event", "severity", "character varying(16)")]
    [InlineData("alert_event", "message", "text")]
    [InlineData("alert_event", "status", "character varying(32)")]
    [InlineData("alert_event", "triggered_at", "timestamp with time zone")]
    public void Model_MapsColumnNamesAndTypes(string tableName, string columnName, string expectedColumnType)
    {
        using var context = CreateContext();

        var entityType = context.Model.GetEntityTypes()
            .Single(type => type.GetTableName() == tableName);
        var property = entityType.GetProperties()
            .Single(prop => prop.GetColumnName() == columnName);

        Assert.Equal(expectedColumnType, property.GetColumnType());
    }

    [Theory]
    [InlineData("dicom_node", "role")]
    [InlineData("transfer_job", "status")]
    [InlineData("transfer_attempt", "result")]
    [InlineData("audit_event", "outcome")]
    [InlineData("storage_volume", "kind")]
    [InlineData("storage_volume", "status")]
    [InlineData("storage_object", "local_storage_status")]
    [InlineData("storage_object", "archive_status")]
    [InlineData("archive_job", "status")]
    [InlineData("archive_attempt", "result")]
    [InlineData("archive_copy", "status")]
    [InlineData("cleanup_job", "status")]
    [InlineData("cleanup_job", "mode")]
    [InlineData("storage_protection_event", "event_type")]
    [InlineData("deidentification_profile", "profile_type")]
    [InlineData("export_job", "status")]
    [InlineData("export_item", "status")]
    [InlineData("deident_mapping", "entity_type")]
    [InlineData("dicom_object", "routing_status")]
    public void Model_ConvertsEnumsToStrings(string tableName, string columnName)
    {
        using var context = CreateContext();

        var entityType = context.Model.GetEntityTypes()
            .Single(type => type.GetTableName() == tableName);
        var property = entityType.GetProperties()
            .Single(prop => prop.GetColumnName() == columnName);

        var converter = property.GetTypeMapping().Converter;
        Assert.NotNull(converter);
        Assert.Equal(typeof(string), converter!.ProviderClrType);
    }

    [Theory]
    [InlineData("dicom_object", "sop_instance_uid", true)]
    [InlineData("storage_volume", "path", true)]
    [InlineData("storage_object", "object_id", true)]
    [InlineData("dicom_object", "study_uid", false)]
    [InlineData("transfer_job", "status", false)]
    [InlineData("transfer_job", "lease_expires_at", false)]
    [InlineData("transfer_job", "destination_id", false)]
    [InlineData("audit_event", "timestamp", false)]
    public void Model_DefinesExpectedIndexes(string tableName, string columnName, bool expectedUnique)
    {
        using var context = CreateContext();

        var entityType = context.Model.GetEntityTypes()
            .Single(type => type.GetTableName() == tableName);
        var index = entityType.GetIndexes()
            .Single(candidate => candidate.Properties.Any(property => property.GetColumnName() == columnName));

        Assert.Equal(expectedUnique, index.IsUnique);
    }

    [Fact]
    public void Model_DefinesCompositeUniqueIndexes()
    {
        using var context = CreateContext();

        AssertHasUniqueIndex(context, "archive_copy", "object_id", "volume_id");
        AssertHasUniqueIndex(context, "deidentification_profile", "name", "version");
        AssertHasUniqueIndex(context, "export_item", "export_job_id", "object_id");
        AssertHasUniqueIndex(context, "deident_mapping", "export_job_id", "entity_type", "source_key");
    }

    [Fact]
    public void Model_DefinesExpectedForeignKeys()
    {
        using var context = CreateContext();

        AssertForeignKey(context, "transfer_job", "object_id", "dicom_object", DeleteBehavior.Restrict);
        AssertForeignKey(context, "transfer_job", "destination_id", "dicom_node", DeleteBehavior.Restrict);
        AssertForeignKey(context, "transfer_attempt", "job_id", "transfer_job", DeleteBehavior.Cascade);
        AssertForeignKey(context, "storage_object", "object_id", "dicom_object", DeleteBehavior.Restrict);
        AssertForeignKey(context, "archive_attempt", "archive_job_id", "archive_job", DeleteBehavior.Cascade);
        AssertForeignKey(context, "archive_attempt", "object_id", "dicom_object", DeleteBehavior.Restrict);
        AssertForeignKey(context, "archive_copy", "object_id", "dicom_object", DeleteBehavior.Restrict);
        AssertForeignKey(context, "archive_copy", "volume_id", "storage_volume", DeleteBehavior.Restrict);
        AssertForeignKey(context, "export_job", "query_id", "research_query", DeleteBehavior.Restrict);
        AssertForeignKey(context, "export_job", "profile_id", "deidentification_profile", DeleteBehavior.Restrict);
        AssertForeignKey(context, "export_item", "export_job_id", "export_job", DeleteBehavior.Cascade);
        AssertForeignKey(context, "export_item", "object_id", "dicom_object", DeleteBehavior.Restrict);
        AssertForeignKey(context, "deident_mapping", "export_job_id", "export_job", DeleteBehavior.Cascade);
    }

    [Fact]
    public void Model_DefinesPrimaryKeysForAllTables()
    {
        using var context = CreateContext();

        foreach (var entityType in context.Model.GetEntityTypes())
        {
            var primaryKey = entityType.FindPrimaryKey();
            Assert.NotNull(primaryKey);
            Assert.NotEmpty(primaryKey.Properties);
        }
    }

    [Fact]
    public void UseGatewayPostgres_ThrowsForBlankConnectionString()
    {
        var optionsBuilder = new DbContextOptionsBuilder<GatewayDbContext>();

        Assert.Throws<ArgumentException>(() => optionsBuilder.UseGatewayPostgres(" "));
    }

    [Fact]
    public void UseGatewayPostgres_ThrowsForNullBuilder()
    {
        Assert.Throws<ArgumentNullException>(
            () => GatewayDbContextOptionsExtensions.UseGatewayPostgres<GatewayDbContext>(null!, "Host=localhost"));
    }

    [Fact]
    public void DesignTimeFactory_UsesEnvironmentVariable_WhenProvided()
    {
        var previous = Environment.GetEnvironmentVariable(GatewayDbContextFactory.ConnectionStringEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(
                GatewayDbContextFactory.ConnectionStringEnvironmentVariable,
                "Host=db.internal;Database=imagingflow_gateway;Username=imagingflow;Password=secret");

            var factory = new GatewayDbContextFactory();
            using var context = factory.CreateDbContext([]);

            Assert.Contains("db.internal", context.Database.GetConnectionString(), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                GatewayDbContextFactory.ConnectionStringEnvironmentVariable,
                previous);
        }
    }

    [Fact]
    public void DesignTimeFactory_FallsBackToDefaultConnectionString()
    {
        var previous = Environment.GetEnvironmentVariable(GatewayDbContextFactory.ConnectionStringEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(GatewayDbContextFactory.ConnectionStringEnvironmentVariable, null);

            var factory = new GatewayDbContextFactory();
            using var context = factory.CreateDbContext([]);

            Assert.Equal(
                GatewayDbContextFactory.DefaultDesignTimeConnectionString,
                context.Database.GetConnectionString());
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                GatewayDbContextFactory.ConnectionStringEnvironmentVariable,
                previous);
        }
    }

    private static void AssertHasUniqueIndex(GatewayDbContext context, string tableName, params string[] columnNames)
    {
        var entityType = context.Model.GetEntityTypes()
            .Single(type => type.GetTableName() == tableName);
        var index = entityType.GetIndexes()
            .Single(candidate => candidate.IsUnique
                && candidate.Properties.Select(property => property.GetColumnName()).SequenceEqual(columnNames));

        Assert.True(index.IsUnique);
    }

    private static void AssertForeignKey(
        GatewayDbContext context,
        string tableName,
        string columnName,
        string principalTableName,
        DeleteBehavior expectedDeleteBehavior)
    {
        var entityType = context.Model.GetEntityTypes()
            .Single(type => type.GetTableName() == tableName);
        var foreignKey = entityType.GetForeignKeys()
            .Single(key => key.Properties.Any(property => property.GetColumnName() == columnName));

        Assert.Equal(principalTableName, foreignKey.PrincipalEntityType.GetTableName());
        Assert.Equal(expectedDeleteBehavior, foreignKey.DeleteBehavior);
    }
}
