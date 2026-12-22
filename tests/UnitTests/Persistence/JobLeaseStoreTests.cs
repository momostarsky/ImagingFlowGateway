using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class JobLeaseStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new JobLeaseStore(null!));
    }

    [Fact]
    public async Task TryClaimNextAsync_ReturnsNull_WhenNoJobs()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new JobLeaseStore(database);

        var claim = await store.TryClaimNextAsync("worker:1", Now, TimeSpan.FromSeconds(60), CancellationToken.None);

        Assert.Null(claim);
    }

    [Fact]
    public async Task TryClaimNextAsync_ClaimsPendingJob_ResetsFieldsAndWritesAudit()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (_, _, jobId) = await SeedAsync(database, new SeedOptions
        {
            Status = TransferJobStatus.Pending,
            NextRetryAt = Now.AddMinutes(-5),
            LastErrorCode = "PREVIOUS_ERROR",
            LastErrorMessage = "previous error",
            StatusChangedAt = Now.AddMinutes(-10),
        });
        var store = new JobLeaseStore(database);

        var lease = await store.TryClaimNextAsync(
            "  worker:1  ",
            Now,
            TimeSpan.FromSeconds(60),
            CancellationToken.None);

        Assert.NotNull(lease);
        Assert.Equal(jobId, lease.Job.JobId);
        Assert.Equal("1.2.3.4", lease.Job.SopInstanceUid);
        Assert.Equal("spool/objects/ab/cd/x.dcm", lease.Job.FilePath);
        Assert.Equal("ABCDEF", lease.Job.Checksum);
        Assert.Equal(1024, lease.Job.SizeBytes);
        Assert.Equal(0, lease.Job.Attempts);
        Assert.Equal("worker:1", lease.LeaseOwner);
        Assert.Equal(Now, lease.AcquiredAt);
        Assert.Equal(Now.AddSeconds(60), lease.ExpiresAt);

        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync();
        Assert.Equal(TransferJobStatus.InProgress, job.Status);
        Assert.Equal("worker:1", job.LeaseOwner);
        Assert.Equal(Now.AddSeconds(60), job.LeaseExpiresAt);
        Assert.Equal(Now, job.StatusChangedAt);
        Assert.Null(job.NextRetryAt);
        Assert.Null(job.LastErrorCode);
        Assert.Null(job.LastErrorMessage);
        Assert.Equal(0, job.Attempts);

        var audit = await context.AuditEvents.SingleAsync();
        Assert.Equal("worker:1", audit.Actor);
        Assert.Equal(TransferJobAuditActions.Claimed, audit.Action);
        Assert.Equal($"transfer_job:{jobId:D}", audit.Resource);
        Assert.Equal(Now, audit.Timestamp);
        Assert.Equal(AuditOutcome.Success, audit.Outcome);
    }

    [Fact]
    public async Task TryClaimNextAsync_SkipsRetryWaitJob_UntilNextRetryAtReached()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (_, _, jobId) = await SeedAsync(database, new SeedOptions
        {
            Status = TransferJobStatus.RetryWait,
            NextRetryAt = Now.AddMinutes(5),
        });
        var store = new JobLeaseStore(database);

        var early = await store.TryClaimNextAsync("worker:1", Now, TimeSpan.FromSeconds(60), CancellationToken.None);
        var due = await store.TryClaimNextAsync(
            "worker:1",
            Now.AddMinutes(5),
            TimeSpan.FromSeconds(60),
            CancellationToken.None);

        Assert.Null(early);
        Assert.NotNull(due);
        Assert.Equal(jobId, due.Job.JobId);
    }

    [Fact]
    public async Task TryClaimNextAsync_ClaimsRetryWaitJob_WhenNextRetryAtNull()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        await SeedAsync(database, new SeedOptions
        {
            Status = TransferJobStatus.RetryWait,
            NextRetryAt = null,
        });
        var store = new JobLeaseStore(database);

        var lease = await store.TryClaimNextAsync("worker:1", Now, TimeSpan.FromSeconds(60), CancellationToken.None);

        Assert.NotNull(lease);
    }

    [Fact]
    public async Task TryClaimNextAsync_SkipsInProgressJob_EvenWhenLeaseExpired()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        await SeedAsync(database, new SeedOptions
        {
            Status = TransferJobStatus.InProgress,
            LeaseOwner = "worker:old",
            LeaseExpiresAt = Now.AddSeconds(-5),
        });
        var store = new JobLeaseStore(database);

        var lease = await store.TryClaimNextAsync("worker:1", Now, TimeSpan.FromSeconds(60), CancellationToken.None);

        Assert.Null(lease);
    }

    [Fact]
    public async Task TryClaimNextAsync_SkipsTerminalJobs()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        await SeedAsync(database, new SeedOptions { Status = TransferJobStatus.Delivered });
        await SeedAsync(database, new SeedOptions { Status = TransferJobStatus.Failed });
        await SeedAsync(database, new SeedOptions { Status = TransferJobStatus.DeadLetter });
        await SeedAsync(database, new SeedOptions { Status = TransferJobStatus.Cancelled });
        var store = new JobLeaseStore(database);

        var lease = await store.TryClaimNextAsync("worker:1", Now, TimeSpan.FromSeconds(60), CancellationToken.None);

        Assert.Null(lease);
    }

    [Fact]
    public async Task TryClaimNextAsync_SkipsJobWithoutDicomObject()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (_, _, jobId) = await SeedAsync(database, new SeedOptions { WithObject = false });
        var store = new JobLeaseStore(database);

        var lease = await store.TryClaimNextAsync("worker:1", Now, TimeSpan.FromSeconds(60), CancellationToken.None);

        Assert.Null(lease);
        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync(candidate => candidate.Id == jobId);
        Assert.Equal(TransferJobStatus.Pending, job.Status);
        Assert.Null(job.LeaseOwner);
        Assert.Equal(0, await context.AuditEvents.CountAsync());
    }

    [Theory]
    [InlineData(TransferJobStatus.Pending)]
    [InlineData(TransferJobStatus.RetryWait)]
    public async Task TryClaimNextAsync_SkipsPausedJob_AndClaimsAfterResume(TransferJobStatus status)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (_, _, jobId) = await SeedAsync(database, new SeedOptions
        {
            Status = status,
            NextRetryAt = null,
        });
        await using (var seedContext = database.CreateDbContext())
        {
            seedContext.SystemSettings.Add(new SystemSetting
            {
                Key = TransferJobPauseKeys.ForJob(jobId),
                Value = TransferJobPauseKeys.PausedValue,
                UpdatedAt = Now,
            });
            await seedContext.SaveChangesAsync();
        }

        var store = new JobLeaseStore(database);
        var paused = await store.TryClaimNextAsync("worker:1", Now, TimeSpan.FromSeconds(60), CancellationToken.None);
        Assert.Null(paused);
        await using (var checkContext = database.CreateDbContext())
        {
            Assert.Equal(0, await checkContext.AuditEvents.CountAsync());
            var job = await checkContext.TransferJobs.SingleAsync(candidate => candidate.Id == jobId);
            Assert.Equal(status, job.Status);
        }

        await using (var resumeContext = database.CreateDbContext())
        {
            var setting = await resumeContext.SystemSettings.SingleAsync();
            resumeContext.SystemSettings.Remove(setting);
            await resumeContext.SaveChangesAsync();
        }

        var resumed = await store.TryClaimNextAsync("worker:1", Now, TimeSpan.FromSeconds(60), CancellationToken.None);
        Assert.NotNull(resumed);
        Assert.Equal(jobId, resumed.Job.JobId);
    }

    [Fact]
    public async Task TryClaimNextAsync_ClaimsInJobIdOrder()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var firstId = new Guid("00000000-0000-0000-0000-000000000001");
        var secondId = new Guid("00000000-0000-0000-0000-000000000002");
        await SeedAsync(database, new SeedOptions { JobId = secondId });
        await SeedAsync(database, new SeedOptions { JobId = firstId });
        var store = new JobLeaseStore(database);

        var first = await store.TryClaimNextAsync("worker:1", Now, TimeSpan.FromSeconds(60), CancellationToken.None);
        var second = await store.TryClaimNextAsync("worker:2", Now, TimeSpan.FromSeconds(60), CancellationToken.None);
        var third = await store.TryClaimNextAsync("worker:3", Now, TimeSpan.FromSeconds(60), CancellationToken.None);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(third);
        Assert.Equal(firstId, first.Job.JobId);
        Assert.Equal(secondId, second.Job.JobId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task TryClaimNextAsync_Throws_ForBlankLeaseOwner(string? owner)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new JobLeaseStore(database);

        await Assert.ThrowsAsync<ArgumentException>(
            () => store.TryClaimNextAsync(owner!, Now, TimeSpan.FromSeconds(60), CancellationToken.None));
    }

    [Fact]
    public async Task TryClaimNextAsync_Throws_ForOverlongLeaseOwner()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new JobLeaseStore(database);
        var owner = new string('x', JobLeaseLimits.MaxLeaseOwnerLength + 1);

        await Assert.ThrowsAsync<ArgumentException>(
            () => store.TryClaimNextAsync(owner, Now, TimeSpan.FromSeconds(60), CancellationToken.None));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task TryClaimNextAsync_Throws_ForNonPositiveLeaseDuration(int seconds)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new JobLeaseStore(database);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => store.TryClaimNextAsync("worker:1", Now, TimeSpan.FromSeconds(seconds), CancellationToken.None));
    }

    [Fact]
    public async Task TryRenewAsync_ExtendsLease_WhenOwnerMatchesActiveLease()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (_, _, jobId) = await SeedAsync(database, new SeedOptions
        {
            Status = TransferJobStatus.InProgress,
            LeaseOwner = "worker:1",
            LeaseExpiresAt = Now.AddSeconds(10),
        });
        var store = new JobLeaseStore(database);

        var renewed = await store.TryRenewAsync(
            jobId,
            "worker:1",
            Now,
            Now.AddSeconds(60),
            CancellationToken.None);

        Assert.True(renewed);
        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync();
        Assert.Equal(TransferJobStatus.InProgress, job.Status);
        Assert.Equal("worker:1", job.LeaseOwner);
        Assert.Equal(Now.AddSeconds(60), job.LeaseExpiresAt);
        Assert.Equal(0, await context.AuditEvents.CountAsync());
    }

    [Fact]
    public async Task TryRenewAsync_ReturnsFalse_WhenOwnerDiffers()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (_, _, jobId) = await SeedAsync(database, new SeedOptions
        {
            Status = TransferJobStatus.InProgress,
            LeaseOwner = "worker:1",
            LeaseExpiresAt = Now.AddSeconds(10),
        });
        var store = new JobLeaseStore(database);

        var renewed = await store.TryRenewAsync(
            jobId,
            "worker:2",
            Now,
            Now.AddSeconds(60),
            CancellationToken.None);

        Assert.False(renewed);
        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync();
        Assert.Equal(Now.AddSeconds(10), job.LeaseExpiresAt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public async Task TryRenewAsync_ReturnsFalse_WhenLeaseExpiredOrAtBoundary(int offsetSeconds)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var leaseExpiresAt = Now.AddSeconds(offsetSeconds);
        var (_, _, jobId) = await SeedAsync(database, new SeedOptions
        {
            Status = TransferJobStatus.InProgress,
            LeaseOwner = "worker:1",
            LeaseExpiresAt = leaseExpiresAt,
        });
        var store = new JobLeaseStore(database);

        var renewed = await store.TryRenewAsync(
            jobId,
            "worker:1",
            Now,
            Now.AddSeconds(60),
            CancellationToken.None);

        Assert.False(renewed);
        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync();
        Assert.Equal(leaseExpiresAt, job.LeaseExpiresAt);
    }

    [Fact]
    public async Task TryRenewAsync_ReturnsFalse_WhenLeaseExpiresAtNull()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (_, _, jobId) = await SeedAsync(database, new SeedOptions
        {
            Status = TransferJobStatus.InProgress,
            LeaseOwner = "worker:1",
            LeaseExpiresAt = null,
        });
        var store = new JobLeaseStore(database);

        var renewed = await store.TryRenewAsync(
            jobId,
            "worker:1",
            Now,
            Now.AddSeconds(60),
            CancellationToken.None);

        Assert.False(renewed);
    }

    [Fact]
    public async Task TryRenewAsync_ReturnsFalse_WhenStatusIsNotInProgress()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (_, _, jobId) = await SeedAsync(database, new SeedOptions
        {
            Status = TransferJobStatus.Pending,
            LeaseOwner = "worker:1",
            LeaseExpiresAt = Now.AddSeconds(10),
        });
        var store = new JobLeaseStore(database);

        var renewed = await store.TryRenewAsync(
            jobId,
            "worker:1",
            Now,
            Now.AddSeconds(60),
            CancellationToken.None);

        Assert.False(renewed);
    }

    [Fact]
    public async Task TryRenewAsync_ReturnsFalse_ForUnknownJob()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new JobLeaseStore(database);

        var renewed = await store.TryRenewAsync(
            Guid.NewGuid(),
            "worker:1",
            Now,
            Now.AddSeconds(60),
            CancellationToken.None);

        Assert.False(renewed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task TryRenewAsync_Throws_WhenNewExpiryNotAfterNow(int offsetSeconds)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new JobLeaseStore(database);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => store.TryRenewAsync(
                Guid.NewGuid(),
                "worker:1",
                Now,
                Now.AddSeconds(offsetSeconds),
                CancellationToken.None));
    }

    [Fact]
    public async Task ReclaimExpiredAsync_ReclaimsOnlyExpiredInProgressJobs_PreservesAttempts_AndWritesAudit()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var expiredId = Guid.NewGuid();
        var expiredWithoutTimestampId = Guid.NewGuid();
        var activeId = Guid.NewGuid();
        await SeedAsync(database, new SeedOptions
        {
            JobId = expiredId,
            Status = TransferJobStatus.InProgress,
            Attempts = 3,
            LeaseOwner = "worker:crashed",
            LeaseExpiresAt = Now.AddSeconds(-1),
            NextRetryAt = Now.AddMinutes(5),
            LastErrorCode = "OLD_ERROR",
            LastErrorMessage = "old error",
            StatusChangedAt = Now.AddMinutes(-2),
        });
        await SeedAsync(database, new SeedOptions
        {
            JobId = expiredWithoutTimestampId,
            Status = TransferJobStatus.InProgress,
            LeaseOwner = "worker:noexpiry",
            LeaseExpiresAt = null,
        });
        await SeedAsync(database, new SeedOptions
        {
            JobId = activeId,
            Status = TransferJobStatus.InProgress,
            Attempts = 1,
            LeaseOwner = "worker:active",
            LeaseExpiresAt = Now.AddSeconds(1),
        });
        var store = new JobLeaseStore(database);

        var reclaimed = await store.ReclaimExpiredAsync(Now, "QUEUE_SCHEDULER", CancellationToken.None);

        Assert.Equal(2, reclaimed.Count);
        Assert.Contains(expiredId, reclaimed);
        Assert.Contains(expiredWithoutTimestampId, reclaimed);
        Assert.DoesNotContain(activeId, reclaimed);

        await using var context = database.CreateDbContext();
        var expired = await context.TransferJobs.SingleAsync(candidate => candidate.Id == expiredId);
        Assert.Equal(TransferJobStatus.Pending, expired.Status);
        Assert.Null(expired.LeaseOwner);
        Assert.Null(expired.LeaseExpiresAt);
        Assert.Null(expired.NextRetryAt);
        Assert.Null(expired.LastErrorCode);
        Assert.Null(expired.LastErrorMessage);
        Assert.Equal(Now, expired.StatusChangedAt);
        Assert.Equal(3, expired.Attempts);

        var expiredWithoutTimestamp = await context.TransferJobs
            .SingleAsync(candidate => candidate.Id == expiredWithoutTimestampId);
        Assert.Equal(TransferJobStatus.Pending, expiredWithoutTimestamp.Status);
        Assert.Null(expiredWithoutTimestamp.LeaseOwner);
        Assert.Null(expiredWithoutTimestamp.LeaseExpiresAt);

        var active = await context.TransferJobs.SingleAsync(candidate => candidate.Id == activeId);
        Assert.Equal(TransferJobStatus.InProgress, active.Status);
        Assert.Equal("worker:active", active.LeaseOwner);
        Assert.Equal(Now.AddSeconds(1), active.LeaseExpiresAt);
        Assert.Equal(1, active.Attempts);

        var audits = await context.AuditEvents.OrderBy(audit => audit.Resource).ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, audit =>
        {
            Assert.Equal("QUEUE_SCHEDULER", audit.Actor);
            Assert.Equal(TransferJobAuditActions.LeaseExpired, audit.Action);
            Assert.Equal(Now, audit.Timestamp);
            Assert.Equal(AuditOutcome.Success, audit.Outcome);
        });
        Assert.Contains(audits, audit => audit.Resource == $"transfer_job:{expiredId:D}");
        Assert.Contains(audits, audit => audit.Resource == $"transfer_job:{expiredWithoutTimestampId:D}");
    }

    [Fact]
    public async Task ReclaimExpiredAsync_ReturnsEmpty_WhenNoExpiredLeases()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        await SeedAsync(database, new SeedOptions
        {
            Status = TransferJobStatus.InProgress,
            LeaseOwner = "worker:1",
            LeaseExpiresAt = Now.AddSeconds(30),
        });
        await SeedAsync(database, new SeedOptions { Status = TransferJobStatus.Pending });
        var store = new JobLeaseStore(database);

        var reclaimed = await store.ReclaimExpiredAsync(Now, "QUEUE_SCHEDULER", CancellationToken.None);

        Assert.Empty(reclaimed);
        await using var context = database.CreateDbContext();
        Assert.Equal(0, await context.AuditEvents.CountAsync());
    }

    [Fact]
    public async Task ReclaimExpiredAsync_TruncatesActor()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        await SeedAsync(database, new SeedOptions
        {
            Status = TransferJobStatus.InProgress,
            LeaseOwner = "worker:1",
            LeaseExpiresAt = Now,
        });
        var store = new JobLeaseStore(database);
        var actor = new string('a', JobLeaseLimits.MaxActorLength + 20);

        await store.ReclaimExpiredAsync(Now, actor, CancellationToken.None);

        await using var context = database.CreateDbContext();
        var audit = await context.AuditEvents.SingleAsync();
        Assert.Equal(JobLeaseLimits.MaxActorLength, audit.Actor.Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ReclaimExpiredAsync_Throws_ForBlankActor(string? actor)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new JobLeaseStore(database);

        await Assert.ThrowsAsync<ArgumentException>(
            () => store.ReclaimExpiredAsync(Now, actor!, CancellationToken.None));
    }

    [Fact]
    public async Task ReclaimExpiredAsync_ReclaimedJobCanBeClaimedAgain_WithoutIncreasingAttempts()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (_, _, jobId) = await SeedAsync(database, new SeedOptions
        {
            Status = TransferJobStatus.InProgress,
            Attempts = 2,
            LeaseOwner = "worker:crashed",
            LeaseExpiresAt = Now.AddSeconds(-10),
        });
        var store = new JobLeaseStore(database);

        var reclaimed = await store.ReclaimExpiredAsync(Now, "QUEUE_SCHEDULER", CancellationToken.None);
        var lease = await store.TryClaimNextAsync(
            "worker:new",
            Now,
            TimeSpan.FromSeconds(60),
            CancellationToken.None);

        Assert.Equal([jobId], reclaimed);
        Assert.NotNull(lease);
        Assert.Equal(2, lease.Job.Attempts);
        Assert.Equal("worker:new", lease.LeaseOwner);
        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync();
        Assert.Equal(TransferJobStatus.InProgress, job.Status);
        Assert.Equal(2, job.Attempts);
        Assert.Equal("worker:new", job.LeaseOwner);
    }

    private static async Task<(Guid ObjectId, Guid NodeId, Guid JobId)> SeedAsync(
        CStorePersistenceTests.InMemoryGatewayDatabase database,
        SeedOptions options)
    {
        var objectId = Guid.NewGuid();
        var nodeId = Guid.NewGuid();
        var jobId = options.JobId ?? Guid.NewGuid();
        var seededAt = Now.AddHours(-1);

        await using var context = database.CreateDbContext();
        context.DicomNodes.Add(new DicomNode
        {
            Id = nodeId,
            Name = "Destination",
            AeTitle = "DEST",
            Host = "127.0.0.1",
            Port = 11112,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        });
        if (options.WithObject)
        {
            context.DicomObjects.Add(new DicomObject
            {
                Id = objectId,
                SopInstanceUid = "1.2.3.4",
                SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
                StudyUid = "1.2.3",
                SeriesUid = "1.2.3.1",
                Modality = "CT",
                FilePath = "spool/objects/ab/cd/x.dcm",
                Size = 1024,
                Checksum = "ABCDEF",
                SourceAeTitle = "SCU",
                ReceivedAt = seededAt,
            });
        }

        context.TransferJobs.Add(new TransferJob
        {
            Id = jobId,
            ObjectId = objectId,
            DestinationId = nodeId,
            Status = options.Status,
            Attempts = options.Attempts,
            NextRetryAt = options.NextRetryAt,
            LeaseOwner = options.LeaseOwner,
            LeaseExpiresAt = options.LeaseExpiresAt,
            LastErrorCode = options.LastErrorCode,
            LastErrorMessage = options.LastErrorMessage,
            StatusChangedAt = options.StatusChangedAt,
            CreatedAt = seededAt,
        });
        await context.SaveChangesAsync();

        return (objectId, nodeId, jobId);
    }

    private sealed class SeedOptions
    {
        public Guid? JobId { get; init; }

        public TransferJobStatus Status { get; init; } = TransferJobStatus.Pending;

        public int Attempts { get; init; }

        public DateTimeOffset? NextRetryAt { get; init; }

        public string? LeaseOwner { get; init; }

        public DateTimeOffset? LeaseExpiresAt { get; init; }

        public string? LastErrorCode { get; init; }

        public string? LastErrorMessage { get; init; }

        public DateTimeOffset StatusChangedAt { get; init; } = Now.AddHours(-1);

        public bool WithObject { get; init; } = true;
    }
}
