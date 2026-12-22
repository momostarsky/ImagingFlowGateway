using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Jobs;

namespace ImagingFlow.Gateway.UnitTests.Jobs;

public sealed class TransferJobTransitionServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 8, 30, 0, TimeSpan.Zero);

    private static readonly (TransferJobStatus From, TransferJobStatus To)[] AllowedTransitions =
    [
        (TransferJobStatus.Pending, TransferJobStatus.InProgress),
        (TransferJobStatus.Pending, TransferJobStatus.Cancelled),
        (TransferJobStatus.InProgress, TransferJobStatus.Delivered),
        (TransferJobStatus.InProgress, TransferJobStatus.RetryWait),
        (TransferJobStatus.InProgress, TransferJobStatus.Failed),
        (TransferJobStatus.InProgress, TransferJobStatus.Unknown),
        (TransferJobStatus.InProgress, TransferJobStatus.DeadLetter),
        (TransferJobStatus.InProgress, TransferJobStatus.Pending),
        (TransferJobStatus.RetryWait, TransferJobStatus.InProgress),
        (TransferJobStatus.RetryWait, TransferJobStatus.Cancelled),
        (TransferJobStatus.RetryWait, TransferJobStatus.DeadLetter),
        (TransferJobStatus.Unknown, TransferJobStatus.RetryWait),
        (TransferJobStatus.Unknown, TransferJobStatus.Delivered),
        (TransferJobStatus.Unknown, TransferJobStatus.Failed),
        (TransferJobStatus.Failed, TransferJobStatus.Pending),
        (TransferJobStatus.DeadLetter, TransferJobStatus.Pending),
    ];

    [Fact]
    public void Constructor_Throws_ForNullStore()
    {
        Assert.Throws<ArgumentNullException>(() => new TransferJobTransitionService(null!));
    }

    [Fact]
    public async Task TransitionAsync_Throws_ForNullRequest()
    {
        var service = CreateService(new FakeTransitionStore());

        await Assert.ThrowsAsync<ArgumentNullException>(() => service.TransitionAsync(null!, CancellationToken.None));
    }

    [Fact]
    public async Task TransitionAsync_Throws_ForBlankReasonOrActor()
    {
        var store = new FakeTransitionStore { Snapshot = Snapshot(TransferJobStatus.Pending) };
        var service = CreateService(store);

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.TransitionAsync(
                new TransferJobTransitionRequest(store.Snapshot.JobId, TransferJobStatus.InProgress, " ", "WORKER"),
                CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(
            () => service.TransitionAsync(
                new TransferJobTransitionRequest(store.Snapshot.JobId, TransferJobStatus.InProgress, "CLAIMED", " "),
                CancellationToken.None));
    }

    [Fact]
    public async Task TransitionAsync_ReturnsNotFound_WhenJobMissing()
    {
        var store = new FakeTransitionStore();
        var service = CreateService(store);

        var result = await service.TransitionAsync(
            new TransferJobTransitionRequest(Guid.NewGuid(), TransferJobStatus.InProgress, TransferJobTransitionReasons.Claimed, "WORKER"),
            CancellationToken.None);

        Assert.Equal(TransferJobTransitionOutcome.NotFound, result.Outcome);
        Assert.Equal(TransferJobTransitionErrors.JobNotFound, result.ErrorCode);
        Assert.Null(result.FromStatus);
        Assert.Null(result.ToStatus);
        Assert.Empty(store.Updates);
    }

    [Fact]
    public async Task TransitionAsync_AppliesEveryAllowedTransition()
    {
        foreach (var (fromStatus, toStatus) in AllowedTransitions)
        {
            var store = new FakeTransitionStore { Snapshot = Snapshot(fromStatus) };
            var service = CreateService(store);

            var result = await service.TransitionAsync(
                new TransferJobTransitionRequest(
                    store.Snapshot.JobId,
                    toStatus,
                    TransferJobTransitionReasons.DeliveryPermanent,
                    "WORKER"),
                CancellationToken.None);

            Assert.Equal(TransferJobTransitionOutcome.Success, result.Outcome);
            Assert.True(result.Succeeded);
            Assert.Equal(fromStatus, result.FromStatus);
            Assert.Equal(toStatus, result.ToStatus);
            Assert.Null(result.ErrorCode);
            var update = Assert.Single(store.Updates);
            Assert.Equal(fromStatus, update.ExpectedStatus);
            Assert.Equal(toStatus, update.TargetStatus);
            Assert.Equal(Now, update.OccurredAt);
        }
    }

    [Fact]
    public async Task TransitionAsync_RejectsEveryDisallowedTransition()
    {
        var statuses = Enum.GetValues<TransferJobStatus>();
        foreach (var fromStatus in statuses)
        {
            foreach (var toStatus in statuses)
            {
                if (fromStatus == toStatus || AllowedTransitions.Contains((fromStatus, toStatus)))
                {
                    continue;
                }

                var store = new FakeTransitionStore { Snapshot = Snapshot(fromStatus) };
                var service = CreateService(store);

                var result = await service.TransitionAsync(
                    new TransferJobTransitionRequest(
                        store.Snapshot.JobId,
                        toStatus,
                        TransferJobTransitionReasons.DeliveryPermanent,
                        "WORKER"),
                    CancellationToken.None);

                Assert.Equal(TransferJobTransitionOutcome.InvalidState, result.Outcome);
                Assert.False(result.Succeeded);
                Assert.Equal(TransferJobTransitionErrors.InvalidStateTransition, result.ErrorCode);
                Assert.Equal(fromStatus, result.FromStatus);
                Assert.Equal(toStatus, result.ToStatus);
                Assert.Empty(store.Updates);
            }
        }
    }

    [Theory]
    [InlineData(TransferJobStatus.Pending)]
    [InlineData(TransferJobStatus.InProgress)]
    [InlineData(TransferJobStatus.Delivered)]
    [InlineData(TransferJobStatus.RetryWait)]
    [InlineData(TransferJobStatus.Failed)]
    [InlineData(TransferJobStatus.Unknown)]
    [InlineData(TransferJobStatus.Cancelled)]
    [InlineData(TransferJobStatus.DeadLetter)]
    public async Task TransitionAsync_IsIdempotent_WhenAlreadyInTargetStatus(TransferJobStatus status)
    {
        var store = new FakeTransitionStore { Snapshot = Snapshot(status) };
        var service = CreateService(store);

        var result = await service.TransitionAsync(
            new TransferJobTransitionRequest(store.Snapshot.JobId, status, TransferJobTransitionReasons.ManualRetry, "WORKER"),
            CancellationToken.None);

        Assert.Equal(TransferJobTransitionOutcome.Idempotent, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.Equal(status, result.FromStatus);
        Assert.Equal(status, result.ToStatus);
        Assert.Null(result.ErrorCode);
        Assert.Empty(store.Updates);
    }

    [Fact]
    public async Task TransitionAsync_ReturnsConflict_WhenConditionalUpdateFails()
    {
        var store = new FakeTransitionStore
        {
            Snapshot = Snapshot(TransferJobStatus.InProgress),
            ApplyResult = false,
        };
        var service = CreateService(store);

        var result = await service.TransitionAsync(
            new TransferJobTransitionRequest(
                store.Snapshot.JobId,
                TransferJobStatus.Delivered,
                TransferJobTransitionReasons.DeliverySucceeded,
                "WORKER",
                Attempt: new TransferJobTransitionAttempt(TransferAttemptResult.Success)),
            CancellationToken.None);

        Assert.Equal(TransferJobTransitionOutcome.Conflict, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.Equal(TransferJobTransitionErrors.ConcurrencyConflict, result.ErrorCode);
        Assert.Equal(TransferJobStatus.InProgress, result.FromStatus);
        Assert.Equal(TransferJobStatus.Delivered, result.ToStatus);
        var update = Assert.Single(store.Updates);
        Assert.Equal(TransferJobStatus.InProgress, update.ExpectedStatus);
        Assert.Equal(TransferJobStatus.Delivered, update.TargetStatus);
    }

    [Fact]
    public async Task TransitionAsync_RecordsAttemptAndTruncatesErrorCode()
    {
        var store = new FakeTransitionStore { Snapshot = Snapshot(TransferJobStatus.InProgress) };
        var service = CreateService(store);
        var nextRetryAt = Now.AddMinutes(5);
        var longErrorCode = new string('E', 100);

        var result = await service.TransitionAsync(
            new TransferJobTransitionRequest(
                store.Snapshot.JobId,
                TransferJobStatus.RetryWait,
                TransferJobTransitionReasons.DeliveryRetryable,
                "WORKER",
                ErrorCode: longErrorCode,
                ErrorMessage: "timed out",
                NextRetryAt: nextRetryAt,
                Attempt: new TransferJobTransitionAttempt(TransferAttemptResult.Failure)),
            CancellationToken.None);

        Assert.Equal(TransferJobTransitionOutcome.Success, result.Outcome);
        Assert.Equal(TransferJobTransitionReasons.DeliveryRetryable, result.ReasonCode);
        var update = Assert.Single(store.Updates);
        Assert.True(update.IncrementAttempts);
        Assert.Equal(longErrorCode[..TransferJobTransitionLimits.MaxErrorCodeLength], update.ErrorCode);
        Assert.Equal("timed out", update.ErrorMessage);
        Assert.Equal(nextRetryAt, update.NextRetryAt);
        Assert.Equal(Now, update.OccurredAt);
        Assert.NotNull(update.Attempt);
        Assert.Equal(TransferAttemptResult.Failure, update.Attempt!.Result);
        Assert.Equal(update.ErrorCode, update.Attempt.ErrorCode);
        Assert.Equal("timed out", update.Attempt.ErrorMessage);
        Assert.Equal(Now, update.Attempt.StartedAt);
        Assert.Equal(Now, update.Attempt.EndedAt);
        Assert.Equal(TransferJobAuditActions.DeliveryFailed, update.AuditAction);
        Assert.Equal(AuditOutcome.Failure, update.AuditOutcome);
    }

    [Fact]
    public async Task TransitionAsync_UsesAttemptErrorDetails_WhenProvided()
    {
        var store = new FakeTransitionStore { Snapshot = Snapshot(TransferJobStatus.InProgress) };
        var service = CreateService(store);
        var startedAt = Now.AddSeconds(-5);

        await service.TransitionAsync(
            new TransferJobTransitionRequest(
                store.Snapshot.JobId,
                TransferJobStatus.Failed,
                TransferJobTransitionReasons.DeliveryPermanent,
                "WORKER",
                ErrorCode: "REQUEST_ERROR",
                ErrorMessage: "request message",
                Attempt: new TransferJobTransitionAttempt(
                    TransferAttemptResult.Failure,
                    ErrorCode: "ATTEMPT_ERROR",
                    ErrorMessage: "attempt message",
                    StartedAt: startedAt,
                    EndedAt: Now)),
            CancellationToken.None);

        var update = Assert.Single(store.Updates);
        Assert.NotNull(update.Attempt);
        Assert.Equal("ATTEMPT_ERROR", update.Attempt!.ErrorCode);
        Assert.Equal("attempt message", update.Attempt.ErrorMessage);
        Assert.Equal(startedAt, update.Attempt.StartedAt);
        Assert.Equal(Now, update.Attempt.EndedAt);
    }

    [Fact]
    public async Task TransitionAsync_NonAttemptTransition_DoesNotIncrementAttempts()
    {
        var store = new FakeTransitionStore { Snapshot = Snapshot(TransferJobStatus.Pending) };
        var service = CreateService(store);

        await service.TransitionAsync(
            new TransferJobTransitionRequest(
                store.Snapshot.JobId,
                TransferJobStatus.Cancelled,
                TransferJobTransitionReasons.ManualCancel,
                "API"),
            CancellationToken.None);

        var update = Assert.Single(store.Updates);
        Assert.False(update.IncrementAttempts);
        Assert.Null(update.Attempt);
        Assert.Equal("API", update.Actor);
        Assert.Equal(TransferJobAuditActions.Cancelled, update.AuditAction);
        Assert.Equal(AuditOutcome.Success, update.AuditOutcome);
    }

    [Theory]
    [InlineData(TransferJobStatus.Pending, TransferJobStatus.InProgress, TransferJobTransitionReasons.Claimed, false, TransferJobAuditActions.Claimed, AuditOutcome.Success)]
    [InlineData(TransferJobStatus.InProgress, TransferJobStatus.Delivered, TransferJobTransitionReasons.DeliverySucceeded, true, TransferJobAuditActions.Delivered, AuditOutcome.Success)]
    [InlineData(TransferJobStatus.InProgress, TransferJobStatus.RetryWait, TransferJobTransitionReasons.DeliveryRetryable, true, TransferJobAuditActions.DeliveryFailed, AuditOutcome.Failure)]
    [InlineData(TransferJobStatus.InProgress, TransferJobStatus.Failed, TransferJobTransitionReasons.DeliveryPermanent, true, TransferJobAuditActions.DeliveryFailed, AuditOutcome.Failure)]
    [InlineData(TransferJobStatus.InProgress, TransferJobStatus.Unknown, TransferJobTransitionReasons.DeliveryUnknown, true, TransferJobAuditActions.DeliveryFailed, AuditOutcome.Failure)]
    [InlineData(TransferJobStatus.InProgress, TransferJobStatus.DeadLetter, TransferJobTransitionReasons.MaxAttemptsExceeded, true, TransferJobAuditActions.DeliveryFailed, AuditOutcome.Failure)]
    [InlineData(TransferJobStatus.InProgress, TransferJobStatus.Pending, TransferJobTransitionReasons.LeaseExpired, false, TransferJobAuditActions.LeaseExpired, AuditOutcome.Success)]
    [InlineData(TransferJobStatus.RetryWait, TransferJobStatus.DeadLetter, TransferJobTransitionReasons.MaxAttemptsExceeded, true, TransferJobAuditActions.DeliveryFailed, AuditOutcome.Failure)]
    [InlineData(TransferJobStatus.Unknown, TransferJobStatus.RetryWait, TransferJobTransitionReasons.UnknownRetry, false, TransferJobAuditActions.DeliveryFailed, AuditOutcome.Failure)]
    [InlineData(TransferJobStatus.Failed, TransferJobStatus.Pending, TransferJobTransitionReasons.ManualRetry, false, TransferJobAuditActions.Retried, AuditOutcome.Success)]
    [InlineData(TransferJobStatus.DeadLetter, TransferJobStatus.Pending, TransferJobTransitionReasons.ManualReplay, false, TransferJobAuditActions.Replayed, AuditOutcome.Success)]
    [InlineData(TransferJobStatus.Pending, TransferJobStatus.Cancelled, TransferJobTransitionReasons.ManualCancel, false, TransferJobAuditActions.Cancelled, AuditOutcome.Success)]
    [InlineData(TransferJobStatus.InProgress, TransferJobStatus.Failed, "CUSTOM_REASON", false, TransferJobAuditActions.Transitioned, AuditOutcome.Success)]
    public async Task TransitionAsync_ResolvesAuditActionAndOutcome(
        TransferJobStatus fromStatus,
        TransferJobStatus toStatus,
        string reasonCode,
        bool includeAttempt,
        string expectedAuditAction,
        AuditOutcome expectedAuditOutcome)
    {
        var store = new FakeTransitionStore { Snapshot = Snapshot(fromStatus) };
        var service = CreateService(store);
        var attempt = includeAttempt
            ? new TransferJobTransitionAttempt(toStatus switch
            {
                TransferJobStatus.Delivered => TransferAttemptResult.Success,
                TransferJobStatus.Unknown => TransferAttemptResult.Unknown,
                _ => TransferAttemptResult.Failure,
            })
            : null;

        var result = await service.TransitionAsync(
            new TransferJobTransitionRequest(store.Snapshot.JobId, toStatus, reasonCode, "WORKER", Attempt: attempt),
            CancellationToken.None);

        Assert.Equal(TransferJobTransitionOutcome.Success, result.Outcome);
        var update = Assert.Single(store.Updates);
        Assert.Equal(expectedAuditAction, update.AuditAction);
        Assert.Equal(expectedAuditOutcome, update.AuditOutcome);
    }

    private static TransferJobTransitionService CreateService(FakeTransitionStore store)
        => new(store, new FakeTimeProvider(Now));

    private static TransferJobTransitionSnapshot Snapshot(TransferJobStatus status)
        => new(Guid.NewGuid(), status, 0, null);

    private sealed class FakeTransitionStore : ITransferJobTransitionStore
    {
        public TransferJobTransitionSnapshot? Snapshot { get; init; }

        public bool ApplyResult { get; init; } = true;

        public List<TransferJobTransitionUpdate> Updates { get; } = [];

        public Task<TransferJobTransitionSnapshot?> GetAsync(Guid jobId, CancellationToken cancellationToken)
            => Task.FromResult(Snapshot is not null && Snapshot.JobId == jobId ? Snapshot : null);

        public Task<bool> TryApplyAsync(TransferJobTransitionUpdate update, CancellationToken cancellationToken)
        {
            Updates.Add(update);
            return Task.FromResult(ApplyResult);
        }
    }

    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
