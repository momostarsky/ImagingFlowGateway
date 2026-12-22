using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Delivery;

/// <summary>
/// Claims pending transfer jobs and delivers the stored object to the destination node via C-STORE.
/// </summary>
public sealed class TransferDeliveryProcessor
{
    private readonly ITransferJobStore _jobStore;
    private readonly IDicomStoreScu _storeScu;
    private readonly ISpoolStorage _spoolStorage;
    private readonly TransferDeliveryOptions _options;

    public TransferDeliveryProcessor(
        ITransferJobStore jobStore,
        IDicomStoreScu storeScu,
        ISpoolStorage spoolStorage,
        TransferDeliveryOptions options)
    {
        _jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));
        _storeScu = storeScu ?? throw new ArgumentNullException(nameof(storeScu));
        _spoolStorage = spoolStorage ?? throw new ArgumentNullException(nameof(spoolStorage));
        _options = options ?? throw new ArgumentNullException(nameof(options));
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
                    objectData.SopInstanceUid),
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
        if (!sendResult.Retryable || attempts >= _options.MaxAttempts)
        {
            await CompleteAsync(
                claim,
                TransferJobStatus.Failed,
                TransferAttemptResult.Failure,
                sendResult.ErrorCode ?? "DELIVERY_FAILED",
                sendResult.ErrorMessage ?? "C-STORE delivery failed.",
                null,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var delay = ComputeRetryDelay(attempts);
        await CompleteAsync(
            claim,
            TransferJobStatus.RetryWait,
            TransferAttemptResult.Failure,
            sendResult.ErrorCode ?? "DELIVERY_FAILED",
            sendResult.ErrorMessage ?? "C-STORE delivery failed.",
            DateTimeOffset.UtcNow.Add(delay),
            cancellationToken).ConfigureAwait(false);
    }

    public TimeSpan ComputeRetryDelay(int attempts)
    {
        var exponent = Math.Clamp(attempts - 1, 0, 10);
        var seconds = _options.BaseRetryDelay.TotalSeconds * Math.Pow(2, exponent);
        var delay = TimeSpan.FromSeconds(seconds);
        return delay > _options.MaxRetryDelay ? _options.MaxRetryDelay : delay;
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
}
