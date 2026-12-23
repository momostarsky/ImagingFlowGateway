using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Delivery;

/// <summary>
/// Claims pending transfer jobs and delivers the stored object to the destination node via C-STORE.
/// </summary>
public sealed partial class TransferDeliveryProcessor
{
    private const string WorkerActor = "WORKER";

    private readonly ITransferJobStore _jobStore;
    private readonly IDicomStoreScu _storeScu;
    private readonly ISpoolStorage _spoolStorage;
    private readonly TransferDeliveryOptions _options;
    private readonly RetryPolicy _retryPolicy;
    private readonly ITransferJobTransitionService? _transitionService;
    private readonly ILogger<TransferDeliveryProcessor>? _logger;

    public TransferDeliveryProcessor(
        ITransferJobStore jobStore,
        IDicomStoreScu storeScu,
        ISpoolStorage spoolStorage,
        TransferDeliveryOptions options,
        RetryPolicy? retryPolicy = null,
        ITransferJobTransitionService? transitionService = null,
        ILogger<TransferDeliveryProcessor>? logger = null)
    {
        _jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));
        _storeScu = storeScu ?? throw new ArgumentNullException(nameof(storeScu));
        _spoolStorage = spoolStorage ?? throw new ArgumentNullException(nameof(spoolStorage));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _retryPolicy = retryPolicy ?? new RetryPolicy(options);
        _transitionService = transitionService;
        _logger = logger;
    }

    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var claim = await _jobStore.ClaimNextAsync(now, cancellationToken).ConfigureAwait(false);
        if (claim is null)
        {
            return false;
        }

        await ProcessClaimedAsync(claim, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task ProcessClaimedAsync(TransferJobClaim claim, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claim);

        var node = await _jobStore.GetNodeAsync(claim.DestinationId, cancellationToken).ConfigureAwait(false);
        if (node is null || !node.Enabled || string.IsNullOrWhiteSpace(node.Host) || node.Port <= 0)
        {
            await CompleteAsync(
                claim,
                TransferJobStatus.Failed,
                TransferAttemptResult.Failure,
                "DESTINATION_UNAVAILABLE",
                "Destination node is missing, disabled, or has no host/port.",
                null,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var objectData = await _jobStore.GetObjectAsync(claim.ObjectId, cancellationToken).ConfigureAwait(false);
        if (objectData is null)
        {
            await CompleteAsync(
                claim,
                TransferJobStatus.Failed,
                TransferAttemptResult.Failure,
                "OBJECT_NOT_FOUND",
                "Stored object record was not found.",
                null,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        string filePath;
        try
        {
            filePath = _spoolStorage.ResolvePath(objectData.FilePath);
        }
        catch (ArgumentException exception)
        {
            await CompleteAsync(
                claim,
                TransferJobStatus.Failed,
                TransferAttemptResult.Failure,
                "INVALID_OBJECT_PATH",
                exception.Message,
                null,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!File.Exists(filePath))
        {
            await CompleteAsync(
                claim,
                TransferJobStatus.Failed,
                TransferAttemptResult.Failure,
                "OBJECT_FILE_MISSING",
                $"Stored object file was not found: {objectData.FilePath}",
                null,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        DicomStoreSendResult sendResult;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_options.RequestTimeout);

            sendResult = await _storeScu.SendAsync(
                new DicomStoreSendRequest(
                    node.Host!,
                    node.Port,
                    "IMAGINGFLOW",
                    node.AeTitle,
                    filePath,
                    objectData.SopInstanceUid,
                    node.UseTls),
                timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sendResult = DicomStoreSendResult.Failed(true, "DELIVERY_TIMEOUT", "C-STORE delivery timed out.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            sendResult = DicomStoreSendResult.Failed(true, "DELIVERY_ERROR", exception.Message);
        }

        if (sendResult.Success)
        {
            await CompleteAsync(
                claim,
                TransferJobStatus.Delivered,
                TransferAttemptResult.Success,
                null,
                null,
                null,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var attempts = claim.Attempts + 1;
        var errorCode = string.IsNullOrWhiteSpace(sendResult.ErrorCode)
            ? "DELIVERY_FAILED"
            : sendResult.ErrorCode;
        var errorMessage = sendResult.ErrorMessage ?? "C-STORE delivery failed.";
        var category = DeliveryErrorClassifier.Classify(errorCode);

        switch (category)
        {
            case DeliveryErrorCategory.Permanent:
                await CompleteAsync(
                    claim,
                    TransferJobStatus.Failed,
                    TransferAttemptResult.Failure,
                    errorCode,
                    errorMessage,
                    null,
                    cancellationToken).ConfigureAwait(false);
                return;

            case DeliveryErrorCategory.Retryable:
                await HandleRetryableOutcomeAsync(
                    claim,
                    attempts,
                    errorCode,
                    errorMessage,
                    cancellationToken).ConfigureAwait(false);
                return;

            default:
                await HandleUnknownOutcomeAsync(
                    claim,
                    attempts,
                    errorCode,
                    errorMessage,
                    cancellationToken).ConfigureAwait(false);
                return;
        }
    }

    public TimeSpan ComputeRetryDelay(int attempts) => _retryPolicy.ComputeDelay(attempts);

    private async Task HandleRetryableOutcomeAsync(
        TransferJobClaim claim,
        int attempts,
        string errorCode,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        if (_retryPolicy.IsMaxAttemptsReached(attempts))
        {
            if (_logger is not null)
            {
                LogDeadLetterReached(_logger, claim.JobId, attempts, errorCode);
            }

            await CompleteAsync(
                claim,
                TransferJobStatus.DeadLetter,
                TransferAttemptResult.Failure,
                errorCode,
                errorMessage,
                null,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var nextRetryAt = DateTimeOffset.UtcNow.Add(_retryPolicy.ComputeDelay(attempts));
        await CompleteAsync(
            claim,
            TransferJobStatus.RetryWait,
            TransferAttemptResult.Failure,
            errorCode,
            errorMessage,
            nextRetryAt,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleUnknownOutcomeAsync(
        TransferJobClaim claim,
        int attempts,
        string errorCode,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        if (_logger is not null)
        {
            LogUnknownOutcome(
                _logger,
                claim.JobId,
                claim.SopInstanceUid,
                attempts,
                errorCode);
        }

        var maxAttemptsReached = _retryPolicy.IsMaxAttemptsReached(attempts);
        if (_transitionService is null)
        {
            // 未注入迁移服务时单次落库到最终状态，避免重复递增尝试次数。
            DateTimeOffset? fallbackNextRetryAt = maxAttemptsReached
                ? null
                : DateTimeOffset.UtcNow.Add(_retryPolicy.ComputeDelay(attempts));
            await CompleteAsync(
                claim,
                maxAttemptsReached ? TransferJobStatus.Failed : TransferJobStatus.RetryWait,
                TransferAttemptResult.Unknown,
                errorCode,
                errorMessage,
                fallbackNextRetryAt,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        // 先记录结果未知，再按至少一次语义迁移到 RetryWait（达到上限时迁移到 Failed）。
        await CompleteAsync(
            claim,
            TransferJobStatus.Unknown,
            TransferAttemptResult.Unknown,
            errorCode,
            errorMessage,
            null,
            cancellationToken).ConfigureAwait(false);

        if (maxAttemptsReached)
        {
            await TransitionAfterUnknownAsync(
                claim.JobId,
                TransferJobStatus.Failed,
                TransferJobTransitionReasons.MaxAttemptsExceeded,
                errorCode,
                errorMessage,
                null,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var nextRetryAt = DateTimeOffset.UtcNow.Add(_retryPolicy.ComputeDelay(attempts));
        await TransitionAfterUnknownAsync(
            claim.JobId,
            TransferJobStatus.RetryWait,
            TransferJobTransitionReasons.UnknownRetry,
            errorCode,
            errorMessage,
            nextRetryAt,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task TransitionAfterUnknownAsync(
        Guid jobId,
        TransferJobStatus targetStatus,
        string reasonCode,
        string errorCode,
        string errorMessage,
        DateTimeOffset? nextRetryAt,
        CancellationToken cancellationToken)
    {
        var result = await _transitionService!.TransitionAsync(
            new TransferJobTransitionRequest(
                jobId,
                targetStatus,
                reasonCode,
                WorkerActor,
                errorCode,
                errorMessage,
                nextRetryAt),
            cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded && _logger is not null)
        {
            LogFollowUpTransitionFailed(
                _logger,
                jobId,
                targetStatus,
                reasonCode,
                result.Outcome);
        }
    }

    private Task CompleteAsync(
        TransferJobClaim claim,
        TransferJobStatus status,
        TransferAttemptResult result,
        string? errorCode,
        string? errorMessage,
        DateTimeOffset? nextRetryAt,
        CancellationToken cancellationToken)
    {
        return _jobStore.CompleteAsync(
            claim.JobId,
            new TransferJobCompletion(status, result, errorCode, errorMessage, nextRetryAt),
            cancellationToken);
    }

    [LoggerMessage(
        EventId = 3301,
        Level = LogLevel.Warning,
        Message = "C-STORE delivery outcome is unknown for job {JobId} (SopInstanceUid={SopInstanceUid}, Attempts={Attempts}, ErrorCode={ErrorCode}); retrying with at-least-once semantics.")]
    private static partial void LogUnknownOutcome(
        ILogger logger,
        Guid jobId,
        string sopInstanceUid,
        int attempts,
        string errorCode);

    [LoggerMessage(
        EventId = 3302,
        Level = LogLevel.Warning,
        Message = "Transfer job {JobId} reached max attempts ({Attempts}) with error {ErrorCode}; moved to DeadLetter.")]
    private static partial void LogDeadLetterReached(
        ILogger logger,
        Guid jobId,
        int attempts,
        string errorCode);

    [LoggerMessage(
        EventId = 3303,
        Level = LogLevel.Warning,
        Message = "Follow-up transition for job {JobId} to {TargetStatus} with reason {ReasonCode} did not succeed (Outcome={Outcome}).")]
    private static partial void LogFollowUpTransitionFailed(
        ILogger logger,
        Guid jobId,
        TransferJobStatus targetStatus,
        string reasonCode,
        TransferJobTransitionOutcome outcome);
}
