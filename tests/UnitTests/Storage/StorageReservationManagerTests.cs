using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.UnitTests.Storage;

public sealed class StorageReservationManagerTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "ifgw-reservation");

    [Fact]
    public async Task TryBeginAsync_Rejects_WhenVolumeLockNotHeld()
    {
        var (manager, state, events, lockState) = Create();
        lockState.MarkReleased();
        state.Publish(Snapshot(freeBytes: 1_000, status: StorageVolumeStatus.Normal));

        var result = await manager.TryBeginAsync("1.2.3", CancellationToken.None);

        Assert.False(result.Granted);
        Assert.Null(result.Lease);
        Assert.Equal(StorageAdmissionRejectionReason.VolumeLockNotHeld, result.Rejection!.Reason);
        Assert.Equal(StorageReservationManager.VolumeLockNotHeldErrorCode, result.Rejection.ErrorCode);
        Assert.Equal(0, manager.ReservedBytes);
        var entry = Assert.Single(events.Entries);
        Assert.Equal(StorageProtectionEventType.CapacityRejected, entry.EventType);
        Assert.Equal(StorageReservationManager.VolumeLockNotHeldErrorCode, entry.ReasonCode);
        Assert.Equal("1.2.3", entry.SopInstanceUid);
    }

    [Fact]
    public async Task TryBeginAsync_Rejects_WhenProtectionStatusIsCritical()
    {
        var (manager, state, events, _) = Create();
        state.Publish(Snapshot(freeBytes: 100, status: StorageVolumeStatus.Critical));

        var result = await manager.TryBeginAsync("1.2.4", CancellationToken.None);

        Assert.False(result.Granted);
        Assert.Equal(StorageAdmissionRejectionReason.StorageProtectionCritical, result.Rejection!.Reason);
        Assert.Equal(StorageReservationManager.CriticalErrorCode, result.Rejection.ErrorCode);
        Assert.Equal(StorageReservationManager.CriticalErrorCode, Assert.Single(events.Entries).ReasonCode);
        Assert.Equal(StorageProtectionEventType.CapacityRejected, events.Entries[0].EventType);
        Assert.Equal("1.2.4", events.Entries[0].SopInstanceUid);
    }

    [Fact]
    public async Task TryBeginAsync_Rejects_WhenSnapshotUnavailable()
    {
        var (manager, state, events, _) = Create();
        state.Publish(Snapshot(freeBytes: 0, status: StorageVolumeStatus.Offline, available: false));

        var result = await manager.TryBeginAsync(null, CancellationToken.None);

        Assert.False(result.Granted);
        Assert.Equal(StorageAdmissionRejectionReason.ProbeUnavailable, result.Rejection!.Reason);
        Assert.Equal(StorageReservationManager.CriticalErrorCode, result.Rejection.ErrorCode);
        Assert.Single(events.Entries);
    }

    [Fact]
    public async Task TryBeginAsync_GrantsInitialReservation_AndPublishesReservedBytes()
    {
        var options = new StorageOptions
        {
            InitialReservationBytes = 100,
            ReservationIncrementBytes = 100,
            EmergencyReserveBytes = 50,
            MinimumFreeSpaceBytes = 0,
        };
        var (manager, state, events, _) = Create(options);
        state.Publish(Snapshot(freeBytes: 1_000, status: StorageVolumeStatus.Normal));

        var result = await manager.TryBeginAsync("1.2.5", CancellationToken.None);

        Assert.True(result.Granted);
        var lease = Assert.IsType<StorageReservationLease>(result.Lease);
        Assert.True(lease.IsActive);
        Assert.Equal(100, lease.ReservedBytes);
        Assert.Equal(100, manager.ReservedBytes);
        Assert.Equal(100, state.ReservedBytes);
        Assert.Empty(events.Entries);

        lease.Release();
        Assert.Equal(0, manager.ReservedBytes);
        Assert.Equal(0, state.ReservedBytes);
    }

    [Fact]
    public async Task TryBeginAsync_Rejects_WhenInitialReservationExceedsEffectiveAvailable()
    {
        var options = new StorageOptions
        {
            InitialReservationBytes = 100,
            ReservationIncrementBytes = 100,
            EmergencyReserveBytes = 50,
        };
        var (manager, state, events, _) = Create(options);
        // Effective available = 120 - 0 - 50 = 70 < 100.
        state.Publish(Snapshot(freeBytes: 120, status: StorageVolumeStatus.Warning));

        var result = await manager.TryBeginAsync("1.2.6", CancellationToken.None);

        Assert.False(result.Granted);
        Assert.Equal(StorageAdmissionRejectionReason.InsufficientCapacity, result.Rejection!.Reason);
        Assert.Equal(StorageReservationManager.ReservationFailedErrorCode, result.Rejection.ErrorCode);
        Assert.Equal(StorageReservationManager.ReservationFailedErrorCode, Assert.Single(events.Entries).ReasonCode);
        Assert.Equal(0, manager.ReservedBytes);
    }

    [Fact]
    public async Task TryBeginAsync_ConcurrentRequests_NeverExceedEffectiveCapacity()
    {
        var options = new StorageOptions
        {
            InitialReservationBytes = 100,
            ReservationIncrementBytes = 100,
            EmergencyReserveBytes = 0,
        };
        var (manager, state, events, _) = Create(options);
        // Effective available 550 allows exactly 5 reservations of 100 bytes.
        state.Publish(Snapshot(freeBytes: 550, status: StorageVolumeStatus.Normal));

        var attempts = await Task.WhenAll(
            Enumerable.Range(0, 20)
                .Select(index => Task.Run(() => manager.TryBeginAsync($"1.2.3.{index}", CancellationToken.None))));

        var granted = attempts.Where(item => item.Granted).Select(item => item.Lease!).ToList();
        Assert.Equal(5, granted.Count);
        Assert.Equal(500, manager.ReservedBytes);
        Assert.Equal(500, state.ReservedBytes);
        Assert.All(attempts.Where(item => !item.Granted), item =>
            Assert.Equal(StorageReservationManager.ReservationFailedErrorCode, item.Rejection!.ErrorCode));
        Assert.Equal(15, events.Entries.Count);

        foreach (var lease in granted)
        {
            lease.Release();
        }

        Assert.Equal(0, manager.ReservedBytes);
        Assert.Equal(0, state.ReservedBytes);
    }

    [Fact]
    public async Task EnsureCapacityAsync_AddsIncrement_AndRejectsWhenInsufficient()
    {
        var options = new StorageOptions
        {
            InitialReservationBytes = 100,
            ReservationIncrementBytes = 100,
            EmergencyReserveBytes = 0,
        };
        var (manager, state, events, _) = Create(options);
        state.Publish(Snapshot(freeBytes: 250, status: StorageVolumeStatus.Normal));
        var lease = (await manager.TryBeginAsync("1.2.3.10", CancellationToken.None)).Lease!;

        Assert.True(await lease.EnsureCapacityAsync(150, CancellationToken.None));
        Assert.Equal(200, lease.ReservedBytes);
        Assert.Equal(200, manager.ReservedBytes);
        Assert.Equal(150, lease.WrittenBytes);

        Assert.False(await lease.EnsureCapacityAsync(260, CancellationToken.None));
        Assert.Equal(200, lease.ReservedBytes);
        Assert.Equal(200, manager.ReservedBytes);
        Assert.True(lease.IsActive);
        var entry = Assert.Single(events.Entries);
        Assert.Equal(StorageReservationManager.CapacityExhaustedErrorCode, entry.ReasonCode);
        Assert.Equal(StorageProtectionEventType.CapacityRejected, entry.EventType);

        lease.Release();
        Assert.Equal(0, manager.ReservedBytes);
    }

    [Fact]
    public async Task EnsureCapacityAsync_RoundsAdditionalReservationToIncrementSteps()
    {
        var options = new StorageOptions
        {
            InitialReservationBytes = 100,
            ReservationIncrementBytes = 100,
            EmergencyReserveBytes = 0,
        };
        var (manager, state, _, _) = Create(options);
        state.Publish(Snapshot(freeBytes: 1_000, status: StorageVolumeStatus.Normal));
        var lease = (await manager.TryBeginAsync(null, CancellationToken.None)).Lease!;

        Assert.True(await lease.EnsureCapacityAsync(350, CancellationToken.None));

        Assert.Equal(400, lease.ReservedBytes);
        Assert.Equal(400, manager.ReservedBytes);
        Assert.Equal(400, state.ReservedBytes);
        lease.Release();
    }

    [Fact]
    public async Task EnsureCapacityAsync_WhenLeaseFinalized_ReturnsFalse()
    {
        var (manager, state, _, _) = Create();
        state.Publish(Snapshot(freeBytes: 1_000, status: StorageVolumeStatus.Normal));
        var lease = (await manager.TryBeginAsync(null, CancellationToken.None)).Lease!;
        lease.Release();

        Assert.False(await lease.EnsureCapacityAsync(10, CancellationToken.None));
        Assert.Equal(0, manager.ReservedBytes);
    }

    [Fact]
    public async Task Commit_ReleasesReservation_AndIsIdempotent()
    {
        var (manager, state, _, _) = Create();
        state.Publish(Snapshot(freeBytes: 1_000, status: StorageVolumeStatus.Normal));
        var lease = (await manager.TryBeginAsync(null, CancellationToken.None)).Lease!;
        Assert.True(await lease.EnsureCapacityAsync(200, CancellationToken.None));

        lease.Commit(120);
        lease.Commit(999);
        lease.Release();

        Assert.False(lease.IsActive);
        Assert.Equal(0, lease.ReservedBytes);
        Assert.Equal(120, lease.WrittenBytes);
        Assert.Equal(0, manager.ReservedBytes);
        Assert.Equal(0, state.ReservedBytes);
    }

    [Fact]
    public async Task Release_IsIdempotent()
    {
        var (manager, state, _, _) = Create();
        state.Publish(Snapshot(freeBytes: 1_000, status: StorageVolumeStatus.Normal));
        var lease = (await manager.TryBeginAsync(null, CancellationToken.None)).Lease!;

        lease.Release();
        lease.Release();

        Assert.False(lease.IsActive);
        Assert.Equal(0, manager.ReservedBytes);
        Assert.Equal(0, state.ReservedBytes);
    }

    private static (StorageReservationManager Manager, SpoolCapacityState State, FakeEventWriter Events, SpoolVolumeLockState LockState) Create(
        StorageOptions? options = null)
    {
        options ??= new StorageOptions
        {
            InitialReservationBytes = 100,
            ReservationIncrementBytes = 100,
            EmergencyReserveBytes = 0,
        };
        var state = new SpoolCapacityState();
        var events = new FakeEventWriter();
        var lockState = new SpoolVolumeLockState();
        lockState.MarkHeld();
        var provider = new SpoolVolumeCapacityProvider(state, new SpoolLayout(Root));
        var manager = new StorageReservationManager(
            provider,
            state,
            lockState,
            options,
            events,
            NullLogger<StorageReservationManager>.Instance);
        return (manager, state, events, lockState);
    }

    private static StorageCapacitySnapshot Snapshot(
        long freeBytes,
        StorageVolumeStatus status,
        bool available = true)
    {
        const long capacity = 10_000;
        var percent = StorageProtectionStateMachine.ComputeFreePercent(capacity, freeBytes);
        return new StorageCapacitySnapshot(
            Guid.NewGuid(),
            available,
            capacity,
            freeBytes,
            percent,
            SpoolUsedBytes: 0,
            ReservedBytes: 0,
            status,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            available ? null : "CAPACITY_PROBE_FAILED");
    }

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
