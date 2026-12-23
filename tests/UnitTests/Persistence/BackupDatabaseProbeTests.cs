using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class BackupDatabaseProbeTests
{
    [Fact]
    public void Constructor_Throws_WhenContextFactoryNull()
    {
        Assert.Throws<ArgumentNullException>(() => new BackupDatabaseProbe(null!));
    }

    [Fact]
    public async Task InspectAsync_ReturnsEmpty_WhenNoMigrationsApplied()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = CreateOptions(connection);
        await using (var context = new GatewayDbContext(options))
        {
            await context.Database.EnsureCreatedAsync();
        }

        var probe = new BackupDatabaseProbe(new SharedContextFactory(options));

        var state = await probe.InspectAsync(CancellationToken.None);

        Assert.True(state.IsEmpty);
        Assert.Null(state.MigrationVersion);
    }

    [Fact]
    public async Task InspectAsync_ReportsNonEmptyAndLatestMigration_WhenRowsExist()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = CreateOptions(connection);
        await using (var context = new GatewayDbContext(options))
        {
            await context.Database.EnsureCreatedAsync();
            context.DicomObjects.Add(CreateDicomObject());
            await context.SaveChangesAsync();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE \"__EFMigrationsHistory\" (\"MigrationId\" TEXT NOT NULL PRIMARY KEY, \"ProductVersion\" TEXT NOT NULL)");
            await context.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES "
                + "('20261220053914_InitialCreate', '10.0.16'), "
                + "('20261222144350_AddAlertEvents', '10.0.16')");
        }

        var probe = new BackupDatabaseProbe(new SharedContextFactory(options));

        var state = await probe.InspectAsync(CancellationToken.None);

        Assert.False(state.IsEmpty);
        Assert.Equal("20261222144350_AddAlertEvents", state.MigrationVersion);
    }

    [Fact]
    public async Task ListObjectIndexAsync_ReturnsDicomObjectEntries()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = CreateOptions(connection);
        var item = CreateDicomObject();
        await using (var context = new GatewayDbContext(options))
        {
            await context.Database.EnsureCreatedAsync();
            context.DicomObjects.Add(item);
            await context.SaveChangesAsync();
        }

        var probe = new BackupDatabaseProbe(new SharedContextFactory(options));

        var entries = await probe.ListObjectIndexAsync(CancellationToken.None);

        var entry = Assert.Single(entries);
        Assert.Equal(item.Id, entry.ObjectId);
        Assert.Equal(item.FilePath, entry.RelativePath);
        Assert.Equal(item.Checksum, entry.Checksum);
    }

    private static DbContextOptions<GatewayDbContext> CreateOptions(SqliteConnection connection)
    {
        return new DbContextOptionsBuilder<GatewayDbContext>()
            .UseSqlite(connection)
            .Options;
    }

    private static DicomObject CreateDicomObject()
    {
        return new DicomObject
        {
            Id = Guid.NewGuid(),
            SopInstanceUid = "1.2.840.10008.1.2.3.1",
            SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
            StudyUid = "1.2.840.10008.1.2.3.2",
            SeriesUid = "1.2.840.10008.1.2.3.3",
            Modality = "OT",
            FilePath = "spool/objects/aa/bb",
            Size = 128,
            Checksum = new string('a', 64),
            RoutingStatus = RoutingStatus.Pending,
        };
    }

    private sealed class SharedContextFactory(DbContextOptions<GatewayDbContext> options)
        : IDbContextFactory<GatewayDbContext>
    {
        public GatewayDbContext CreateDbContext()
        {
            return new GatewayDbContext(options);
        }
    }
}
