using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

public static class TransferJobTransitionErrors
{
    public const string JobNotFound = "JOB_NOT_FOUND";
    public const string InvalidStateTransition = "INVALID_STATE_TRANSITION";
    public const string ConcurrencyConflict = "CONCURRENCY_CONFLICT";
}

public static class TransferJobTransitionReasons
{
    public const string Claimed = "CLAIMED";
    public const string LeaseExpired = "LEASE_EXPIRED";
    public const string DeliverySucceeded = "DELIVERY_SUCCEEDED";
    public const string DeliveryRetryable = "DELIVERY_RETRYABLE_FAILURE";
    public const string DeliveryPermanent = "DELIVERY_PERMANENT_FAILURE";
    public const string DeliveryUnknown = "DELIVERY_UNKNOWN";
    public const string MaxAttemptsExceeded = "MAX_ATTEMPTS_EXCEEDED";
    public const string UnknownRetry = "UNKNOWN_RETRY";
    public const string ManualRetry = "MANUAL_RETRY";
    public const string ManualReplay = "MANUAL_REPLAY";
    public const string ManualCancel = "MANUAL_CANCEL";
}

public static class TransferJobAuditActions
{
    public const string Claimed = "TRANSFER_JOB_CLAIMED";
    public const string LeaseExpired = "TRANSFER_JOB_LEASE_EXPIRED";
    public const string Delivered = "C_STORE_DELIVERED";
    public const string DeliveryFailed = "C_STORE_DELIVERY_FAILED";
    public const string Retried = "TRANSFER_JOB_RETRIED";
    public const string Replayed = "TRANSFER_JOB_REPLAYED";
    public const string Cancelled = "TRANSFER_JOB_CANCELLED";
    public const string Transitioned = "TRANSFER_JOB_TRANSITIONED";
}

public static class TransferJobTransitionLimits
{
    public const int MaxErrorCodeLength = 64;
    public const int MaxActorLength = 200;
}

public enum TransferJobTransitionOutcome
{
    Success,
    Idempotent,
    NotFound,
    InvalidState,
    Conflict,
}

public sealed record TransferJobTransitionAttempt(
    TransferAttemptResult Result,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    DateTimeOffset? StartedAt = null,
    DateTimeOffset? EndedAt = null);

public sealed record TransferJobTransitionRequest(
    Guid JobId,
    TransferJobStatus TargetStatus,
    string ReasonCode,
    string Actor,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    DateTimeOffset? NextRetryAt = null,
    TransferJobTransitionAttempt? Attempt = null);

public sealed record TransferJobTransitionSnapshot(
    Guid JobId,
    TransferJobStatus Status,
    int Attempts,
    DateTimeOffset? NextRetryAt);

public sealed record TransferJobTransitionUpdate(
    Guid JobId,
    TransferJobStatus ExpectedStatus,
    TransferJobStatus TargetStatus,
    string ReasonCode,
    string Actor,
    DateTimeOffset OccurredAt,
    DateTimeOffset? NextRetryAt,
    string? ErrorCode,
    string? ErrorMessage,
    bool IncrementAttempts,
    TransferJobTransitionAttempt? Attempt,
    string AuditAction,
    AuditOutcome AuditOutcome);

public sealed record TransferJobTransitionResult(
    TransferJobTransitionOutcome Outcome,
    Guid JobId,
    TransferJobStatus? FromStatus,
    TransferJobStatus? ToStatus,
    string? ReasonCode,
    string? ErrorCode,
    string? Message)
{
    public bool Succeeded => Outcome is TransferJobTransitionOutcome.Success or TransferJobTransitionOutcome.Idempotent;

    public static TransferJobTransitionResult Success(
        Guid jobId,
        TransferJobStatus fromStatus,
        TransferJobStatus toStatus,
        string reasonCode)
        => new(
            TransferJobTransitionOutcome.Success,
            jobId,
            fromStatus,
            toStatus,
            reasonCode,
            null,
            null);

    public static TransferJobTransitionResult Idempotent(
        Guid jobId,
        TransferJobStatus status,
        string reasonCode)
        => new(
            TransferJobTransitionOutcome.Idempotent,
            jobId,
            status,
            status,
            reasonCode,
            null,
            null);

    public static TransferJobTransitionResult NotFound(Guid jobId, string reasonCode)
        => new(
            TransferJobTransitionOutcome.NotFound,
            jobId,
            null,
            null,
            reasonCode,
            TransferJobTransitionErrors.JobNotFound,
            $"Transfer job '{jobId:D}' was not found.");

    public static TransferJobTransitionResult InvalidState(
        Guid jobId,
        TransferJobStatus fromStatus,
        TransferJobStatus toStatus,
        string reasonCode)
        => new(
            TransferJobTransitionOutcome.InvalidState,
            jobId,
            fromStatus,
            toStatus,
            reasonCode,
            TransferJobTransitionErrors.InvalidStateTransition,
            $"Transfer job cannot transition from {fromStatus} to {toStatus}.");

    public static TransferJobTransitionResult Conflict(
        Guid jobId,
        TransferJobStatus expectedStatus,
        TransferJobStatus targetStatus,
        string reasonCode)
        => new(
            TransferJobTransitionOutcome.Conflict,
            jobId,
            expectedStatus,
            targetStatus,
            reasonCode,
            TransferJobTransitionErrors.ConcurrencyConflict,
            "Transfer job status changed concurrently; transition was not applied.");
}

public interface ITransferJobTransitionService
{
    Task<TransferJobTransitionResult> TransitionAsync(
        TransferJobTransitionRequest request,
        CancellationToken cancellationToken);
}

public interface ITransferJobTransitionStore
{
    Task<TransferJobTransitionSnapshot?> GetAsync(Guid jobId, CancellationToken cancellationToken);

    Task<bool> TryApplyAsync(TransferJobTransitionUpdate update, CancellationToken cancellationToken);
}
