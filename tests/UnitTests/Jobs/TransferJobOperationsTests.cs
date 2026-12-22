using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Jobs;

namespace ImagingFlow.Gateway.UnitTests.Jobs;

public sealed class TransferJobOperationsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid JobId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public void Constructor_Throws_ForNullDependencies()
    {
        var query = new FakeQueryService();
        var transition = new FakeTransitionService(query);
        var pause = new FakePauseStore();

        Assert.Throws<ArgumentNullException>(() => new TransferJobOperations(null!, pause, query));
        Assert.Throws<ArgumentNullException>(() => new TransferJobOperations(transition, null!, query));
        Assert.Throws<ArgumentNullException>(() => new TransferJobOperations(transition, pause, null!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RetryAsync_Throws_ForBlankActor(string? actor)
    {
        var (operations, _, _, _) = Create(TransferJobStatus.Failed);

        await Assert.ThrowsAsync<ArgumentException>(() => operations.RetryAsync(JobId, actor!, CancellationToken.None));
    }

    [Theory]
    [InlineData(TransferJobStatus.Failed, TransferJobStatus.Pending)]
    [InlineData(TransferJobStatus.DeadLetter, TransferJobStatus.Pending)]
    [InlineData(TransferJobStatus.Unknown, TransferJobStatus.RetryWait)]
    public async Task RetryAsync_TransitionsByCurrentStatus_WithNormalizedActorAndManualReason(
        TransferJobStatus initialStatus,
        TransferJobStatus expectedTarget)
    {
        var (operations, query, transition, _) = Create(initialStatus);

        var result = await operations.RetryAsync(JobId, "  alice  ", CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.Success, result.Outcome);
        Assert.Null(result.ErrorCode);
        var request = Assert.Single(transition.Requests);
        Assert.Equal(JobId, request.JobId);
        Assert.Equal(expectedTarget, request.TargetStatus);
        Assert.Equal(TransferJobTransitionReasons.ManualRetry, request.ReasonCode);
        Assert.Equal("alice", request.Actor);
        Assert.Null(request.NextRetryAt);
        Assert.Null(request.Attempt);
        Assert.Equal(expectedTarget, result.Job!.Status);
        Assert.Equal(expectedTarget, query.Details.Status);
    }

    [Theory]
    [InlineData(TransferJobStatus.Pending)]
    [InlineData(TransferJobStatus.InProgress)]
    [InlineData(TransferJobStatus.RetryWait)]
    [InlineData(TransferJobStatus.Delivered)]
    [InlineData(TransferJobStatus.Cancelled)]
    public async Task RetryAsync_ReturnsInvalidState_ForUnsupportedStatus(TransferJobStatus status)
    {
        var (operations, _, transition, _) = Create(status);

        var result = await operations.RetryAsync(JobId, "alice", CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.InvalidState, result.Outcome);
        Assert.Equal(TransferJobOperationErrorCodes.InvalidState, result.ErrorCode);
        Assert.Contains(status.ToString(), result.Message!, StringComparison.Ordinal);
        Assert.Empty(transition.Requests);
    }

    [Fact]
    public async Task RetryAsync_ReturnsNotFound_WhenJobMissing()
    {
        var (operations, query, transition, _) = Create(TransferJobStatus.Failed);
        query.Remove(JobId);

        var result = await operations.RetryAsync(JobId, "alice", CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.NotFound, result.Outcome);
        Assert.Equal(TransferJobOperationErrorCodes.NotFound, result.ErrorCode);
        Assert.Null(result.Job);
        Assert.Empty(transition.Requests);
    }

    [Fact]
    public async Task RetryAsync_MapsConflictAndInvalidStateAndIdempotentFromTransition()
    {
        var (operations, query, transition, _) = Create(TransferJobStatus.Failed);
        transition.ConfiguredOutcome = TransferJobTransitionOutcome.Conflict;
        var conflict = await operations.RetryAsync(JobId, "alice", CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.Conflict, conflict.Outcome);
        Assert.Equal(TransferJobOperationErrorCodes.Conflict, conflict.ErrorCode);
        Assert.Null(conflict.Job);

        transition.ConfiguredOutcome = TransferJobTransitionOutcome.InvalidState;
        var invalid = await operations.RetryAsync(JobId, "alice", CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.InvalidState, invalid.Outcome);
        Assert.Equal(TransferJobOperationErrorCodes.InvalidState, invalid.ErrorCode);

        transition.ConfiguredOutcome = TransferJobTransitionOutcome.Idempotent;
        var idempotent = await operations.RetryAsync(JobId, "alice", CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.Idempotent, idempotent.Outcome);
        Assert.Null(idempotent.ErrorCode);
        Assert.NotNull(idempotent.Job);
    }

    [Fact]
    public async Task RetryAsync_ReturnsNotFound_WhenTransitionReportsNotFound()
    {
        var (operations, _, transition, _) = Create(TransferJobStatus.Failed);
        transition.ConfiguredOutcome = TransferJobTransitionOutcome.NotFound;

        var result = await operations.RetryAsync(JobId, "alice", CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.NotFound, result.Outcome);
        Assert.Equal(TransferJobOperationErrorCodes.NotFound, result.ErrorCode);
        Assert.Null(result.Job);
    }

    [Theory]
    [InlineData(TransferJobStatus.Pending)]
    [InlineData(TransferJobStatus.RetryWait)]
    public async Task CancelAsync_TransitionsToCancelled_ClearsPauseAndReturnsDetails(TransferJobStatus status)
    {
        var (operations, _, transition, pause) = Create(status);

        var result = await operations.CancelAsync(JobId, "  bob ", CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.Success, result.Outcome);
        Assert.Equal(TransferJobStatus.Cancelled, result.Job!.Status);
        Assert.Equal([JobId], pause.ClearedJobIds);
        var request = Assert.Single(transition.Requests);
        Assert.Equal(TransferJobStatus.Cancelled, request.TargetStatus);
        Assert.Equal(TransferJobTransitionReasons.ManualCancel, request.ReasonCode);
        Assert.Equal("bob", request.Actor);
        Assert.Null(request.NextRetryAt);
    }

    [Theory]
    [InlineData(TransferJobStatus.InProgress)]
    [InlineData(TransferJobStatus.Delivered)]
    [InlineData(TransferJobStatus.Failed)]
    [InlineData(TransferJobStatus.DeadLetter)]
    [InlineData(TransferJobStatus.Unknown)]
    [InlineData(TransferJobStatus.Cancelled)]
    public async Task CancelAsync_ReturnsInvalidState_ForUnsupportedStatus(TransferJobStatus status)
    {
        var (operations, _, transition, pause) = Create(status);

        var result = await operations.CancelAsync(JobId, "bob", CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.InvalidState, result.Outcome);
        Assert.Equal(TransferJobOperationErrorCodes.InvalidState, result.ErrorCode);
        Assert.Empty(transition.Requests);
        Assert.Empty(pause.ClearedJobIds);
    }

    [Fact]
    public async Task CancelAsync_DoesNotClearPause_WhenTransitionConflicts()
    {
        var (operations, _, transition, pause) = Create(TransferJobStatus.Pending);
        transition.ConfiguredOutcome = TransferJobTransitionOutcome.Conflict;

        var result = await operations.CancelAsync(JobId, "bob", CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.Conflict, result.Outcome);
        Assert.Equal(TransferJobOperationErrorCodes.Conflict, result.ErrorCode);
        Assert.Empty(pause.ClearedJobIds);
    }

    [Fact]
    public async Task CancelAsync_ReturnsNotFound_WhenJobMissing()
    {
        var (operations, query, _, pause) = Create(TransferJobStatus.Pending);
        query.Remove(JobId);

        var result = await operations.CancelAsync(JobId, "bob", CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.NotFound, result.Outcome);
        Assert.Empty(pause.ClearedJobIds);
    }

    [Theory]
    [InlineData(TransferJobOperationOutcome.Success)]
    [InlineData(TransferJobOperationOutcome.Idempotent)]
    public async Task PauseAsync_DelegatesToPauseStore_WithNormalizedActorAndClock(
        TransferJobOperationOutcome outcome)
    {
        var (operations, _, _, pause) = Create(TransferJobStatus.Pending);
        pause.ConfiguredPauseOutcome = outcome;

        var result = await operations.PauseAsync(JobId, "  carol  ", CancellationToken.None);

        Assert.Equal(outcome, result.Outcome);
        Assert.Null(result.ErrorCode);
        Assert.NotNull(result.Job);
        var call = Assert.Single(pause.PauseCalls);
        Assert.Equal((JobId, "carol", Now), call);
    }

    [Theory]
    [InlineData(TransferJobOperationOutcome.NotFound, TransferJobOperationErrorCodes.NotFound)]
    [InlineData(TransferJobOperationOutcome.InvalidState, TransferJobOperationErrorCodes.InvalidState)]
    [InlineData(TransferJobOperationOutcome.Conflict, TransferJobOperationErrorCodes.Conflict)]
    public async Task PauseAsync_MapsFailureOutcomes(
        TransferJobOperationOutcome outcome,
        string expectedErrorCode)
    {
        var (operations, _, _, pause) = Create(TransferJobStatus.Pending);
        pause.ConfiguredPauseOutcome = outcome;

        var result = await operations.PauseAsync(JobId, "carol", CancellationToken.None);

        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(expectedErrorCode, result.ErrorCode);
        Assert.Null(result.Job);
    }

    [Theory]
    [InlineData(TransferJobOperationOutcome.Success, "dave")]
    [InlineData(TransferJobOperationOutcome.Idempotent, "dave")]
    public async Task ResumeAsync_DelegatesToPauseStore_WithNormalizedActorAndClock(
        TransferJobOperationOutcome outcome,
        string actor)
    {
        var (operations, _, _, pause) = Create(TransferJobStatus.Pending);
        pause.ConfiguredResumeOutcome = outcome;

        var result = await operations.ResumeAsync(JobId, $" {actor} ", CancellationToken.None);

        Assert.Equal(outcome, result.Outcome);
        Assert.NotNull(result.Job);
        var call = Assert.Single(pause.ResumeCalls);
        Assert.Equal((JobId, actor, Now), call);
    }

    [Theory]
    [InlineData(TransferJobOperationOutcome.NotFound, TransferJobOperationErrorCodes.NotFound)]
    [InlineData(TransferJobOperationOutcome.InvalidState, TransferJobOperationErrorCodes.InvalidState)]
    [InlineData(TransferJobOperationOutcome.Conflict, TransferJobOperationErrorCodes.Conflict)]
    public async Task ResumeAsync_MapsFailureOutcomes(
        TransferJobOperationOutcome outcome,
        string expectedErrorCode)
    {
        var (operations, _, _, pause) = Create(TransferJobStatus.Pending);
        pause.ConfiguredResumeOutcome = outcome;

        var result = await operations.ResumeAsync(JobId, "dave", CancellationToken.None);

        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(expectedErrorCode, result.ErrorCode);
        Assert.Null(result.Job);
    }

    [Fact]
    public async Task PauseAsync_ReturnsNotFound_WhenPauseStoreSucceedsButJobMissing()
    {
        var (operations, query, _, _) = Create(TransferJobStatus.Pending);
        var delay = new RemovingPauseStore(query, JobId);
        var operationsWithRemovingPause = new TransferJobOperations(
            new FakeTransitionService(query),
            delay,
            query,
            new FixedTimeProvider(Now));

        var result = await operationsWithRemovingPause.PauseAsync(JobId, "carol", CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.NotFound, result.Outcome);
        Assert.Equal(TransferJobOperationErrorCodes.NotFound, result.ErrorCode);
    }

    [Fact]
    public void ActorNormalizer_TrimsAndTruncatesAndRejectsBlank()
    {
        Assert.Equal("alice", TransferJobActorNormalizer.Normalize("  alice  "));
        Assert.Equal(
            TransferJobOperationLimits.MaxActorLength,
            TransferJobActorNormalizer.Normalize(new string('x', 300)).Length);
        Assert.Throws<ArgumentException>(() => TransferJobActorNormalizer.Normalize("  "));
    }

    private static (TransferJobOperations Operations, FakeQueryService Query, FakeTransitionService Transition, FakePauseStore Pause)
        Create(TransferJobStatus status)
    {
        var query = new FakeQueryService();
        var details = new TransferJobDetails(
            JobId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            status,
            1,
            status == TransferJobStatus.RetryWait ? Now.AddMinutes(1) : null,
            "E",
            "error",
            Now.AddMinutes(-10),
            Now.AddHours(-1),
            false,
            null,
            null,
            new TransferJobRoutingSummary(null, null),
            []);
        query.Add(details);
        var transition = new FakeTransitionService(query);
        var pause = new FakePauseStore();
        var operations = new TransferJobOperations(transition, pause, query, new FixedTimeProvider(Now));
        return (operations, query, transition, pause);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeQueryService : ITransferJobQueryService
    {
        private readonly Dictionary<Guid, TransferJobDetails> _details = new();

        public TransferJobDetails Details
        {
            get => _details[JobId];
            set => _details[JobId] = value;
        }

        public void Add(TransferJobDetails details) => _details[details.Id] = details;

        public void Remove(Guid jobId) => _details.Remove(jobId);

        public Task<TransferJobQueryResult> ListAsync(TransferJobQuery query, CancellationToken cancellationToken)
            => Task.FromResult(new TransferJobQueryResult([], 0));

        public Task<TransferJobDetails?> GetAsync(Guid jobId, CancellationToken cancellationToken)
            => Task.FromResult(_details.GetValueOrDefault(jobId));
    }

    private sealed class FakeTransitionService(FakeQueryService query) : ITransferJobTransitionService
    {
        public List<TransferJobTransitionRequest> Requests { get; } = [];

        public TransferJobTransitionOutcome? ConfiguredOutcome { get; set; }

        public Task<TransferJobTransitionResult> TransitionAsync(
            TransferJobTransitionRequest request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (ConfiguredOutcome is not null)
            {
                return Task.FromResult(new TransferJobTransitionResult(
                    ConfiguredOutcome.Value,
                    request.JobId,
                    null,
                    request.TargetStatus,
                    request.ReasonCode,
                    "ERR",
                    "configured"));
            }

            if (query.GetAsync(request.JobId, cancellationToken).Result is null)
            {
                return Task.FromResult(new TransferJobTransitionResult(
                    TransferJobTransitionOutcome.NotFound,
                    request.JobId,
                    null,
                    null,
                    request.ReasonCode,
                    "NOT_FOUND",
                    null));
            }

            query.Details = query.Details with
            {
                Status = request.TargetStatus,
                NextRetryAt = request.NextRetryAt,
            };
            return Task.FromResult(new TransferJobTransitionResult(
                TransferJobTransitionOutcome.Success,
                request.JobId,
                null,
                request.TargetStatus,
                request.ReasonCode,
                null,
                null));
        }
    }

    private sealed class FakePauseStore : ITransferJobPauseStore
    {
        public List<(Guid JobId, string Actor, DateTimeOffset At)> PauseCalls { get; } = [];

        public List<(Guid JobId, string Actor, DateTimeOffset At)> ResumeCalls { get; } = [];

        public List<Guid> ClearedJobIds { get; } = [];

        public TransferJobOperationOutcome ConfiguredPauseOutcome { get; set; } = TransferJobOperationOutcome.Success;

        public TransferJobOperationOutcome ConfiguredResumeOutcome { get; set; } = TransferJobOperationOutcome.Success;

        public Task<TransferJobOperationOutcome> PauseAsync(
            Guid jobId,
            string actor,
            DateTimeOffset occurredAt,
            CancellationToken cancellationToken)
        {
            PauseCalls.Add((jobId, actor, occurredAt));
            return Task.FromResult(ConfiguredPauseOutcome);
        }

        public Task<TransferJobOperationOutcome> ResumeAsync(
            Guid jobId,
            string actor,
            DateTimeOffset occurredAt,
            CancellationToken cancellationToken)
        {
            ResumeCalls.Add((jobId, actor, occurredAt));
            return Task.FromResult(ConfiguredResumeOutcome);
        }

        public Task ClearAsync(Guid jobId, CancellationToken cancellationToken)
        {
            ClearedJobIds.Add(jobId);
            return Task.CompletedTask;
        }
    }

    private sealed class RemovingPauseStore(FakeQueryService query, Guid jobId) : ITransferJobPauseStore
    {
        public Task<TransferJobOperationOutcome> PauseAsync(
            Guid jobIdToPause,
            string actor,
            DateTimeOffset occurredAt,
            CancellationToken cancellationToken)
        {
            query.Remove(jobId);
            return Task.FromResult(TransferJobOperationOutcome.Success);
        }

        public Task<TransferJobOperationOutcome> ResumeAsync(
            Guid jobIdToResume,
            string actor,
            DateTimeOffset occurredAt,
            CancellationToken cancellationToken)
            => Task.FromResult(TransferJobOperationOutcome.Success);

        public Task ClearAsync(Guid jobIdToClear, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
