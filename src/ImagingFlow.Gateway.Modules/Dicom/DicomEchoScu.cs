using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Executes a DICOM C-ECHO (Verification) request against a remote node and classifies the outcome.
/// </summary>
public sealed partial class DicomEchoScu : IDicomEchoScu
{
    private readonly ILogger _logger;
    private readonly DicomOptions _options;
    private readonly Func<string, int, bool, string, string, IDicomClient> _clientFactory;
    private string _correlationId = Guid.NewGuid().ToString("N");

    public DicomEchoScu(
        ILoggerFactory loggerFactory,
        DicomOptions options,
        Func<string, int, bool, string, string, IDicomClient>? clientFactory = null)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(options);

        _logger = loggerFactory.CreateLogger<DicomEchoScu>();
        _options = options;
        _clientFactory = clientFactory ?? DicomClientFactory.Create;
    }

    public async Task<DicomEchoResult> SendAsync(DicomEchoRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        _correlationId = Guid.NewGuid().ToString("N");

        if (string.IsNullOrWhiteSpace(request.Host)
            || request.Port <= 0
            || request.Port > 65535
            || string.IsNullOrWhiteSpace(request.CallingAe)
            || string.IsNullOrWhiteSpace(request.CalledAe))
        {
            return DicomEchoResult.Failed(false, "INVALID_REQUEST", "The C-ECHO request is missing required fields.");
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

        var echoRequest = new DicomCEchoRequest();
        echoRequest.OnResponseReceived = (_, response) => responseStatus = response.Status;
        client.RequestTimedOut += (_, _) => timedOut = true;

        try
        {
            await client.AddRequestAsync(echoRequest).ConfigureAwait(false);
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
            return DicomEchoResult.Failed(false, "ASSOCIATION_REJECTED", exception.Message);
        }
        catch (DicomAssociationRequestTimedOutException exception)
        {
            LogEchoTimedOut(_logger, _correlationId, exception, request.Host, request.Port);
            return DicomEchoResult.Failed(true, "ECHO_TIMEOUT", "The C-ECHO association request timed out.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            LogEchoTimedOut(_logger, _correlationId, exception, request.Host, request.Port);
            return DicomEchoResult.Failed(true, "ECHO_TIMEOUT", "The C-ECHO request timed out.");
        }
        catch (Exception exception)
        {
            LogEchoError(_logger, _correlationId, exception, request.Host, request.Port);
            return DicomEchoResult.Failed(true, "ECHO_ERROR", exception.Message);
        }
    }

    internal DicomEchoResult ClassifyResponse(
        DicomStatus? responseStatus,
        bool timedOut,
        string host,
        int port)
    {
        if (timedOut)
        {
            return DicomEchoResult.Failed(true, "ECHO_TIMEOUT", "The C-ECHO request timed out.");
        }

        if (responseStatus is null)
        {
            return DicomEchoResult.Failed(true, "NO_RESPONSE", "No C-ECHO response was received from the destination.");
        }

        if (DicomStatusMapper.IsSuccessStatus(responseStatus))
        {
            return DicomEchoResult.Succeeded(responseStatus.Code);
        }

        var errorCode = DicomStatusMapper.FormatCEchoErrorCode(responseStatus.Code);
        var errorMessage = DicomStatusMapper.ResolveErrorMessage(responseStatus);

        LogEchoStatusFailure(
            _logger,
            _correlationId,
            host,
            port,
            responseStatus.Code,
            errorMessage);

        return DicomEchoResult.Failed(false, errorCode, errorMessage, responseStatus.Code);
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "C-ECHO to {Host}:{Port} failed with status {StatusCode} ({StatusDescription}) CorrelationId={CorrelationId}")]
    private static partial void LogEchoStatusFailure(
        ILogger logger,
        string correlationId,
        string host,
        int port,
        ushort statusCode,
        string statusDescription);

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
        Message = "C-ECHO to {Host}:{Port} was cancelled by timeout CorrelationId={CorrelationId}")]
    private static partial void LogEchoTimedOut(ILogger logger, string correlationId, Exception exception, string host, int port);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "C-ECHO to {Host}:{Port} failed with an error CorrelationId={CorrelationId}")]
    private static partial void LogEchoError(ILogger logger, string correlationId, Exception exception, string host, int port);
}
