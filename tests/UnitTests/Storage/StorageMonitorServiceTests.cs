using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.UnitTests.Storage;

public sealed class StorageMonitorServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ifgw-monitor-" + Guid.NewGuid().ToString("N"));

    public StorageMonitorServiceTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task StartAsync_PerformsImmediateFirstSample_AndUpdatesVolume()
    {
        var options = new StorageOptions { EmergencyReserveBytes = 0 };
        var layout = new SpoolLayout(_root);
        var probe = new FakeProbe(new DiskCapacitySample(true, 1000, 900, 10, null));
        var state = new SpoolCapacityState();
        var store = new FakeVolumeStore();
        var events = new FakeEventWriter();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 1, 2, 3, TimeSpan.Zero));
        var service = Create(options, layout, probe, state, store, events, time);

        await service.StartAsync(CancellationToken.None);
        try
        {
            var snapshot = Assert.IsType<StorageCapacitySnapshot>(state.Current);
            Assert.True(snapshot.Available);
            Assert.Equal(StorageVolumeStatus.Normal, snapshot.Status);
            Assert.True(snapshot.ReceptionAllowed);
            Assert.Equal(90, snapshot.FreePercent, 3);
            Assert.Equal(store.VolumeId, snapshot.VolumeId);
            Assert.Equal(time.UtcNow, snapshot.CheckedAt);
            Assert.Equal(1, probe.CallCount);
            Assert.Single(store.EnsuredPaths);
            var update = Assert.Single(store.Updates);
            Assert.Equal(StorageVolumeStatus.Normal, update.Status);
            Assert.Equal(900, update.FreeBytes);
            Assert.Empty(events.Entries);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task SampleOnce_WritesSingleEventPerStateTransition_AndNoneWhenUnchanged()
    {
        var options = new StorageOptions { WarningFreePercent = 20, CriticalFreePercent = 10, EmergencyReserveBytes = 0 };
        var layout = new SpoolLayout(_root);
        var probe = new FakeProbe(
            new DiskCapacitySample(true, 1000, 900, 0, null),
            new DiskCapacitySample(true, 1000, 150, 0, null),
            new DiskCapacitySample(true, 1000, 140, 0, null),
            new DiskCapacitySample(true, 1000, 50, 0, null),
            new DiskCapacitySample(true, 1000, 500, 0, null),
            new DiskCapacitySample(true, 1000, 500, 0, null));
        var state = new SpoolCapacityState();
        var store = new FakeVolumeStore();
        var events = new FakeEventWriter();
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var service = Create(options, layout, probe, state, store, events, time);
        await service.StartAsync(CancellationToken.None);

        // First sample was Normal.
        Assert.Empty(events.Entries);

        var warning = await service.SampleOnceAsync(CancellationToken.None);
        Assert.Equal(StorageVolumeStatus.Warning, warning.Status);
        var warningEvent = Assert.Single(events.Entries);
        Assert.Equal(StorageVolumeStatus.Normal, warningEvent.FromStatus);
        Assert.Equal(StorageVolumeStatus.Warning, warningEvent.ToStatus);
        Assert.Equal(StorageProtectionEventType.StateChanged, warningEvent.EventType);
        Assert.Equal(options.WarningFreePercent, warningEvent.ThresholdPercent);

        var warningAgain = await service.SampleOnceAsync(CancellationToken.None);
        Assert.Equal(StorageVolumeStatus.Warning, warningAgain.Status);
        Assert.Single(events.Entries);

        var critical = await service.SampleOnceAsync(CancellationToken.None);
        Assert.Equal(StorageVolumeStatus.Critical, critical.Status);
        Assert.Equal(2, events.Entries.Count);
        Assert.Equal(StorageVolumeStatus.Critical, events.Entries[1].ToStatus);
        Assert.Equal(options.CriticalFreePercent, events.Entries[1].ThresholdPercent);

        var recovery = await service.SampleOnceAsync(CancellationToken.None);
        Assert.Equal(StorageVolumeStatus.Recovery, recovery.Status);
        Assert.Equal(3, events.Entries.Count);

        var normal = await service.SampleOnceAsync(CancellationToken.None);
        Assert.Equal(StorageVolumeStatus.Normal, normal.Status);
        Assert.Equal(4, events.Entries.Count);

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task SampleOnce_WhenProbeUnavailable_PublishesOffline_AndWritesProbeFailedEvent()
    {
        var options = new StorageOptions();
        var layout = new SpoolLayout(_root);
        var probe = new FakeProbe(
            new DiskCapacitySample(true, 1000, 900, 0, null),
            new DiskCapacitySample(false, 0, 0, 0, "CAPACITY_PROBE_FAILED"));
        var state = new SpoolCapacityState();
        var store = new FakeVolumeStore();
        var events = new FakeEventWriter();
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var service = Create(options, layout, probe, state, store, events, time);
        await service.StartAsync(CancellationToken.None);

        var snapshot = await service.SampleOnceAsync(CancellationToken.None);

        Assert.False(snapshot.Available);
        Assert.Equal(StorageVolumeStatus.Offline, snapshot.Status);
        Assert.False(snapshot.ReceptionAllowed);
        var entry = Assert.Single(events.Entries);
        Assert.Equal(StorageMonitorService.ProbeFailedReasonCode, entry.ReasonCode);
        Assert.Equal(StorageVolumeStatus.Offline, entry.ToStatus);
        Assert.Equal("CAPACITY_PROBE_FAILED", snapshot.ErrorCode);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task SampleOnce_WhenNoTransition_DoesNotWriteEvent()
    {
        var options = new StorageOptions();
        var layout = new SpoolLayout(_root);
        var probe = new FakeProbe(
            new DiskCapacitySample(true, 1000, 900, 0, null),
            new DiskCapacitySample(true, 1000, 800, 0, null));
        var state = new SpoolCapacityState();
        var store = new FakeVolumeStore();
        var events = new FakeEventWriter();
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var service = Create(options, layout, probe, state, store, events, time);
        await service.StartAsync(CancellationToken.None);

        await service.SampleOnceAsync(CancellationToken.None);

        Assert.Empty(events.Entries);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task SampleOnce_ConcurrentCalls_WriteSingleTransitionEvent()
    {
        var options = new StorageOptions { EmergencyReserveBytes = 0 };
        var layout = new SpoolLayout(_root);
        var probe = new FakeProbe(
            new DiskCapacitySample(true, 1000, 900, 0, null),
            new DiskCapacitySample(true, 1000, 150, 0, null));
        var state = new SpoolCapacityState();
        var store = new FakeVolumeStore();
        var events = new FakeEventWriter();
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var service = Create(options, layout, probe, state, store, events, time);
        await service.StartAsync(CancellationToken.None);

        var snapshots = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => Task.Run(() => service.SampleOnceAsync(CancellationToken.None))));

        Assert.All(snapshots, snapshot => Assert.Equal(StorageVolumeStatus.Warning, snapshot.Status));
        var entry = Assert.Single(events.Entries);
        Assert.Equal(StorageVolumeStatus.Normal, entry.FromStatus);
        Assert.Equal(StorageVolumeStatus.Warning, entry.ToStatus);
        await service.StopAsync(CancellationToken.None);
    }

    private static StorageMonitorService Create(
        StorageOptions options,
        SpoolLayout layout,
        IDiskCapacityProbe probe,
        ISpoolCapacityState state,
        IStorageVolumeStore store,
        IStorageProtectionEventWriter events,
        TimeProvider time)
        => new(
            options,
            layout,
            probe,
            state,
            store,
            events,
            NullLogger<StorageMonitorService>.Instance,
            time);

    private sealed class FakeProbe : IDiskCapacityProbe
    {
        private readonly DiskCapacitySample[] _samples;
        private int _index;

        public FakeProbe(params DiskCapacitySample[] samples)
        {
            _samples = samples;
        }

        public int CallCount { get; private set; }

        public DiskCapacitySample Sample(string spoolPath)
        {
            CallCount++;
            var index = Math.Min(_index, _samples.Length - 1);
            _index++;
            return _samples[index];
        }
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        public FakeTimeProvider(DateTimeOffset now)
        {
            UtcNow = now;
        }

        public DateTimeOffset UtcNow { get; set; }

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class FakeVolumeStore : IStorageVolumeStore
    {
        public Guid VolumeId { get; } = Guid.NewGuid();

        public List<string> EnsuredPaths { get; } = [];

        public List<UpdateCall> Updates { get; } = [];

        public Task<StorageVolumeRef> EnsureVolumeAsync(string path, CancellationToken cancellationToken)
        {
            EnsuredPaths.Add(path);
            return Task.FromResult(new StorageVolumeRef(VolumeId, path));
        }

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
        {
            Updates.Add(new UpdateCall(
                volumeId,
                capacityBytes,
                freeBytes,
                spoolUsedBytes,
                reservedBytes,
                status,
                checkedAt,
                stateChangedAt));
            return Task.CompletedTask;
        }

        public Task<StorageVolumeSnapshot?> GetSnapshotByPathAsync(string path, CancellationToken cancellationToken)
            => Task.FromResult<StorageVolumeSnapshot?>(null);
    }

    private sealed record UpdateCall(
        Guid VolumeId,
        long CapacityBytes,
        long FreeBytes,
        long SpoolUsedBytes,
        long ReservedBytes,
        StorageVolumeStatus Status,
        DateTimeOffset CheckedAt,
        DateTimeOffset? StateChangedAt);

    private sealed class FakeEventWriter : IStorageProtectionEventWriter
    {
        public List<StorageProtectionEventEntry> Entries { get; } = [];

        public Task WriteAsync(StorageProtectionEventEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
