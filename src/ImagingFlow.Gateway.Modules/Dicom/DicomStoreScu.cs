using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using FellowOakDicom.Network.Tls;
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
    private readonly ITlsInitiator? _tlsInitiator;
    private string _correlationId = Guid.NewGuid().ToString("N");

    public DicomStoreScu(
        ILoggerFactory loggerFactory,
        DicomOptions options,
        Func<string, int, bool, string, string, IDicomClient>? clientFactory = null,
        ITlsInitiator? tlsInitiator = null)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(options);

        _logger = loggerFactory.CreateLogger<DicomStoreScu>();
        _options = options;
        _clientFactory = clientFactory ?? DicomClientFactory.Create;
        _tlsInitiator = tlsInitiator;
    }

    public async Task<DicomStoreSendResult> SendAsync(DicomStoreSendRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        _correlationId = Guid.NewGuid().ToString("N");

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

        var validation = DicomObjectValidator.ValidateFile(request.FilePath);
        if (!validation.Success)
        {
            return DicomStoreSendResult.Failed(false, validation.ErrorCode, validation.ErrorMessage);
        }

        DicomRuntime.EnsureInitialized();

        var timeoutMs = checked((int)Math.Min(int.MaxValue, _options.DeliveryRequestTimeoutSeconds * 1000L));
        var client = CreateClient(request);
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
                _correlationId,
                exception,
                request.Host,
                request.Port,
                exception.RejectResult,
                exception.RejectSource,
                exception.RejectReason);
            return DicomStoreSendResult.Failed(false, "ASSOCIATION_REJECTED", exception.Message);
        }
        catch (DicomAssociationAbortedException exception)
        {
            LogAssociationAborted(_logger, _correlationId, exception, request.Host, request.Port);
            return DicomStoreSendResult.Failed(false, DicomStatusMapper.AssociationAbortedErrorCode, exception.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            LogDeliveryTimedOut(_logger, _correlationId, exception, request.Host, request.Port);
            return DicomStoreSendResult.Failed(true, "DELIVERY_TIMEOUT", "The C-STORE delivery timed out.");
        }
        catch (Exception exception)
        {
            LogDeliveryError(_logger, _correlationId, exception, request.Host, request.Port);
            return DicomStoreSendResult.Failed(true, "DELIVERY_ERROR", exception.Message);
        }
    }

    private IDicomClient CreateClient(DicomStoreSendRequest request)
    {
        if (request.UseTls && _tlsInitiator is not null)
        {
            return DicomClientFactory.Create(
                request.Host,
                request.Port,
                _tlsInitiator,
                request.CallingAe,
                request.CalledAe);
        }

        return _clientFactory(
            request.Host,
            request.Port,
            request.UseTls,
            request.CallingAe,
            request.CalledAe);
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

        if (DicomStatusMapper.IsSuccessStatus(responseStatus))
        {
            return DicomStoreSendResult.Succeeded();
        }

        var retryable = DicomStatusMapper.IsRetryableStatus(responseStatus);
        var errorCode = DicomStatusMapper.FormatCStoreErrorCode(responseStatus.Code);
        var errorMessage = DicomStatusMapper.ResolveErrorMessage(responseStatus);

        LogCStoreStatusFailure(
            _logger,
            _correlationId,
            host,
            port,
            responseStatus.Code,
            errorMessage,
            retryable);

        return DicomStoreSendResult.Failed(retryable, errorCode, errorMessage);
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "C-STORE to {Host}:{Port} failed with status {StatusCode} ({StatusDescription}) Retryable={Retryable} CorrelationId={CorrelationId}")]
    private static partial void LogCStoreStatusFailure(
        ILogger logger,
        string correlationId,
        string host,
        int port,
        ushort statusCode,
        string statusDescription,
        bool retryable);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Association to {Host}:{Port} was rejected Result={Result} Source={Source} Reason={Reason} CorrelationId={CorrelationId}")]
    private static partial void LogAssociationRejected(
        ILogger logger,
        string correlationId,
        Exception exception,
        string host,
        int port,
        DicomRejectResult result,
        DicomRejectSource source,
        DicomRejectReason reason);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Association to {Host}:{Port} was aborted before a C-STORE response was received CorrelationId={CorrelationId}")]
    private static partial void LogAssociationAborted(ILogger logger, string correlationId, Exception exception, string host, int port);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "C-STORE to {Host}:{Port} was cancelled by timeout CorrelationId={CorrelationId}")]
    private static partial void LogDeliveryTimedOut(ILogger logger, string correlationId, Exception exception, string host, int port);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "C-STORE to {Host}:{Port} failed with an error CorrelationId={CorrelationId}")]
    private static partial void LogDeliveryError(ILogger logger, string correlationId, Exception exception, string host, int port);
}
