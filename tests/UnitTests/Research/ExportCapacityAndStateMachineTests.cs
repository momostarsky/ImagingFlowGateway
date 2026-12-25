using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Research.Export;
using ImagingFlow.Gateway.TestSupport;

namespace ImagingFlow.Gateway.UnitTests.Research;

public sealed class ExportCapacityAndStateMachineTests
{
    [Fact]
    public void ExportStateMachine_CoversAllTransitionsAndTerminalStates()
    {
        var statuses = Enum.GetValues<ExportJobStatus>();
        var allowed = new HashSet<(ExportJobStatus From, ExportJobStatus To)>
        {
            (ExportJobStatus.Created, ExportJobStatus.Running),
            (ExportJobStatus.Created, ExportJobStatus.Cancelled),
            (ExportJobStatus.Created, ExportJobStatus.Rejected),
            (ExportJobStatus.Created, ExportJobStatus.Failed),
            (ExportJobStatus.Queued, ExportJobStatus.Running),
            (ExportJobStatus.Queued, ExportJobStatus.Cancelled),
            (ExportJobStatus.Queued, ExportJobStatus.Rejected),
            (ExportJobStatus.Queued, ExportJobStatus.Failed),
            (ExportJobStatus.Running, ExportJobStatus.Completed),
            (ExportJobStatus.Running, ExportJobStatus.PartialFailed),
            (ExportJobStatus.Running, ExportJobStatus.Failed),
            (ExportJobStatus.Running, ExportJobStatus.PausedByStorageProtection),
            (ExportJobStatus.Running, ExportJobStatus.Cancelled),
            (ExportJobStatus.PausedByStorageProtection, ExportJobStatus.Running),
            (ExportJobStatus.PausedByStorageProtection, ExportJobStatus.Cancelled),
        };
        var terminals = new HashSet<ExportJobStatus>
        {
            ExportJobStatus.Completed,
            ExportJobStatus.PartialFailed,
            ExportJobStatus.Failed,
            ExportJobStatus.Cancelled,
            ExportJobStatus.Rejected,
        };
        var resumable = new HashSet<ExportJobStatus>
        {
            ExportJobStatus.Created,
            ExportJobStatus.Queued,
            ExportJobStatus.Running,
            ExportJobStatus.PausedByStorageProtection,
            ExportJobStatus.Failed,
            ExportJobStatus.PartialFailed,
        };
        foreach (var from in statuses)
        {
            Assert.Equal(terminals.Contains(from), ExportStateMachine.IsTerminal(from));
            Assert.Equal(resumable.Contains(from), ExportStateMachine.CanResumeOrRetry(from));
            foreach (var to in statuses)
            {
                Assert.Equal(from != to && allowed.Contains((from, to)), ExportStateMachine.CanTransition(from, to));
            }
        }
    }

    [Fact]
    public void ReservationCoordinator_EnforcesCapacityAndIdempotentReservation()
    {
        var coordinator = new InMemoryExportReservationCoordinator();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var normal = new ExportAreaCapacitySnapshot(ExportCapacityState.Normal, 1_000_000, 5_000);
        var warning = new ExportAreaCapacitySnapshot(ExportCapacityState.Warning, 1_000_000, 5_000);
        Assert.True(coordinator.TryReserve(first, 3000, normal, out var error));
        Assert.Null(error);
        Assert.Equal(3000, coordinator.ReservedBytes);
        Assert.True(coordinator.IsReserved(first));
        Assert.False(coordinator.IsReserved(second));

        Assert.False(coordinator.TryReserve(second, 3000, warning, out error));
        Assert.Equal(ExportErrorCodes.CapacityInsufficient, error);
        Assert.False(coordinator.TryReserve(Guid.NewGuid(), 1, new(ExportCapacityState.Critical, 1, 1), out error));
        Assert.Equal(ExportErrorCodes.StorageCritical, error);
        Assert.False(coordinator.TryReserve(Guid.NewGuid(), 1, new(ExportCapacityState.Unavailable, 1, 1), out error));

        Assert.True(coordinator.TryReserve(first, 4000, normal, out error));
        Assert.Equal(4000, coordinator.ReservedBytes);
        Assert.True(coordinator.TryReserve(first, 1000, normal, out error));
        Assert.Equal(1000, coordinator.ReservedBytes);
        Assert.True(coordinator.TryReserve(first, 0, normal, out error));
        Assert.Equal(0, coordinator.ReservedBytes);
        Assert.True(coordinator.TryReserve(second, 5000, normal, out error));
        Assert.Equal(5000, coordinator.ReservedBytes);
        coordinator.Release(first);
        coordinator.Release(first);
        Assert.False(coordinator.IsReserved(first));
        Assert.Equal(5000, coordinator.ReservedBytes);
        Assert.Throws<ArgumentNullException>(() => coordinator.TryReserve(Guid.NewGuid(), 0, null!, out _));
    }

    [Fact]
    public void DownloadTracker_TracksNestedDownloadsReferencesAndIdempotentDispose()
    {
        var tracker = new ExportDownloadTracker();
        var jobId = Guid.NewGuid();
        var outer = tracker.BeginDownload(jobId);
        Assert.True(tracker.IsDownloadActive(jobId));
        var inner = tracker.BeginDownload(jobId);
        outer.Dispose();
        outer.Dispose();
        Assert.True(tracker.IsDownloadActive(jobId));
        inner.Dispose();
        Assert.False(tracker.IsDownloadActive(jobId));
        Assert.False(tracker.IsReferenced(jobId));
        tracker.MarkReferenced(jobId);
        tracker.MarkReferenced(jobId);
        Assert.True(tracker.IsReferenced(jobId));
    }

    [Fact]
    public void DiskCapacityProvider_ClassifiesProbeStatesAndRejectsUnavailablePath()
    {
        using var directory = new TemporaryDirectory();
        var root = Path.Combine(directory.Path, "data");
        Directory.CreateDirectory(root);
        var probe = new StubDiskProbe();
        var provider = new DiskExportAreaCapacityProvider(
            probe,
            new GatewayOptions { DataRootPath = root },
            new StorageOptions { CriticalFreePercent = 10, WarningFreePercent = 20, MinimumFreeSpaceBytes = 100 },
            new ResearchOptions { ExportRelativePath = "export" });
        Assert.Throws<ArgumentNullException>(() => new DiskExportAreaCapacityProvider(null!, new GatewayOptions { DataRootPath = root }, new StorageOptions(), new ResearchOptions()));
        Assert.Throws<ArgumentNullException>(() => new DiskExportAreaCapacityProvider(probe, null!, new StorageOptions(), new ResearchOptions()));
        Assert.Throws<ArgumentNullException>(() => new DiskExportAreaCapacityProvider(probe, new GatewayOptions { DataRootPath = root }, null!, new ResearchOptions()));
        Assert.Throws<ArgumentNullException>(() => new DiskExportAreaCapacityProvider(probe, new GatewayOptions { DataRootPath = root }, new StorageOptions(), null!));

        probe.Next = new DiskCapacitySample(true, 1000, 900, 100, null);
        var normal = provider.Sample();
        Assert.Equal(ExportCapacityState.Normal, normal.State);
        Assert.Equal(Path.Combine(root, "export"), probe.LastPath);
        Assert.True(Directory.Exists(probe.LastPath));

        probe.Next = new DiskCapacitySample(true, 1000, 150, 850, null);
        Assert.Equal(ExportCapacityState.Warning, provider.Sample().State);

        probe.Next = new DiskCapacitySample(true, 1000, 50, 950, null);
        var critical = provider.Sample();
        Assert.Equal(ExportCapacityState.Critical, critical.State);
        Assert.Contains("关键阈值", critical.ErrorMessage!, StringComparison.Ordinal);

        probe.Next = new DiskCapacitySample(true, 10_000_000, 900, 9_999_100, null);
        Assert.Equal(ExportCapacityState.Critical, provider.Sample().State);

        probe.Next = new DiskCapacitySample(false, 1000, 900, 100, "PROBE_FAIL");
        Assert.Equal("PROBE_FAIL", provider.Sample().ErrorMessage);
        probe.Next = new DiskCapacitySample(false, 1000, 900, 100, null);
        Assert.Equal("导出区容量采样失败。", provider.Sample().ErrorMessage);
        probe.Next = new DiskCapacitySample(true, 0, 0, 0, null);
        Assert.Equal(ExportCapacityState.Unavailable, provider.Sample().State);

        File.WriteAllText(Path.Combine(root, "blocked"), "x");
        var blockedProvider = new DiskExportAreaCapacityProvider(
            probe,
            new GatewayOptions { DataRootPath = root },
            new StorageOptions(),
            new ResearchOptions { ExportRelativePath = Path.Combine("blocked", "child") });
        var unavailable = blockedProvider.Sample();
        Assert.Equal(ExportCapacityState.Unavailable, unavailable.State);
        Assert.Equal(0, unavailable.CapacityBytes);
    }

    private sealed class StubDiskProbe : IDiskCapacityProbe
    {
        public DiskCapacitySample Next { get; set; } = new(true, 1000, 900, 100, null);

        public string LastPath { get; private set; } = string.Empty;

        public DiskCapacitySample Sample(string spoolPath)
        {
            LastPath = spoolPath;
            return Next;
        }
    }
}
