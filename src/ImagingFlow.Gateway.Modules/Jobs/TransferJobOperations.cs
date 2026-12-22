using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Jobs;

/// <summary>
/// 任务人工操作：重试、取消、暂停与恢复，统一校验状态并通过迁移服务与暂停存储落库。
/// </summary>
public sealed class TransferJobOperations : ITransferJobOperations
{
    private readonly ITransferJobTransitionService _transitionService;
    private readonly ITransferJobPauseStore _pauseStore;
    private readonly ITransferJobQueryService _queryService;
    private readonly TimeProvider _timeProvider;

    public TransferJobOperations(
        ITransferJobTransitionService transitionService,
        ITransferJobPauseStore pauseStore,
        ITransferJobQueryService queryService,
        TimeProvider? timeProvider = null)
    {
        _transitionService = transitionService ?? throw new ArgumentNullException(nameof(transitionService));
        _pauseStore = pauseStore ?? throw new ArgumentNullException(nameof(pauseStore));
        _queryService = queryService ?? throw new ArgumentNullException(nameof(queryService));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<TransferJobOperationResult> RetryAsync(
        Guid jobId,
        string actor,
        CancellationToken cancellationToken)
    {
        var normalizedActor = TransferJobActorNormalizer.Normalize(actor);
        var details = await _queryService.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (details is null)
        {
            return NotFound(jobId);
        }

        var targetStatus = details.Status switch
        {
            TransferJobStatus.Failed or TransferJobStatus.DeadLetter => TransferJobStatus.Pending,
            TransferJobStatus.Unknown => TransferJobStatus.RetryWait,
            _ => (TransferJobStatus?)null,
        };
        if (targetStatus is null)
        {
            return InvalidState(jobId, details.Status, "retry");
        }

        var transition = await _transitionService.TransitionAsync(
            new TransferJobTransitionRequest(
                jobId,
                targetStatus.Value,
                TransferJobTransitionReasons.ManualRetry,
                normalizedActor,
                NextRetryAt: null),
            cancellationToken).ConfigureAwait(false);

        return await CompleteTransitionAsync(jobId, transition, cancellationToken).ConfigureAwait(false);
    }

    public async Task<TransferJobOperationResult> CancelAsync(
        Guid jobId,
        string actor,
        CancellationToken cancellationToken)
    {
        var normalizedActor = TransferJobActorNormalizer.Normalize(actor);
        var details = await _queryService.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (details is null)
        {
            return NotFound(jobId);
        }

        if (details.Status is not (TransferJobStatus.Pending or TransferJobStatus.RetryWait))
        {
            return InvalidState(jobId, details.Status, "cancel");
        }

        var transition = await _transitionService.TransitionAsync(
            new TransferJobTransitionRequest(
                jobId,
                TransferJobStatus.Cancelled,
                TransferJobTransitionReasons.ManualCancel,
                normalizedActor,
                NextRetryAt: null),
            cancellationToken).ConfigureAwait(false);

        var result = await CompleteTransitionAsync(jobId, transition, cancellationToken).ConfigureAwait(false);
        if (result.Outcome is TransferJobOperationOutcome.Success or TransferJobOperationOutcome.Idempotent)
        {
            await _pauseStore.ClearAsync(jobId, cancellationToken).ConfigureAwait(false);
            var cancelled = await _queryService.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
            return result with { Job = cancelled };
        }

        return result;
    }

    public async Task<TransferJobOperationResult> PauseAsync(
        Guid jobId,
        string actor,
        CancellationToken cancellationToken)
    {
        var normalizedActor = TransferJobActorNormalizer.Normalize(actor);
        var outcome = await _pauseStore.PauseAsync(
            jobId,
            normalizedActor,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);

        return await CompleteControlAsync(jobId, outcome, "pause", cancellationToken).ConfigureAwait(false);
    }

    public async Task<TransferJobOperationResult> ResumeAsync(
        Guid jobId,
        string actor,
        CancellationToken cancellationToken)
    {
        var normalizedActor = TransferJobActorNormalizer.Normalize(actor);
        var outcome = await _pauseStore.ResumeAsync(
            jobId,
            normalizedActor,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);

        return await CompleteControlAsync(jobId, outcome, "resume", cancellationToken).ConfigureAwait(false);
    }

    private async Task<TransferJobOperationResult> CompleteTransitionAsync(
        Guid jobId,
        TransferJobTransitionResult transition,
        CancellationToken cancellationToken)
    {
        switch (transition.Outcome)
        {
            case TransferJobTransitionOutcome.Success:
            case TransferJobTransitionOutcome.Idempotent:
                var job = await _queryService.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
                if (job is null)
                {
                    return NotFound(jobId);
                }

                var outcome = transition.Outcome == TransferJobTransitionOutcome.Idempotent
                    ? TransferJobOperationOutcome.Idempotent
                    : TransferJobOperationOutcome.Success;
                return new TransferJobOperationResult(outcome, null, null, job);

            case TransferJobTransitionOutcome.NotFound:
                return new TransferJobOperationResult(
                    TransferJobOperationOutcome.NotFound,
                    TransferJobOperationErrorCodes.NotFound,
                    $"Transfer job '{jobId:D}' was not found.",
                    null);

            case TransferJobTransitionOutcome.Conflict:
                return new TransferJobOperationResult(
                    TransferJobOperationOutcome.Conflict,
                    TransferJobOperationErrorCodes.Conflict,
                    transition.Message ?? "Transfer job status changed concurrently; operation was not applied.",
                    null);

            default:
                return new TransferJobOperationResult(
                    TransferJobOperationOutcome.InvalidState,
                    TransferJobOperationErrorCodes.InvalidState,
                    transition.Message ?? $"Transfer job '{jobId:D}' is not in a state that allows this operation.",
                    null);
        }
    }

    private async Task<TransferJobOperationResult> CompleteControlAsync(
        Guid jobId,
        TransferJobOperationOutcome outcome,
        string operation,
        CancellationToken cancellationToken)
    {
        switch (outcome)
        {
            case TransferJobOperationOutcome.Success:
            case TransferJobOperationOutcome.Idempotent:
                var job = await _queryService.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
                if (job is null)
                {
                    return NotFound(jobId);
                }

                return new TransferJobOperationResult(outcome, null, null, job);

            case TransferJobOperationOutcome.NotFound:
                return NotFound(jobId);

            case TransferJobOperationOutcome.Conflict:
                return new TransferJobOperationResult(
                    outcome,
                    TransferJobOperationErrorCodes.Conflict,
                    $"Transfer job '{jobId:D}' changed concurrently; {operation} was not applied.",
                    null);

            default:
                return new TransferJobOperationResult(
                    TransferJobOperationOutcome.InvalidState,
                    TransferJobOperationErrorCodes.InvalidState,
                    $"Transfer job '{jobId:D}' is not in a state that allows {operation}.",
                    null);
        }
    }

    private static TransferJobOperationResult NotFound(Guid jobId)
        => new(
            TransferJobOperationOutcome.NotFound,
            TransferJobOperationErrorCodes.NotFound,
            $"Transfer job '{jobId:D}' was not found.",
            null);

    private static TransferJobOperationResult InvalidState(Guid jobId, TransferJobStatus status, string operation)
        => new(
            TransferJobOperationOutcome.InvalidState,
            TransferJobOperationErrorCodes.InvalidState,
            $"Transfer job '{jobId:D}' in status {status} does not allow {operation}.",
            null);
}
