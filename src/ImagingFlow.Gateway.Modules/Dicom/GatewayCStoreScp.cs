using System.Security.Cryptography;
using System.Text;
using FellowOakDicom;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// DICOM SCP that accepts C-ECHO and C-STORE requests and hands received objects to the ingestion pipeline.
/// </summary>
public sealed partial class GatewayCStoreScp : DicomService, IDicomServiceProvider, IDicomCStoreProvider, IDicomCEchoProvider
{
    private readonly ICStoreIngestionService _ingestionService;
    private readonly ISpoolStorage _spoolStorage;
    private readonly DicomOptions _options;

    public GatewayCStoreScp(
        INetworkStream stream,
        Encoding fallbackEncoding,
        ILogger logger,
        DicomServiceDependencies dependencies,
        ICStoreIngestionService ingestionService,
        ISpoolStorage spoolStorage,
        DicomOptions options)
        : base(stream, fallbackEncoding, logger, dependencies)
    {
        ArgumentNullException.ThrowIfNull(ingestionService);
        ArgumentNullException.ThrowIfNull(spoolStorage);
        ArgumentNullException.ThrowIfNull(options);

        _ingestionService = ingestionService;
        _spoolStorage = spoolStorage;
        _options = options;
    }

    public async Task OnReceiveAssociationRequestAsync(DicomAssociation association)
    {
        ArgumentNullException.ThrowIfNull(association);

        if (!string.Equals(association.CalledAE?.Trim(), _options.AeTitle, StringComparison.OrdinalIgnoreCase))
        {
            LogAssociationRejectedCalledAe(Logger, association.CallingAE, association.CalledAE, _options.AeTitle);
            await SendAssociationRejectAsync(
                DicomRejectResult.Permanent,
                DicomRejectSource.ServiceUser,
                DicomRejectReason.CalledAENotRecognized).ConfigureAwait(false);
            return;
        }

        var acceptedAny = false;
        foreach (var context in association.PresentationContexts)
        {
            if (context.AbstractSyntax == DicomUID.Verification)
            {
                context.AcceptTransferSyntaxes(
                    DicomTransferSyntax.ExplicitVRLittleEndian,
                    DicomTransferSyntax.ImplicitVRLittleEndian);
            }
            else if (context.AbstractSyntax.StorageCategory != FellowOakDicom.DicomStorageCategory.None)
            {
                context.AcceptTransferSyntaxes(DicomTransferSyntaxSupport.SupportedTransferSyntaxes.ToArray());
            }
            else
            {
                context.SetResult(DicomPresentationContextResult.RejectAbstractSyntaxNotSupported);
            }

            if (context.Result == DicomPresentationContextResult.Accept)
            {
                acceptedAny = true;
            }
        }

        if (!acceptedAny)
        {
            LogAssociationRejectedNoContext(Logger, association.CallingAE);
            await SendAssociationRejectAsync(
                DicomRejectResult.Permanent,
                DicomRejectSource.ServiceProviderPresentation,
                DicomRejectReason.NoReasonGiven).ConfigureAwait(false);
            return;
        }

        LogAssociationAccepted(Logger, association.CallingAE, association.CalledAE);
        await SendAssociationAcceptAsync(association).ConfigureAwait(false);
    }

    public Task OnReceiveAssociationReleaseRequestAsync()
        => SendAssociationReleaseResponseAsync();

    public void OnReceiveAbort(DicomAbortSource source, DicomAbortReason reason)
        => LogAbortReceived(Logger, source, reason);

    public void OnConnectionClosed(Exception exception)
    {
        if (exception is not null)
        {
            LogConnectionClosedWithError(Logger, exception);
        }
    }

    public Task<DicomCEchoResponse> OnCEchoRequestAsync(DicomCEchoRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        LogCEchoReceived(Logger);
        return Task.FromResult(new DicomCEchoResponse(request, DicomStatus.Success));
    }

    public async Task<DicomCStoreResponse> OnCStoreRequestAsync(DicomCStoreRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var file = request.File;
            if (file is null)
            {
                return Failure(request, DicomStatus.ProcessingFailure, "Received DICOM file is not available.");
            }

            var tempFilePath = file.File?.Name;
            if (string.IsNullOrWhiteSpace(tempFilePath) || !File.Exists(tempFilePath))
            {
                return Failure(request, DicomStatus.ProcessingFailure, "Received DICOM file is not available on disk.");
            }

            var sizeBytes = new FileInfo(tempFilePath).Length;
            if (sizeBytes <= 0)
            {
                return Failure(request, DicomStatus.ProcessingFailure, "Received DICOM file is empty.");
            }

            if (sizeBytes > _options.MaxObjectSizeBytes)
            {
                return Failure(
                    request,
                    DicomStatus.StorageStorageOutOfResources,
                    $"Received object size {sizeBytes} exceeds the configured maximum of {_options.MaxObjectSizeBytes} bytes.");
            }

            var metadata = DicomMetadataExtractor.Extract(file, Association);
            var sha256 = ComputeSha256(tempFilePath);

            var result = await _ingestionService.IngestAsync(
                new CStoreIngestionRequest(tempFilePath, metadata, sizeBytes, sha256),
                CancellationToken.None).ConfigureAwait(false);

            if (result.Success)
            {
                LogCStoreAccepted(Logger, metadata.SopInstanceUid, sizeBytes, result.JobCount);
                return new DicomCStoreResponse(request, DicomStatus.Success);
            }

            LogCStoreRejected(
                Logger,
                metadata.SopInstanceUid,
                result.FailureKind,
                result.ErrorCode,
                result.ErrorMessage);
            return Failure(
                request,
                MapFailureStatus(result.FailureKind),
                result.ErrorMessage ?? result.ErrorCode ?? "C-STORE ingestion failed.");
        }
        catch (Exception exception)
        {
            LogCStoreUnexpectedError(Logger, exception);
            return Failure(request, DicomStatus.ProcessingFailure, "Failed to process the C-STORE request.");
        }
    }

    public async Task OnCStoreRequestExceptionAsync(string tempFileName, Exception e)
    {
        LogCStoreParseFailed(Logger, e, tempFileName);

        if (string.IsNullOrWhiteSpace(tempFileName) || !File.Exists(tempFileName))
        {
            return;
        }

        try
        {
            await _spoolStorage.QuarantineAsync(tempFileName, "C_STORE_PARSE_FAILED", CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception quarantineException)
        {
            LogQuarantineFailed(Logger, quarantineException, tempFileName);
        }
    }

    private static DicomCStoreResponse Failure(DicomCStoreRequest request, DicomStatus status, string errorComment)
        => new(request, new DicomStatus(status, TruncateErrorComment(errorComment)));

    private static string TruncateErrorComment(string errorComment)
    {
        const int maxLength = 64;
        if (string.IsNullOrEmpty(errorComment) || errorComment.Length <= maxLength)
        {
            return errorComment;
        }

        return errorComment[..maxLength];
    }

    private static DicomStatus MapFailureStatus(Core.Contracts.CStoreFailureKind failureKind)
        => failureKind switch
        {
            Core.Contracts.CStoreFailureKind.Capacity => DicomStatus.StorageStorageOutOfResources,
            Core.Contracts.CStoreFailureKind.Storage => DicomStatus.StorageStorageOutOfResources,
            Core.Contracts.CStoreFailureKind.Validation => DicomStatus.StorageCannotUnderstand,
            _ => DicomStatus.ProcessingFailure,
        };

    private static string ComputeSha256(string filePath)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Rejected association from CallingAE={CallingAe} CalledAE={CalledAe}: expected CalledAE={ExpectedAe}")]
    private static partial void LogAssociationRejectedCalledAe(ILogger logger, string? callingAe, string? calledAe, string expectedAe);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Rejected association from CallingAE={CallingAe}: no supported presentation context was proposed")]
    private static partial void LogAssociationRejectedNoContext(ILogger logger, string? callingAe);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Accepted association from CallingAE={CallingAe} CalledAE={CalledAe}")]
    private static partial void LogAssociationAccepted(ILogger logger, string? callingAe, string? calledAe);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Received DICOM abort from {Source} with reason {Reason}")]
    private static partial void LogAbortReceived(ILogger logger, DicomAbortSource source, DicomAbortReason reason);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "DICOM connection closed with an error")]
    private static partial void LogConnectionClosedWithError(ILogger logger, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Received C-ECHO request")]
    private static partial void LogCEchoReceived(ILogger logger);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "C-STORE accepted SopInstanceUid={SopInstanceUid} SizeBytes={SizeBytes} Jobs={JobCount}")]
    private static partial void LogCStoreAccepted(ILogger logger, string sopInstanceUid, long sizeBytes, int jobCount);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "C-STORE rejected SopInstanceUid={SopInstanceUid} FailureKind={FailureKind} ErrorCode={ErrorCode} ErrorMessage={ErrorMessage}")]
    private static partial void LogCStoreRejected(
        ILogger logger,
        string sopInstanceUid,
        Core.Contracts.CStoreFailureKind failureKind,
        string? errorCode,
        string? errorMessage);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "C-STORE request failed with an unexpected error")]
    private static partial void LogCStoreUnexpectedError(ILogger logger, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Failed to parse a received C-STORE dataset TempFile={TempFile}")]
    private static partial void LogCStoreParseFailed(ILogger logger, Exception exception, string? tempFile);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to quarantine unparsable C-STORE temp file {TempFile}")]
    private static partial void LogQuarantineFailed(ILogger logger, Exception exception, string tempFile);
}
