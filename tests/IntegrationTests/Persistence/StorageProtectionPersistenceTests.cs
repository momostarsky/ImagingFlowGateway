using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Persistence;

public sealed class StorageProtectionPersistenceTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    [Fact]
    public async Task EnsureLocalVolume_IsIdempotent_AndUpdatesSnapshot()
    {
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var factory = new TestContextFactory(CreateContext);
        var store = new StorageVolumeStore(factory);
        var path = $"/tmp/ifgw-volume-{Guid.NewGuid():N}";

        var first = await store.EnsureLocalVolumeAsync(path, CancellationToken.None);
        var second = await store.EnsureLocalVolumeAsync(path, CancellationToken.None);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(StorageVolumeKind.Local, first.Kind);

        var checkedAt = TruncateToMicroseconds(DateTimeOffset.UtcNow);
        var stateChangedAt = checkedAt.AddSeconds(-5);
        await store.UpdateSnapshotAsync(
            first.Id,
            capacityBytes: 1000,
            freeBytes: 200,
            spoolUsedBytes: 300,
            reservedBytes: 50,
            StorageVolumeStatus.Warning,
            checkedAt,
            stateChangedAt,
            CancellationToken.None);

        var persisted = await store.GetByPathAsync(path, CancellationToken.None);
        Assert.NotNull(persisted);
        Assert.Equal(1000, persisted!.Capacity);
        Assert.Equal(200, persisted.FreeBytes);
        Assert.Equal(300, persisted.SpoolUsedBytes);
        Assert.Equal(50, persisted.ReservedBytes);
        Assert.Equal(StorageVolumeStatus.Warning, persisted.Status);
        Assert.Equal(checkedAt, persisted.LastCheckedAt);
        Assert.Equal(stateChangedAt, persisted.StateChangedAt);
    }

    [Fact]
    public async Task EventWriter_PersistsFields_AndTruncatesLongValues()
    {
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var writer = new StorageProtectionEventWriter(new TestContextFactory(CreateContext));
        var occurredAt = TruncateToMicroseconds(DateTimeOffset.UtcNow);
        await writer.WriteAsync(
            new StorageProtectionEventEntry(
                VolumeId: null,
                StorageProtectionEventType.ReceiveAborted,
                StorageVolumeStatus.Warning,
                StorageVolumeStatus.Critical,
                new string('C', 100),
                new string('M', 2000),
                CapacityBytes: 1000,
                FreeBytes: 100,
                ReservedBytes: 10,
                ThresholdPercent: 10,
                ThresholdBytes: 100,
                SopInstanceUid: new string('U', 100),
                OccurredAt: occurredAt),
            CancellationToken.None);

        await using var verification = CreateContext();
        var persisted = await verification.StorageProtectionEvents
            .Where(item => item.OccurredAt == occurredAt)
            .SingleAsync();
        Assert.Equal(StorageProtectionEventType.ReceiveAborted, persisted.EventType);
        Assert.Equal(StorageVolumeStatus.Warning, persisted.FromStatus);
        Assert.Equal(StorageVolumeStatus.Critical, persisted.ToStatus);
        Assert.Equal(StorageProtectionEventWriter.MaxReasonCodeLength, persisted.ReasonCode!.Length);
        Assert.Equal(StorageProtectionEventWriter.MaxReasonMessageLength, persisted.ReasonMessage!.Length);
        Assert.Equal(StorageProtectionEventWriter.MaxSopInstanceUidLength, persisted.SopInstanceUid!.Length);
        Assert.Equal(1000, persisted.CapacityBytes);
        Assert.Equal(100, persisted.FreeBytes);
        Assert.Equal(10, persisted.ReservedBytes);
        Assert.Equal(10, persisted.ThresholdPercent);
        Assert.Equal(100, persisted.ThresholdBytes);
        Assert.Equal(occurredAt, persisted.OccurredAt);
    }

    [Fact]
    public async Task CleanupJobStore_PersistsDryRunModeAndCandidates()
    {
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var store = new CleanupJobStore(new TestContextFactory(CreateContext));
        var startedAt = TruncateToMicroseconds(DateTimeOffset.UtcNow);
        var job = await store.CreateAsync(
            CleanupJobMode.DryRun,
            candidateCount: 3,
            candidateBytes: 4096,
            CleanupJobStatus.Completed,
            startedAt,
            CancellationToken.None);

        var persisted = await store.GetAsync(job.Id, CancellationToken.None);
        Assert.NotNull(persisted);
        Assert.Equal(CleanupJobMode.DryRun, persisted!.Mode);
        Assert.Equal(3, persisted.CandidateCount);
        Assert.Equal(4096, persisted.CandidateBytes);
        Assert.Equal(0, persisted.DeletedCount);
        Assert.Equal(startedAt, persisted.StartedAt);
    }

    [Fact]
    public async Task SpoolObjectIndex_MarkMissingAsync_UpdatesStatusAndWritesEvent()
    {
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var objectId = Guid.NewGuid();
        var relativePath = $"objects/{objectId:N}.dcm";
        await using (var context = CreateContext())
        {
            context.DicomObjects.Add(new DicomObject
            {
                Id = objectId,
                SopInstanceUid = "2.25." + objectId.ToString("N"),
                SopClassUid = "1.840.10008.5.1.4.1.1.7",
                StudyUid = "2.25.10",
                SeriesUid = "2.25.11",
                Modality = "OT",
                FilePath = relativePath,
                Size = 3,
                Checksum = "00",
                SourceAeTitle = "TEST_SCU",
            });
            context.StorageObjects.Add(new StorageObject
            {
                ObjectId = objectId,
                LocalPath = relativePath,
                LocalSize = 3,
                ChecksumAlgorithm = "SHA-256",
                ChecksumValue = "00",
                LocalStorageStatus = LocalStorageStatus.Persisted,
                ArchiveStatus = ArchiveStatus.NotArchived,
            });
            await context.SaveChangesAsync();
        }

        var detectedAt = TruncateToMicroseconds(DateTimeOffset.UtcNow);
        var index = new SpoolObjectIndex(new TestContextFactory(CreateContext));
        var missing = await index.MarkMissingAsync([relativePath], detectedAt, CancellationToken.None);

        Assert.Single(missing);
        await using var verification = CreateContext();
        var storage = await verification.StorageObjects.SingleAsync(item => item.ObjectId == objectId);
        Assert.Equal(LocalStorageStatus.Missing, storage.LocalStorageStatus);
        var consistencyEvent = await verification.StorageProtectionEvents
            .SingleAsync(item => item.OccurredAt == detectedAt && item.ReasonCode == SpoolObjectIndex.MissingObjectReasonCode);
        Assert.Equal(StorageProtectionEventType.StartupConsistency, consistencyEvent.EventType);
        Assert.Equal("2.25." + objectId.ToString("N"), consistencyEvent.SopInstanceUid);
    }

    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value)
        => new(value.Ticks - value.Ticks % TimeSpan.TicksPerMicrosecond, value.Offset);

    private sealed class TestContextFactory(Func<GatewayDbContext> factory) : IDbContextFactory<GatewayDbContext>
    {
        public GatewayDbContext CreateDbContext() => factory();
    }
}
