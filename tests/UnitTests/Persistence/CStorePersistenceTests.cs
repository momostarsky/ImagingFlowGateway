using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class CStorePersistenceTests
{
    private static readonly CStoreMetadata Metadata = new(
        "1.2.3.4",
        "1.2.840.10008.5.1.4.1.1.7",
        "1.2.3",
        "1.2.3.1",
        "CT",
        "Head",
        "1.2.840.10008.1.2.1",
        "SCU");

    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new CStorePersistence(null!));
    }

    [Fact]
    public async Task PersistAsync_CreatesObjectStorageJobsAndAudit()
    {
        await using var database = new InMemoryGatewayDatabase();
        var persistence = new CStorePersistence(database);
        var objectId = Guid.NewGuid();
        var destinationA = Guid.NewGuid();
        var destinationB = Guid.NewGuid();
        var routeRuleId = Guid.NewGuid();

        var result = await persistence.PersistAsync(
            new PersistedObjectData(objectId, Metadata, "spool/objects/ab/cd/x.dcm", 1024, "ABCDEF", [destinationA, destinationB], routeRuleId, "SNAP-HASH"),
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(objectId, result.ObjectId);
        Assert.Equal(2, result.JobCount);

        await using var context = database.CreateDbContext();
        var dicomObject = await context.DicomObjects.SingleAsync();
        Assert.Equal(objectId, dicomObject.Id);
        Assert.Equal(RoutingStatus.Routed, dicomObject.RoutingStatus);
        Assert.Equal(routeRuleId, dicomObject.RouteRuleId);
        Assert.Equal(Metadata.SopInstanceUid, dicomObject.SopInstanceUid);
        Assert.Equal(Metadata.SopClassUid, dicomObject.SopClassUid);
        Assert.Equal(Metadata.StudyInstanceUid, dicomObject.StudyUid);
        Assert.Equal(Metadata.SeriesInstanceUid, dicomObject.SeriesUid);
        Assert.Equal(Metadata.Modality, dicomObject.Modality);
        Assert.Equal("spool/objects/ab/cd/x.dcm", dicomObject.FilePath);
        Assert.Equal(1024, dicomObject.Size);
        Assert.Equal("ABCDEF", dicomObject.Checksum);
        Assert.Equal("SCU", dicomObject.SourceAeTitle);

        var storageObject = await context.StorageObjects.SingleAsync();
        Assert.Equal(objectId, storageObject.ObjectId);
        Assert.Equal("spool/objects/ab/cd/x.dcm", storageObject.LocalPath);
        Assert.Equal(1024, storageObject.LocalSize);
        Assert.Equal("SHA-256", storageObject.ChecksumAlgorithm);
        Assert.Equal("ABCDEF", storageObject.ChecksumValue);
        Assert.Equal(LocalStorageStatus.Persisted, storageObject.LocalStorageStatus);
        Assert.Equal(ArchiveStatus.NotArchived, storageObject.ArchiveStatus);

        var jobs = await context.TransferJobs.ToListAsync();
        Assert.Equal(2, jobs.Count);
        Assert.All(jobs, job =>
        {
            Assert.Equal(objectId, job.ObjectId);
            Assert.Equal(TransferJobStatus.Pending, job.Status);
            Assert.Equal(0, job.Attempts);
            Assert.Null(job.NextRetryAt);
            Assert.Equal(routeRuleId, job.RouteRuleId);
            Assert.Equal("SNAP-HASH", job.RouteSnapshotHash);
        });
        Assert.Equal(
            new[] { destinationA, destinationB }.OrderBy(id => id).ToArray(),
            jobs.Select(job => job.DestinationId).OrderBy(id => id).ToArray());

        var audit = await context.AuditEvents.SingleAsync();
        Assert.Equal("C_STORE_RECEIVED", audit.Action);
        Assert.Equal(AuditOutcome.Success, audit.Outcome);
        Assert.Equal($"dicom_object:{objectId:D}", audit.Resource);
    }

    [Fact]
    public async Task PersistAsync_PersistsObjectWithoutJobs_WhenNoRoute()
    {
        await using var database = new InMemoryGatewayDatabase();
        var persistence = new CStorePersistence(database);
        var objectId = Guid.NewGuid();

        var result = await persistence.PersistAsync(
            new PersistedObjectData(objectId, Metadata, "spool/objects/ab/cd/no-route.dcm", 1024, "ABCDEF", [], Guid.NewGuid(), "IGNORED-HASH"),
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(0, result.JobCount);

        await using var context = database.CreateDbContext();
        var dicomObject = await context.DicomObjects.SingleAsync();
        Assert.Equal(objectId, dicomObject.Id);
        Assert.Equal(RoutingStatus.NoRoute, dicomObject.RoutingStatus);
        Assert.Null(dicomObject.RouteRuleId);

        var storageObject = await context.StorageObjects.SingleAsync();
        Assert.Equal(objectId, storageObject.ObjectId);
        Assert.Equal(LocalStorageStatus.Persisted, storageObject.LocalStorageStatus);
        Assert.Equal(0, await context.TransferJobs.CountAsync());

        var audit = await context.AuditEvents.SingleAsync();
        Assert.Equal("C_STORE_RECEIVED", audit.Action);
        Assert.Equal(AuditOutcome.Success, audit.Outcome);
    }

    [Fact]
    public async Task PersistAsync_Fails_WhenSopInstanceUidAlreadyExists()
    {
        await using var database = new InMemoryGatewayDatabase();
        var persistence = new CStorePersistence(database);
        var first = await persistence.PersistAsync(
            new PersistedObjectData(Guid.NewGuid(), Metadata, "spool/objects/ab/cd/x.dcm", 1024, "ABCDEF", [Guid.NewGuid()], null),
            CancellationToken.None);
        Assert.True(first.Success);

        var second = await persistence.PersistAsync(
            new PersistedObjectData(Guid.NewGuid(), Metadata, "spool/objects/ab/cd/y.dcm", 1024, "ABCDEF", [Guid.NewGuid()], null),
            CancellationToken.None);

        Assert.False(second.Success);
        Assert.Equal("DUPLICATE_SOP_INSTANCE", second.ErrorCode);

        await using var context = database.CreateDbContext();
        Assert.Equal(1, await context.DicomObjects.CountAsync());
        Assert.Equal(1, await context.TransferJobs.CountAsync());
    }

    [Fact]
    public async Task PersistAsync_Throws_ForNullData()
    {
        await using var database = new InMemoryGatewayDatabase();
        var persistence = new CStorePersistence(database);

        await Assert.ThrowsAsync<ArgumentNullException>(() => persistence.PersistAsync(null!, CancellationToken.None));
    }

    internal sealed class InMemoryGatewayDatabase : IDbContextFactory<GatewayDbContext>, IAsyncDisposable
    {
        private readonly string _databaseName = $"gateway-tests-{Guid.NewGuid():N}";

        public GatewayDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<GatewayDbContext>()
                .UseInMemoryDatabase(_databaseName)
                .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options;
            return new GatewayDbContext(options);
        }

        public Task<GatewayDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
