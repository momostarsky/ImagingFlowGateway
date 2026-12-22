using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Jobs;

namespace ImagingFlow.Gateway.UnitTests.Jobs;

public sealed class QueueSchedulerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Options_UseExpectedDefaults()
    {
        var options = new QueueSchedulerOptions();

        Assert.Equal(QueueSchedulerOptions.DefaultWorkerCount, options.WorkerCount);
        Assert.Equal(TimeSpan.FromSeconds(60), options.LeaseDuration);
        Assert.Equal(TimeSpan.FromSeconds(20), options.LeaseRenewInterval);
        Assert.Equal(TimeSpan.FromSeconds(2), options.PollInterval);
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void Options_Validate_RejectsWorkerCountOutOfRange()
    {
        var low = new QueueSchedulerOptions { WorkerCount = 0 };
        var high = new QueueSchedulerOptions { WorkerCount = QueueSchedulerOptions.MaxWorkerCount + 1 };

        Assert.Contains(low.Validate(), error => error.Contains("WorkerCount", StringComparison.Ordinal));
        Assert.Contains(high.Validate(), error => error.Contains("WorkerCount", StringComparison.Ordinal));
    }

    [Fact]
    public void Options_Validate_RejectsNonPositiveIntervals()
    {
        var options = new QueueSchedulerOptions
        {
            LeaseDuration = TimeSpan.Zero,
            LeaseRenewInterval = TimeSpan.Zero,
            PollInterval = TimeSpan.Zero,
        };

        var errors = options.Validate();

        Assert.Contains(errors, error => error.Contains("LeaseDuration", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("LeaseRenewInterval", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("PollInterval", StringComparison.Ordinal));
    }

    [Fact]
    public void Options_Validate_RejectsRenewNotLessThanLease()
    {
        var equal = new QueueSchedulerOptions
        {
            LeaseDuration = TimeSpan.FromSeconds(30),
            LeaseRenewInterval = TimeSpan.FromSeconds(30),
        };
        var greater = new QueueSchedulerOptions
        {
            LeaseDuration = TimeSpan.FromSeconds(30),
            LeaseRenewInterval = TimeSpan.FromSeconds(40),
        };

        Assert.Contains(equal.Validate(), error => error.Contains("must be less than", StringComparison.Ordinal));
        Assert.Contains(greater.Validate(), error => error.Contains("must be less than", StringComparison.Ordinal));
    }

    [Fact]
    public void Constructor_Throws_ForNullDependencies()
    {
        var store = new FakeLeaseStore();
        var options = new QueueSchedulerOptions();
        var timeProvider = new FakeTimeProvider(Now);

        Assert.Throws<ArgumentNullException>(() => new QueueScheduler(null!, options, timeProvider));
        Assert.Throws<ArgumentNullException>(() => new QueueScheduler(store, null!, timeProvider));
        Assert.Throws<ArgumentNullException>(() => new QueueScheduler(store, options, null!));
    }

    [Fact]
    public void Constructor_Throws_ForInvalidOptions()
    {
        var options = new QueueSchedulerOptions { WorkerCount = 0 };

        var exception = Assert.Throws<ArgumentException>(
            () => new QueueScheduler(new FakeLeaseStore(), options, new FakeTimeProvider(Now)));

        Assert.Contains("Invalid queue scheduler options", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Properties_ExposeConfiguredValues()
    {
        var options = new QueueSchedulerOptions
        {
            WorkerCount = 3,
            LeaseDuration = TimeSpan.FromSeconds(45),
            LeaseRenewInterval = TimeSpan.FromSeconds(15),
            PollInterval = TimeSpan.FromMilliseconds(500),
        };

        var scheduler = new QueueScheduler(new FakeLeaseStore(), options, new FakeTimeProvider(Now));

        Assert.Equal(3, scheduler.WorkerCount);
        Assert.Equal(TimeSpan.FromSeconds(45), scheduler.LeaseDuration);
        Assert.Equal(TimeSpan.FromSeconds(15), scheduler.LeaseRenewInterval);
        Assert.Equal(TimeSpan.FromMilliseconds(500), scheduler.PollInterval);
    }

    [Fact]
    public async Task TryClaimNextAsync_PassesWorkerTimeAndLeaseDurationToStore()
    {
        var store = new FakeLeaseStore();
        var options = new QueueSchedulerOptions
        {
            LeaseDuration = TimeSpan.FromSeconds(90),
            LeaseRenewInterval = TimeSpan.FromSeconds(30),
        };
        var scheduler = new QueueScheduler(store, options, new FakeTimeProvider(Now));

        var result = await scheduler.TryClaimNextAsync("worker:1", CancellationToken.None);

        Assert.Null(result);
        Assert.Equal("worker:1", store.ClaimOwner);
        Assert.Equal(Now, store.ClaimNow);
        Assert.Equal(TimeSpan.FromSeconds(90), store.ClaimDuration);
    }

    [Fact]
    public async Task TryRenewAsync_ComputesNewExpiryFromCurrentTime()
    {
        var store = new FakeLeaseStore();
        var options = new QueueSchedulerOptions
        {
            LeaseDuration = TimeSpan.FromSeconds(60),
            LeaseRenewInterval = TimeSpan.FromSeconds(20),
        };
        var scheduler = new QueueScheduler(store, options, new FakeTimeProvider(Now));
        var jobId = Guid.NewGuid();

        var renewed = await scheduler.TryRenewAsync(jobId, "worker:1", CancellationToken.None);

        Assert.True(renewed);
        Assert.Equal(jobId, store.RenewJobId);
        Assert.Equal("worker:1", store.RenewOwner);
        Assert.Equal(Now, store.RenewNow);
        Assert.Equal(Now.AddSeconds(60), store.RenewExpiresAt);
    }

    [Fact]
    public async Task ReclaimExpiredAsync_UsesSchedulerActorAndCurrentTime()
    {
        var reclaimedId = Guid.NewGuid();
        var store = new FakeLeaseStore { ReclaimResult = [reclaimedId] };
        var scheduler = new QueueScheduler(store, new QueueSchedulerOptions(), new FakeTimeProvider(Now));

        var reclaimed = await scheduler.ReclaimExpiredAsync(CancellationToken.None);

        Assert.Equal([reclaimedId], reclaimed);
        Assert.Equal(Now, store.ReclaimNow);
        Assert.Equal(QueueScheduler.ReclaimActor, store.ReclaimActor);
    }

    [Fact]
    public void IsLeaseExpired_ReturnsFalse_BeforeExpiry()
    {
        var scheduler = new QueueScheduler(new FakeLeaseStore(), new QueueSchedulerOptions(), new FakeTimeProvider(Now));
        var lease = CreateLease(Now.AddSeconds(1));

        Assert.False(scheduler.IsLeaseExpired(lease));
    }

    [Fact]
    public void IsLeaseExpired_ReturnsTrue_AtExpiryBoundary()
    {
        var scheduler = new QueueScheduler(new FakeLeaseStore(), new QueueSchedulerOptions(), new FakeTimeProvider(Now));
        var lease = CreateLease(Now);

        Assert.True(scheduler.IsLeaseExpired(lease));
    }

    [Fact]
    public void IsLeaseExpired_ReturnsTrue_AfterExpiry()
    {
        var scheduler = new QueueScheduler(new FakeLeaseStore(), new QueueSchedulerOptions(), new FakeTimeProvider(Now));
        var lease = CreateLease(Now.AddSeconds(-1));

        Assert.True(scheduler.IsLeaseExpired(lease));
    }

    [Fact]
    public void IsLeaseExpired_Throws_ForNullLease()
    {
        var scheduler = new QueueScheduler(new FakeLeaseStore(), new QueueSchedulerOptions(), new FakeTimeProvider(Now));

        Assert.Throws<ArgumentNullException>(() => scheduler.IsLeaseExpired(null!));
    }

    [Fact]
    public void CreateInstanceId_ContainsMachineAndProcess_AndIsUnique()
    {
        var first = QueueWorkerIdentity.CreateInstanceId();
        var second = QueueWorkerIdentity.CreateInstanceId();

        Assert.Contains(Environment.MachineName, first, StringComparison.Ordinal);
        Assert.Contains($":{Environment.ProcessId}:", first, StringComparison.Ordinal);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void CreateWorkerId_UsesIndexSuffix()
    {
        var workerId = QueueWorkerIdentity.CreateWorkerId("instance-a", 2);

        Assert.Equal("instance-a:w2", workerId);
    }

    [Fact]
    public void CreateWorkerId_IsUniquePerWorkerIndex()
    {
        var instanceId = QueueWorkerIdentity.CreateInstanceId();

        var workerIds = Enumerable.Range(0, QueueSchedulerOptions.MaxWorkerCount)
            .Select(index => QueueWorkerIdentity.CreateWorkerId(instanceId, index))
            .ToList();

        Assert.Equal(workerIds.Count, workerIds.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void CreateWorkerId_TruncatesPrefixToLeaseOwnerLimit()
    {
        var longInstanceId = new string('x', JobLeaseLimits.MaxLeaseOwnerLength + 50);

        var workerId = QueueWorkerIdentity.CreateWorkerId(longInstanceId, 3);

        Assert.Equal(JobLeaseLimits.MaxLeaseOwnerLength, workerId.Length);
        Assert.EndsWith(":w3", workerId, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void CreateWorkerId_Throws_ForBlankInstanceId(string? instanceId)
    {
        Assert.Throws<ArgumentException>(() => QueueWorkerIdentity.CreateWorkerId(instanceId!, 0));
    }

    [Fact]
    public void CreateWorkerId_Throws_ForNegativeIndex()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => QueueWorkerIdentity.CreateWorkerId("instance", -1));
    }

    private static JobLeaseClaim CreateLease(DateTimeOffset expiresAt)
    {
        var claim = new TransferJobClaim(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            0,
            "1.2.3.4",
            "spool/objects/ab/cd/x.dcm",
            "ABCDEF",
            1024);
        return new JobLeaseClaim(claim, "worker:1", Now.AddMinutes(-1), expiresAt);
    }

    private sealed class FakeLeaseStore : IJobLeaseStore
    {
        public string? ClaimOwner { get; private set; }

        public DateTimeOffset ClaimNow { get; private set; }

        public TimeSpan ClaimDuration { get; private set; }

        public Guid RenewJobId { get; private set; }

        public string? RenewOwner { get; private set; }

        public DateTimeOffset RenewNow { get; private set; }

        public DateTimeOffset RenewExpiresAt { get; private set; }

        public DateTimeOffset ReclaimNow { get; private set; }

        public string? ReclaimActor { get; private set; }

        public IReadOnlyList<Guid> ReclaimResult { get; init; } = [];

        public Task<JobLeaseClaim?> TryClaimNextAsync(
            string leaseOwner,
            DateTimeOffset now,
            TimeSpan leaseDuration,
            CancellationToken cancellationToken)
        {
            ClaimOwner = leaseOwner;
            ClaimNow = now;
            ClaimDuration = leaseDuration;
            return Task.FromResult<JobLeaseClaim?>(null);
        }

        public Task<bool> TryRenewAsync(
            Guid jobId,
            string leaseOwner,
            DateTimeOffset now,
            DateTimeOffset leaseExpiresAt,
            CancellationToken cancellationToken)
        {
            RenewJobId = jobId;
            RenewOwner = leaseOwner;
            RenewNow = now;
            RenewExpiresAt = leaseExpiresAt;
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<Guid>> ReclaimExpiredAsync(
            DateTimeOffset now,
            string actor,
            CancellationToken cancellationToken)
        {
            ReclaimNow = now;
            ReclaimActor = actor;
            return Task.FromResult(ReclaimResult);
        }
    }

    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
