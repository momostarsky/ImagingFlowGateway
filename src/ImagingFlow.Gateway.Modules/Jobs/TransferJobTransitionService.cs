using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Jobs;

/// <summary>
/// Validates transfer job transitions, applies them with conditional updates, and records attempts and audit events.
/// </summary>
public sealed class TransferJobTransitionService : ITransferJobTransitionService
{
    private readonly ITransferJobTransitionStore _store;
    private readonly TimeProvider _timeProvider;

    public TransferJobTransitionService(
        ITransferJobTransitionStore store,
        TimeProvider? timeProvider = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<TransferJobTransitionResult> TransitionAsync(
        TransferJobTransitionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ReasonCode))
        {
            throw new ArgumentException("Transfer transition reason code is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.Actor))
        {
            throw new ArgumentException("Transfer transition actor is required.", nameof(request));
        }

        var snapshot = await _store.GetAsync(request.JobId, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            return TransferJobTransitionResult.NotFound(request.JobId, request.ReasonCode);
        }

        if (snapshot.Status == request.TargetStatus)
        {
            return TransferJobTransitionResult.Idempotent(snapshot.JobId, snapshot.Status, request.ReasonCode);
        }

        if (!TransferJobStateMachine.CanTransition(snapshot.Status, request.TargetStatus))
        {
            return TransferJobTransitionResult.InvalidState(
                snapshot.JobId,
                snapshot.Status,
                request.TargetStatus,
                request.ReasonCode);
        }

        var occurredAt = _timeProvider.GetUtcNow();
        var errorCode = Truncate(request.ErrorCode, TransferJobTransitionLimits.MaxErrorCodeLength);
        var attempt = request.Attempt is null
            ? null
            : new TransferJobTransitionAttempt(
                request.Attempt.Result,
                Truncate(request.Attempt.ErrorCode ?? errorCode, TransferJobTransitionLimits.MaxErrorCodeLength),
                request.Attempt.ErrorMessage ?? request.ErrorMessage,
                request.Attempt.StartedAt ?? occurredAt,
                request.Attempt.EndedAt ?? occurredAt);
        var auditAction = ResolveAuditAction(request, attempt);
        var auditOutcome = auditAction == TransferJobAuditActions.DeliveryFailed
            ? AuditOutcome.Failure
            : AuditOutcome.Success;

        var update = new TransferJobTransitionUpdate(
            request.JobId,
            snapshot.Status,
            request.TargetStatus,
            request.ReasonCode,
            request.Actor,
            occurredAt,
            request.NextRetryAt,
            errorCode,
            request.ErrorMessage,
            IncrementAttempts: attempt is not null,
            Attempt: attempt,
            AuditAction: auditAction,
            AuditOutcome: auditOutcome);

        var applied = await _store.TryApplyAsync(update, cancellationToken).ConfigureAwait(false);
        if (!applied)
        {
            return TransferJobTransitionResult.Conflict(
                request.JobId,
                snapshot.Status,
                request.TargetStatus,
                request.ReasonCode);
        }

        return TransferJobTransitionResult.Success(
            request.JobId,
            snapshot.Status,
            request.TargetStatus,
            request.ReasonCode);
    }

    private static string ResolveAuditAction(
        TransferJobTransitionRequest request,
        TransferJobTransitionAttempt? attempt)
    {
        if (request.TargetStatus == TransferJobStatus.Delivered)
        {
            return TransferJobAuditActions.Delivered;
        }

        if (attempt is not null && request.TargetStatus is TransferJobStatus.RetryWait
            or TransferJobStatus.Failed
            or TransferJobStatus.Unknown
            or TransferJobStatus.DeadLetter)
        {
            return TransferJobAuditActions.DeliveryFailed;
        }

        return request.ReasonCode switch
        {
            TransferJobTransitionReasons.Claimed => TransferJobAuditActions.Claimed,
            TransferJobTransitionReasons.LeaseExpired => TransferJobAuditActions.LeaseExpired,
            TransferJobTransitionReasons.DeliverySucceeded => TransferJobAuditActions.Delivered,
            TransferJobTransitionReasons.DeliveryRetryable
                or TransferJobTransitionReasons.DeliveryPermanent
                or TransferJobTransitionReasons.DeliveryUnknown
                or TransferJobTransitionReasons.MaxAttemptsExceeded
                or TransferJobTransitionReasons.UnknownRetry => TransferJobAuditActions.DeliveryFailed,
            TransferJobTransitionReasons.ManualRetry => TransferJobAuditActions.Retried,
            TransferJobTransitionReasons.ManualReplay => TransferJobAuditActions.Replayed,
            TransferJobTransitionReasons.ManualCancel => TransferJobAuditActions.Cancelled,
            _ => TransferJobAuditActions.Transitioned,
        };
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength];
    }
}
