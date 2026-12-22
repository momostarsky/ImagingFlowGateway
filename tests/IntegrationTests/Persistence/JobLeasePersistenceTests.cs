using System.Collections.Concurrent;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Persistence;

public sealed class JobLeasePersistenceTests(PostgresContainerFixture fixture)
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
    public async Task ConcurrentWorkers_NeverClaimSameJobTwice()
    {
        await MigrateAsync();
        var now = TruncateToMicroseconds(DateTimeOffset.UtcNow);
        var jobIds = new List<Guid>();
        for (var index = 0; index < 12; index++)
        {
            var (jobId, _, _) = await SeedJobAsync(TransferJobStatus.Pending, now);
            jobIds.Add(jobId);
        }

        var store = new JobLeaseStore(new TestContextFactory(CreateContext));
        var claims = new ConcurrentBag<(string WorkerId, Guid JobId)>();
        var total = jobIds.Count;

        async Task WorkerLoopAsync(int workerIndex)
        {
            var workerId = $"worker-{workerIndex}";
            var idleStreak = 0;
            while (idleStreak < 40 && claims.Count < total)
            {
                var lease = await store.TryClaimNextAsync(
                    workerId,
                    now,
                    TimeSpan.FromMinutes(10),
                    CancellationToken.None);
                if (lease is null)
                {
                    idleStreak++;
                    await Task.Delay(25);
                    continue;
                }

                idleStreak = 0;
                claims.Add((workerId, lease.Job.JobId));
            }
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(WorkerLoopAsync));

        Assert.Equal(total, claims.Count);
        Assert.Equal(total, claims.Select(claim => claim.JobId).Distinct().Count());
        Assert.Equal(total, claims.GroupBy(claim => claim.JobId).Count(group => group.Count() == 1));

        await using var verification = CreateContext();
        var jobs = await verification.TransferJobs
            .AsNoTracking()
            .Where(job => jobIds.Contains(job.Id))
            .ToListAsync();
        Assert.Equal(total, jobs.Count);
        Assert.All(jobs, job =>
        {
            Assert.Equal(TransferJobStatus.InProgress, job.Status);
            Assert.False(string.IsNullOrWhiteSpace(job.LeaseOwner));
            Assert.Equal(now.AddMinutes(10), job.LeaseExpiresAt);
            Assert.Equal(now, job.StatusChangedAt);
            Assert.Null(job.NextRetryAt);
            Assert.Null(job.LastErrorCode);
            Assert.Null(job.LastErrorMessage);
        });

        var resources = jobIds.Select(jobId => $"transfer_job:{jobId:D}").ToArray();
        var audits = await verification.AuditEvents
            .AsNoTracking()
            .Where(audit => audit.Action == TransferJobAuditActions.Claimed && resources.Contains(audit.Resource))
            .ToListAsync();
        Assert.Equal(total, audits.Count);
        foreach (var jobId in jobIds)
        {
            var resource = $"transfer_job:{jobId:D}";
            var matching = audits.Where(audit => audit.Resource == resource).ToList();
            Assert.Single(matching);
        }
    }

    [Fact]
    public async Task ReclaimExpiredAsync_ReclaimsPersistedLeases_PreservesAttempts_AndWritesAudit()
    {
        await MigrateAsync();
        var now = TruncateToMicroseconds(DateTimeOffset.UtcNow);
        var (expiredId, _, _) = await SeedJobAsync(
            TransferJobStatus.InProgress,
            now,
            attempts: 2,
            leaseOwner: "dead-worker",
            leaseExpiresAt: now.AddMinutes(-1),
            lastErrorCode: "OLD_ERROR",
            lastErrorMessage: "old error",
            nextRetryAt: now.AddMinutes(5));
        var (activeId, _, _) = await SeedJobAsync(
            TransferJobStatus.InProgress,
            now,
            attempts: 1,
            leaseOwner: "active-worker",
            leaseExpiresAt: now.AddMinutes(1));
        var store = new JobLeaseStore(new TestContextFactory(CreateContext));

        var reclaimed = await store.ReclaimExpiredAsync(now, "QUEUE_SCHEDULER", CancellationToken.None);

        Assert.Equal([expiredId], reclaimed);

        await using (var verification = CreateContext())
        {
            var expired = await verification.TransferJobs.SingleAsync(job => job.Id == expiredId);
            Assert.Equal(TransferJobStatus.Pending, expired.Status);
            Assert.Equal(2, expired.Attempts);
            Assert.Null(expired.LeaseOwner);
            Assert.Null(expired.LeaseExpiresAt);
            Assert.Null(expired.NextRetryAt);
            Assert.Null(expired.LastErrorCode);
            Assert.Null(expired.LastErrorMessage);
            Assert.Equal(now, expired.StatusChangedAt);

            var active = await verification.TransferJobs.SingleAsync(job => job.Id == activeId);
            Assert.Equal(TransferJobStatus.InProgress, active.Status);
            Assert.Equal("active-worker", active.LeaseOwner);
            Assert.Equal(now.AddMinutes(1), active.LeaseExpiresAt);
            Assert.Equal(1, active.Attempts);

            var audit = await verification.AuditEvents
                .SingleAsync(item => item.Resource == $"transfer_job:{expiredId:D}");
            Assert.Equal("QUEUE_SCHEDULER", audit.Actor);
            Assert.Equal(TransferJobAuditActions.LeaseExpired, audit.Action);
            Assert.Equal(now, audit.Timestamp);
            Assert.Equal(AuditOutcome.Success, audit.Outcome);
        }

        var lease = await store.TryClaimNextAsync(
            "replacement-worker",
            now,
            TimeSpan.FromMinutes(10),
            CancellationToken.None);

        Assert.NotNull(lease);
        Assert.Equal(expiredId, lease.Job.JobId);
        Assert.Equal(2, lease.Job.Attempts);
        Assert.Equal("replacement-worker", lease.LeaseOwner);
    }

    [Fact]
    public async Task TryRenewAsync_OnlyExtendsActiveLeaseForOwningWorker()
    {
        await MigrateAsync();
        var now = TruncateToMicroseconds(DateTimeOffset.UtcNow);
        var (jobId, _, _) = await SeedJobAsync(
            TransferJobStatus.InProgress,
            now,
            leaseOwner: "worker-1",
            leaseExpiresAt: now.AddSeconds(30));
        var store = new JobLeaseStore(new TestContextFactory(CreateContext));

        var wrongOwner = await store.TryRenewAsync(
            jobId,
            "worker-2",
            now,
            now.AddSeconds(60),
            CancellationToken.None);
        var extended = await store.TryRenewAsync(
            jobId,
            "worker-1",
            now,
            now.AddSeconds(60),
            CancellationToken.None);

        Assert.False(wrongOwner);
        Assert.True(extended);

        await using (var verification = CreateContext())
        {
            var job = await verification.TransferJobs.SingleAsync(candidate => candidate.Id == jobId);
            Assert.Equal(TransferJobStatus.InProgress, job.Status);
            Assert.Equal("worker-1", job.LeaseOwner);
            Assert.Equal(now.AddSeconds(60), job.LeaseExpiresAt);
            Assert.Equal(0, await verification.AuditEvents.CountAsync());
        }

        var expiredRenewal = await store.TryRenewAsync(
            jobId,
            "worker-1",
            now.AddSeconds(61),
            now.AddSeconds(120),
            CancellationToken.None);
        Assert.False(expiredRenewal);

        await using (var verification = CreateContext())
        {
            var job = await verification.TransferJobs.SingleAsync(candidate => candidate.Id == jobId);
            Assert.Equal(now.AddSeconds(60), job.LeaseExpiresAt);
        }
    }

    private async Task MigrateAsync()
    {
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    private async Task<(Guid JobId, Guid ObjectId, Guid DestinationId)> SeedJobAsync(
        TransferJobStatus status,
        DateTimeOffset now,
        int attempts = 0,
        string? leaseOwner = null,
        DateTimeOffset? leaseExpiresAt = null,
        string? lastErrorCode = null,
        string? lastErrorMessage = null,
        DateTimeOffset? nextRetryAt = null)
    {
        var nodeId = Guid.NewGuid();
        var objectId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        await using var context = CreateContext();
        context.DicomNodes.Add(new DicomNode
        {
            Id = nodeId,
            Name = "Destination",
            AeTitle = $"D{Guid.NewGuid():N}"[..16],
            Host = "127.0.0.1",
            Port = 11112,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        });
        context.DicomObjects.Add(new DicomObject
        {
            Id = objectId,
            SopInstanceUid = $"1.2.826.0.1.3680043.8.498.{Guid.NewGuid():N}",
            SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
            StudyUid = "1.2.3",
            SeriesUid = "1.2.3.1",
            Modality = "CT",
            FilePath = $"spool/objects/{objectId:N}.dcm",
            Size = 1024,
            Checksum = "ABCDEF",
            SourceAeTitle = "SCU",
            ReceivedAt = now,
        });
        context.TransferJobs.Add(new TransferJob
        {
            Id = jobId,
            ObjectId = objectId,
            DestinationId = nodeId,
            Status = status,
            Attempts = attempts,
            LeaseOwner = leaseOwner,
            LeaseExpiresAt = leaseExpiresAt,
            LastErrorCode = lastErrorCode,
            LastErrorMessage = lastErrorMessage,
            NextRetryAt = nextRetryAt,
            StatusChangedAt = now.AddMinutes(-5),
            CreatedAt = now.AddMinutes(-10),
        });
        await context.SaveChangesAsync();
        return (jobId, objectId, nodeId);
    }

    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value)
        => new(value.Ticks - (value.Ticks % TimeSpan.TicksPerMicrosecond), value.Offset);

    private sealed class TestContextFactory(Func<GatewayDbContext> createContext) : IDbContextFactory<GatewayDbContext>
    {
        public GatewayDbContext CreateDbContext() => createContext();
    }
}
