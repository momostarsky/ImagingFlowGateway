using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Observability;

namespace UnitTests.Observability;

public sealed class MetricsCollectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CollectAsync_CombinesDatabaseStorageAndCleanupData()
    {
        var dataSource = new StubMetricsDataSource();
        var volumes = new StubVolumeStore(new StorageVolumeSnapshot(
            Guid.NewGuid(),
            "/data/spool",
            StorageVolumeStatus.Normal,
            1000,
            400,
            500,
            100,
            Now,
            null));
        var cleanup = new StubCleanupProvider(7);
        var collector = new MetricsCollector(
            dataSource,
            volumes,
            cleanup,
            "/data/spool",
            new FixedTimeProvider(Now));

        var snapshot = await collector.CollectAsync(CancellationToken.None);

        Assert.Same(snapshot, collector.Latest);
        Assert.Equal(2, snapshot.JobsByStatus[TransferJobStatus.Delivered]);
        Assert.Equal(1, snapshot.JobsByStatus[TransferJobStatus.DeadLetter]);
        Assert.Equal(4, snapshot.DeliveryAttemptsTotal);
        Assert.Equal(1, snapshot.DeliveryAttemptsFailed);
        Assert.Equal(0.75, snapshot.DeliverySuccessRate);
        Assert.Equal([0.1, 2.5], snapshot.DeliveryDurationsSeconds);
        Assert.Equal(400, snapshot.StorageFreeBytes);
        Assert.Equal(500, snapshot.StorageUsedBytes);
        Assert.Equal(100, snapshot.StorageReservedBytes);
        Assert.Equal(2, snapshot.ReceptionRejectedByReason["storage_protection_critical"]);
        Assert.Equal(7, snapshot.CleanupCandidates);
        Assert.Equal("/data/spool", volumes.LastPath);
        Assert.Equal(Now, cleanup.LastNow);
    }

    [Fact]
    public async Task CollectAsync_MissingVolumeSnapshot_Throws()
    {
        var collector = new MetricsCollector(
            new StubMetricsDataSource(),
            new StubVolumeStore(null),
            new StubCleanupProvider(0),
            "/data/spool",
            new FixedTimeProvider(Now));

        await Assert.ThrowsAsync<InvalidOperationException>(() => collector.CollectAsync(CancellationToken.None));
        Assert.Null(collector.Latest);
    }

    [Fact]
    public void Constructor_RejectsEmptySpoolPath()
    {
        Assert.Throws<ArgumentException>(() => new MetricsCollector(
            new StubMetricsDataSource(),
            new StubVolumeStore(null),
            new StubCleanupProvider(0),
            " "));
    }

    private sealed class StubMetricsDataSource : IObservabilityMetricsDataSource
    {
        public Task<ObservabilityMetricsData> GetMetricsDataAsync(CancellationToken cancellationToken)
            => Task.FromResult(new ObservabilityMetricsData(
                new Dictionary<TransferJobStatus, int>
                {
                    [TransferJobStatus.Delivered] = 2,
                    [TransferJobStatus.DeadLetter] = 1,
                },
                4,
                1,
                [0.1, 2.5],
                new Dictionary<string, int> { ["storage_protection_critical"] = 2 }));
    }

    private sealed class StubVolumeStore : IStorageVolumeStore
    {
        private readonly StorageVolumeSnapshot? _snapshot;

        public StubVolumeStore(StorageVolumeSnapshot? snapshot)
        {
            _snapshot = snapshot;
        }

        public string? LastPath { get; private set; }

        public Task<StorageVolumeSnapshot?> GetSnapshotByPathAsync(string path, CancellationToken cancellationToken)
        {
            LastPath = path;
            return Task.FromResult(_snapshot);
        }

        public Task<StorageVolumeRef> EnsureVolumeAsync(string path, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task UpdateSnapshotAsync(
            Guid volumeId,
            long capacityBytes,
            long freeBytes,
            long spoolUsedBytes,
            long reservedBytes,
            StorageVolumeStatus status,
            DateTimeOffset checkedAt,
            DateTimeOffset? stateChangedAt,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class StubCleanupProvider : ICleanupCandidateMetricsProvider
    {
        private readonly int _count;

        public StubCleanupProvider(int count)
        {
            _count = count;
        }

        public DateTimeOffset? LastNow { get; private set; }

        public Task<int> GetCleanupCandidateCountAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            LastNow = now;
            return Task.FromResult(_count);
        }
    }
}
