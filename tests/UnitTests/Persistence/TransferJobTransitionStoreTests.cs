using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class TransferJobTransitionStoreTests
{
    private static readonly DateTimeOffset OccurredAt = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new TransferJobTransitionStore(null!));
    }

    [Fact]
    public async Task GetAsync_ReturnsSnapshot_OrNullWhenMissing()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, TransferJobStatus.RetryWait, attempts: 2);
        var store = new TransferJobTransitionStore(database);

        var snapshot = await store.GetAsync(jobId, CancellationToken.None);
        var missing = await store.GetAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.NotNull(snapshot);
        Assert.Equal(jobId, snapshot!.JobId);
        Assert.Equal(TransferJobStatus.RetryWait, snapshot.Status);
        Assert.Equal(2, snapshot.Attempts);
        Assert.Null(missing);
    }

    [Fact]
    public async Task TryApplyAsync_UpdatesJobAndWritesAttemptAndAudit()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, TransferJobStatus.InProgress, attempts: 2);
        var store = new TransferJobTransitionStore(database);
        var nextRetryAt = OccurredAt.AddMinutes(5);

        var applied = await store.TryApplyAsync(
            new TransferJobTransitionUpdate(
                jobId,
                TransferJobStatus.InProgress,
                TransferJobStatus.RetryWait,
                TransferJobTransitionReasons.DeliveryRetryable,
                "WORKER",
                OccurredAt,
                nextRetryAt,
                "DELIVERY_TIMEOUT",
                "timed out",
                IncrementAttempts: true,
                new TransferJobTransitionAttempt(
                    TransferAttemptResult.Failure,
                    "DELIVERY_TIMEOUT",
                    "timed out",
                    OccurredAt.AddSeconds(-2),
                    OccurredAt),
                TransferJobAuditActions.DeliveryFailed,
                AuditOutcome.Failure),
            CancellationToken.None);

        Assert.True(applied);
        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync();
        Assert.Equal(TransferJobStatus.RetryWait, job.Status);
        Assert.Equal(3, job.Attempts);
        Assert.Equal(nextRetryAt, job.NextRetryAt);
        Assert.Equal("DELIVERY_TIMEOUT", job.LastErrorCode);
        Assert.Equal("timed out", job.LastErrorMessage);
        Assert.Equal(OccurredAt, job.StatusChangedAt);
        Assert.Null(job.LeaseOwner);
        Assert.Null(job.LeaseExpiresAt);

        var attempt = await context.TransferAttempts.SingleAsync();
        Assert.Equal(jobId, attempt.JobId);
        Assert.Equal(TransferAttemptResult.Failure, attempt.Result);
        Assert.Equal("DELIVERY_TIMEOUT", attempt.ErrorCode);
        Assert.Equal("timed out", attempt.ErrorMessage);
        Assert.Equal(OccurredAt.AddSeconds(-2), attempt.StartedAt);
        Assert.Equal(OccurredAt, attempt.EndedAt);

        var audit = await context.AuditEvents.SingleAsync();
        Assert.Equal("WORKER", audit.Actor);
        Assert.Equal(TransferJobAuditActions.DeliveryFailed, audit.Action);
        Assert.Equal($"transfer_job:{jobId:D}", audit.Resource);
        Assert.Equal(OccurredAt, audit.Timestamp);
        Assert.Equal(AuditOutcome.Failure, audit.Outcome);
    }

    [Fact]
    public async Task TryApplyAsync_WithoutAttempt_DoesNotIncrementAttemptsOrWriteAttempt()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, TransferJobStatus.Pending, attempts: 1);
        var store = new TransferJobTransitionStore(database);

        var applied = await store.TryApplyAsync(
            new TransferJobTransitionUpdate(
                jobId,
                TransferJobStatus.Pending,
                TransferJobStatus.InProgress,
                TransferJobTransitionReasons.Claimed,
                "WORKER",
                OccurredAt,
                null,
                null,
                null,
                IncrementAttempts: false,
                Attempt: null,
                TransferJobAuditActions.Claimed,
                AuditOutcome.Success),
            CancellationToken.None);

        Assert.True(applied);
        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync();
        Assert.Equal(TransferJobStatus.InProgress, job.Status);
        Assert.Equal(1, job.Attempts);
        Assert.Equal(OccurredAt, job.StatusChangedAt);
        Assert.Equal(0, await context.TransferAttempts.CountAsync());
        var audit = await context.AuditEvents.SingleAsync();
        Assert.Equal(TransferJobAuditActions.Claimed, audit.Action);
        Assert.Equal(AuditOutcome.Success, audit.Outcome);
    }

    [Fact]
    public async Task TryApplyAsync_ReturnsFalse_WhenStatusDoesNotMatchExpected()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, TransferJobStatus.InProgress, attempts: 1);
        var store = new TransferJobTransitionStore(database);

        var applied = await store.TryApplyAsync(
            new TransferJobTransitionUpdate(
                jobId,
                TransferJobStatus.Pending,
                TransferJobStatus.Delivered,
                TransferJobTransitionReasons.DeliverySucceeded,
                "WORKER",
                OccurredAt,
                null,
                null,
                null,
                IncrementAttempts: true,
                new TransferJobTransitionAttempt(TransferAttemptResult.Success),
                TransferJobAuditActions.Delivered,
                AuditOutcome.Success),
            CancellationToken.None);

        Assert.False(applied);
        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync();
        Assert.Equal(TransferJobStatus.InProgress, job.Status);
        Assert.Equal(1, job.Attempts);
        Assert.Equal("WORKER", job.LeaseOwner);
        Assert.NotNull(job.LeaseExpiresAt);
        Assert.Equal(0, await context.TransferAttempts.CountAsync());
        Assert.Equal(0, await context.AuditEvents.CountAsync());
    }

    [Fact]
    public async Task TryApplyAsync_ReturnsFalse_WhenJobMissing()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new TransferJobTransitionStore(database);

        var applied = await store.TryApplyAsync(
            new TransferJobTransitionUpdate(
                Guid.NewGuid(),
                TransferJobStatus.Pending,
                TransferJobStatus.InProgress,
                TransferJobTransitionReasons.Claimed,
                "WORKER",
                OccurredAt,
                null,
                null,
                null,
                IncrementAttempts: false,
                Attempt: null,
                TransferJobAuditActions.Claimed,
                AuditOutcome.Success),
            CancellationToken.None);

        Assert.False(applied);
        await using var context = database.CreateDbContext();
        Assert.Equal(0, await context.AuditEvents.CountAsync());
    }

    [Fact]
    public async Task TryApplyAsync_TruncatesActorAndErrorCodes()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, TransferJobStatus.InProgress, attempts: 0);
        var store = new TransferJobTransitionStore(database);
        var longActor = new string('A', 300);
        var longErrorCode = new string('E', 100);

        var applied = await store.TryApplyAsync(
            new TransferJobTransitionUpdate(
                jobId,
                TransferJobStatus.InProgress,
                TransferJobStatus.Failed,
                TransferJobTransitionReasons.DeliveryPermanent,
                longActor,
                OccurredAt,
                null,
                longErrorCode,
                "failed",
                IncrementAttempts: true,
                new TransferJobTransitionAttempt(TransferAttemptResult.Failure, longErrorCode, "failed"),
                TransferJobAuditActions.DeliveryFailed,
                AuditOutcome.Failure),
            CancellationToken.None);

        Assert.True(applied);
        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync();
        Assert.Equal(64, job.LastErrorCode!.Length);
        var attempt = await context.TransferAttempts.SingleAsync();
        Assert.Equal(64, attempt.ErrorCode!.Length);
        var audit = await context.AuditEvents.SingleAsync();
        Assert.Equal(200, audit.Actor.Length);
    }

    [Fact]
    public async Task TryApplyAsync_Throws_ForNullUpdate()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new TransferJobTransitionStore(database);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.TryApplyAsync(null!, CancellationToken.None));
    }

    private static async Task<Guid> SeedJobAsync(
        CStorePersistenceTests.InMemoryGatewayDatabase database,
        TransferJobStatus status,
        int attempts)
    {
        var jobId = Guid.NewGuid();
        var seededAt = DateTimeOffset.UtcNow.AddHours(-2);

        await using var context = database.CreateDbContext();
        context.TransferJobs.Add(new TransferJob
        {
            Id = jobId,
            ObjectId = Guid.NewGuid(),
            DestinationId = Guid.NewGuid(),
            Status = status,
            Attempts = attempts,
            NextRetryAt = null,
            LeaseOwner = "WORKER",
            LeaseExpiresAt = seededAt.AddMinutes(5),
            LastErrorCode = "PREVIOUS_ERROR",
            LastErrorMessage = "previous error",
            StatusChangedAt = seededAt,
            CreatedAt = seededAt,
        });
        await context.SaveChangesAsync();
        return jobId;
    }
}
