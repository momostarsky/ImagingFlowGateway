using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Sends stored DICOM objects to a destination node using C-STORE and classifies the outcome.
/// </summary>
public sealed partial class DicomStoreScu : IDicomStoreScu
{
    private readonly ILogger _logger;
    private readonly DicomOptions _options;
    private readonly Func<string, int, bool, string, string, IDicomClient> _clientFactory;

    public DicomStoreScu(
        ILoggerFactory loggerFactory,
        DicomOptions options,
        Func<string, int, bool, string, string, IDicomClient>? clientFactory = null)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(options);

        _logger = loggerFactory.CreateLogger<DicomStoreScu>();
        _options = options;
        _clientFactory = clientFactory ?? DicomClientFactory.Create;
    }

    public async Task<DicomStoreSendResult> SendAsync(DicomStoreSendRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Host)
            || request.Port <= 0
            || request.Port > 65535
            || string.IsNullOrWhiteSpace(request.FilePath)
            || string.IsNullOrWhiteSpace(request.CallingAe)
            || string.IsNullOrWhiteSpace(request.CalledAe))
        {
            return DicomStoreSendResult.Failed(false, "INVALID_REQUEST", "The C-STORE request is missing required fields.");
        }

        if (!File.Exists(request.FilePath))
        {
            return DicomStoreSendResult.Failed(false, "OBJECT_FILE_MISSING", $"The object file '{request.FilePath}' does not exist.");
        }

        DicomRuntime.EnsureInitialized();

        var timeoutMs = checked((int)Math.Min(int.MaxValue, _options.DeliveryRequestTimeoutSeconds * 1000L));
        var client = _clientFactory(request.Host, request.Port, false, request.CallingAe, request.CalledAe);
        client.ClientOptions.ConnectionTimeoutInMs = timeoutMs;
        client.ClientOptions.AssociationRequestTimeoutInMs = timeoutMs;
        client.ClientOptions.AssociationReleaseTimeoutInMs = timeoutMs;
        client.ServiceOptions.RequestTimeout = TimeSpan.FromSeconds(_options.DeliveryRequestTimeoutSeconds);

        DicomStatus? responseStatus = null;
        var timedOut = false;

        var cstoreRequest = new DicomCStoreRequest(request.FilePath);
        cstoreRequest.OnResponseReceived = (_, response) => responseStatus = response.Status;
        client.RequestTimedOut += (_, _) => timedOut = true;

        try
        {
            await client.AddRequestAsync(cstoreRequest).ConfigureAwait(false);
            await client.SendAsync(cancellationToken, DicomClientCancellationMode.ImmediatelyReleaseAssociation).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            return ClassifyResponse(responseStatus, timedOut, request.Host, request.Port);
        }
        catch (DicomAssociationRejectedException exception)
        {
            LogAssociationRejected(
                _logger,
                exception,
                request.Host,
                request.Port,
                exception.RejectResult,
                exception.RejectSource,
                exception.RejectReason);
            return DicomStoreSendResult.Failed(false, "ASSOCIATION_REJECTED", exception.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            LogDeliveryTimedOut(_logger, exception, request.Host, request.Port);
            return DicomStoreSendResult.Failed(true, "DELIVERY_TIMEOUT", "The C-STORE delivery timed out.");
        }
        catch (Exception exception)
        {
            LogDeliveryError(_logger, exception, request.Host, request.Port);
            return DicomStoreSendResult.Failed(true, "DELIVERY_ERROR", exception.Message);
        }
    }

    internal DicomStoreSendResult ClassifyResponse(
        DicomStatus? responseStatus,
        bool timedOut,
        string host,
        int port)
    {
        if (timedOut)
        {
            return DicomStoreSendResult.Failed(true, "DELIVERY_TIMEOUT", "The C-STORE request timed out.");
        }

        if (responseStatus is null)
        {
            return DicomStoreSendResult.Failed(true, "NO_RESPONSE", "No C-STORE response was received from the destination.");
        }

        if (responseStatus.State is DicomState.Success or DicomState.Warning)
        {
            return DicomStoreSendResult.Succeeded();
        }

        var retryable = IsRetryableStatus(responseStatus);
        var errorCode = $"C_STORE_{responseStatus.Code:X4}";
        var errorMessage = string.IsNullOrWhiteSpace(responseStatus.Description)
            ? responseStatus.ToString()
            : responseStatus.Description;

        LogCStoreStatusFailure(
            _logger,
            host,
            port,
            responseStatus.Code,
            errorMessage,
            retryable);

        return DicomStoreSendResult.Failed(retryable, errorCode, errorMessage);
    }

    private static bool IsRetryableStatus(DicomStatus status)
        => status.Code == DicomStatus.StorageStorageOutOfResources.Code
            || status.Code == DicomStatus.ProcessingFailure.Code
            || status.Code == DicomStatus.ResourceLimitation.Code;

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "C-STORE to {Host}:{Port} failed with status {StatusCode} ({StatusDescription}) Retryable={Retryable}")]
    private static partial void LogCStoreStatusFailure(
        ILogger logger,
        string host,
        int port,
        ushort statusCode,
        string statusDescription,
        bool retryable);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Association to {Host}:{Port} was rejected Result={Result} Source={Source} Reason={Reason}")]
    private static partial void LogAssociationRejected(
        ILogger logger,
        Exception exception,
        string host,
        int port,
        DicomRejectResult result,
        DicomRejectSource source,
        DicomRejectReason reason);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "C-STORE to {Host}:{Port} was cancelled by timeout")]
    private static partial void LogDeliveryTimedOut(ILogger logger, Exception exception, string host, int port);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "C-STORE to {Host}:{Port} failed with an error")]
    private static partial void LogDeliveryError(ILogger logger, Exception exception, string host, int port);
}
