using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Jobs;

namespace ImagingFlow.Gateway.UnitTests.Jobs;

public sealed class StartupReconciliationServiceTests
{
    private static readonly DateTimeOffset StartedAt = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_Throws_ForNullDependencies()
    {
        var leaseStore = new FakeLeaseStore();
        var timeProvider = new SequenceTimeProvider(StartedAt, StartedAt, StartedAt);
        var scheduler = new QueueScheduler(leaseStore, new QueueSchedulerOptions(), timeProvider);

        Assert.Throws<ArgumentNullException>(() => new StartupReconciliationService(null!, new FakeReportProvider(null), timeProvider));
        Assert.Throws<ArgumentNullException>(() => new StartupReconciliationService(scheduler, null!, timeProvider));
        Assert.Throws<ArgumentNullException>(() => new StartupReconciliationService(scheduler, new FakeReportProvider(null), null!));
    }

    [Fact]
    public async Task ReconcileAsync_ReclaimsExpiredLeases_AndAggregatesLatestSpoolScanReport()
    {
        var reclaimed = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var leaseStore = new FakeLeaseStore { ReclaimResult = reclaimed };
        var reclaimNow = StartedAt.AddSeconds(1);
        var completedAt = StartedAt.AddSeconds(2);
        var timeProvider = new SequenceTimeProvider(StartedAt, reclaimNow, completedAt);
        var scheduler = new QueueScheduler(leaseStore, new QueueSchedulerOptions(), timeProvider);
        var spoolScan = new SpoolScanReport(
            StartedAt.AddSeconds(-5),
            "/data/spool",
            [
                new SpoolQuarantinedFile("/data/spool/tmp/a.dcm", "/data/spool/quarantine/a.dcm", SpoolScanReasons.TempResidue, 10),
                new SpoolQuarantinedFile("/data/spool/incoming/b.dcm", "/data/spool/quarantine/b.dcm", SpoolScanReasons.IncomingResidue, 20),
                new SpoolQuarantinedFile("/data/spool/objects/c.dcm", "/data/spool/quarantine/c.dcm", SpoolScanReasons.OrphanObject, 30),
            ],
            ["spool/objects/missing.dcm"],
            ["/data/spool/objects/../escape"]);
        var reportProvider = new FakeReportProvider(spoolScan);
        var service = new StartupReconciliationService(scheduler, reportProvider, timeProvider);

        var report = await service.ReconcileAsync(CancellationToken.None);

        Assert.Equal(StartedAt, report.StartedAt);
        Assert.Equal(completedAt, report.CompletedAt);
        Assert.Equal(reclaimed, report.ReclaimedJobIds);
        Assert.Equal(2, report.ReclaimedJobCount);
        Assert.Equal(3, report.QuarantinedFileCount);
        Assert.Equal(1, report.MissingObjectFileCount);
        Assert.Equal(1, report.InvalidObjectPathCount);
        Assert.True(report.HasSpoolFindings);
        Assert.Same(spoolScan, report.SpoolScan);
        Assert.Equal(reclaimNow, leaseStore.ReclaimNow);
        Assert.Equal(QueueScheduler.ReclaimActor, leaseStore.ReclaimActor);
        Assert.Equal(1, reportProvider.GetLatestCalls);
    }

    [Fact]
    public async Task ReconcileAsync_WithoutSpoolScanReport_ReportsNoFindings()
    {
        var leaseStore = new FakeLeaseStore();
        var timeProvider = new SequenceTimeProvider(StartedAt, StartedAt, StartedAt.AddSeconds(1));
        var scheduler = new QueueScheduler(leaseStore, new QueueSchedulerOptions(), timeProvider);
        var service = new StartupReconciliationService(scheduler, new FakeReportProvider(null), timeProvider);

        var report = await service.ReconcileAsync(CancellationToken.None);

        Assert.Equal(0, report.ReclaimedJobCount);
        Assert.Equal(0, report.QuarantinedFileCount);
        Assert.Equal(0, report.MissingObjectFileCount);
        Assert.Equal(0, report.InvalidObjectPathCount);
        Assert.False(report.HasSpoolFindings);
        Assert.Null(report.SpoolScan);
    }

    [Fact]
    public async Task ReconcileAsync_CleanSpoolReport_HasNoFindings()
    {
        var leaseStore = new FakeLeaseStore();
        var timeProvider = new SequenceTimeProvider(StartedAt, StartedAt, StartedAt);
        var scheduler = new QueueScheduler(leaseStore, new QueueSchedulerOptions(), timeProvider);
        var cleanReport = new SpoolScanReport(StartedAt, "/data/spool", [], [], []);
        var service = new StartupReconciliationService(
            scheduler,
            new FakeReportProvider(cleanReport),
            timeProvider);

        var report = await service.ReconcileAsync(CancellationToken.None);

        Assert.False(report.HasSpoolFindings);
        Assert.Equal(0, report.ReclaimedJobCount);
        Assert.Same(cleanReport, report.SpoolScan);
    }

    [Fact]
    public async Task ReconcileAsync_SecondRun_ReclaimsAgainThroughStore()
    {
        var leaseStore = new FakeLeaseStore { ReclaimResult = [Guid.NewGuid()] };
        var timeProvider = new SequenceTimeProvider(
            StartedAt,
            StartedAt,
            StartedAt,
            StartedAt.AddSeconds(5),
            StartedAt.AddSeconds(5),
            StartedAt.AddSeconds(6));
        var scheduler = new QueueScheduler(leaseStore, new QueueSchedulerOptions(), timeProvider);
        var service = new StartupReconciliationService(scheduler, new FakeReportProvider(null), timeProvider);

        var first = await service.ReconcileAsync(CancellationToken.None);
        leaseStore.ReclaimResult = [];
        var second = await service.ReconcileAsync(CancellationToken.None);

        Assert.Equal(1, first.ReclaimedJobCount);
        Assert.Equal(0, second.ReclaimedJobCount);
        Assert.Equal(2, leaseStore.ReclaimCalls);
    }

    private sealed class FakeLeaseStore : IJobLeaseStore
    {
        public IReadOnlyList<Guid> ReclaimResult { get; set; } = [];

        public DateTimeOffset ReclaimNow { get; private set; }

        public string? ReclaimActor { get; private set; }

        public int ReclaimCalls { get; private set; }

        public Task<JobLeaseClaim?> TryClaimNextAsync(
            string leaseOwner,
            DateTimeOffset now,
            TimeSpan leaseDuration,
            CancellationToken cancellationToken)
            => Task.FromResult<JobLeaseClaim?>(null);

        public Task<bool> TryRenewAsync(
            Guid jobId,
            string leaseOwner,
            DateTimeOffset now,
            DateTimeOffset leaseExpiresAt,
            CancellationToken cancellationToken)
            => Task.FromResult(true);

        public Task<IReadOnlyList<Guid>> ReclaimExpiredAsync(
            DateTimeOffset now,
            string actor,
            CancellationToken cancellationToken)
        {
            ReclaimCalls++;
            ReclaimNow = now;
            ReclaimActor = actor;
            return Task.FromResult(ReclaimResult);
        }
    }

    private sealed class FakeReportProvider(SpoolScanReport? report) : ISpoolScanReportProvider
    {
        public int GetLatestCalls { get; private set; }

        public SpoolScanReport? GetLatest()
        {
            GetLatestCalls++;
            return report;
        }
    }

    private sealed class SequenceTimeProvider : TimeProvider
    {
        private readonly Queue<DateTimeOffset> _times;

        public SequenceTimeProvider(params DateTimeOffset[] times)
        {
            _times = new Queue<DateTimeOffset>(times);
        }

        public override DateTimeOffset GetUtcNow()
            => _times.Count > 0 ? _times.Dequeue() : DateTimeOffset.MaxValue;
    }
}
