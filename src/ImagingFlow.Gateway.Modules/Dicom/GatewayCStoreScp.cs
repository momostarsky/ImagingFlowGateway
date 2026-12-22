using System.Text;
using FellowOakDicom;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Ingestion;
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
    private readonly DicomResourceLimiter _resourceLimiter;
    private readonly DicomCompatibilityPolicy _compatibilityPolicy;
    private readonly IAuditEventWriter? _auditEventWriter;
    private readonly IIngestionValidator _ingestionValidator;
    private readonly IStorageAdmissionControl? _admissionControl;
    private readonly IStorageProtectionEventWriter? _storageEventWriter;
    private readonly string _correlationId = Guid.NewGuid().ToString("N");
    private string? _callingAe;

    public GatewayCStoreScp(
        INetworkStream stream,
        Encoding fallbackEncoding,
        ILogger logger,
        DicomServiceDependencies dependencies,
        ICStoreIngestionService ingestionService,
        ISpoolStorage spoolStorage,
        DicomOptions options,
        DicomResourceLimiter? resourceLimiter = null,
        IAuditEventWriter? auditEventWriter = null,
        IIngestionValidator? ingestionValidator = null,
        IStorageAdmissionControl? admissionControl = null,
        IStorageProtectionEventWriter? storageEventWriter = null)
        : base(stream, fallbackEncoding, logger, dependencies)
    {
        ArgumentNullException.ThrowIfNull(ingestionService);
        ArgumentNullException.ThrowIfNull(spoolStorage);
        ArgumentNullException.ThrowIfNull(options);

        _ingestionService = ingestionService;
        _spoolStorage = spoolStorage;
        _options = options;
        _resourceLimiter = resourceLimiter ?? new DicomResourceLimiter(options.MaxConcurrentStores);
        _compatibilityPolicy = new DicomCompatibilityPolicy(options.Compatibility);
        _auditEventWriter = auditEventWriter;
        _ingestionValidator = ingestionValidator ?? new DicomIngestionValidator(options);
        _admissionControl = admissionControl;
        _storageEventWriter = storageEventWriter;
    }

    public async Task OnReceiveAssociationRequestAsync(DicomAssociation association)
    {
        ArgumentNullException.ThrowIfNull(association);
        _callingAe = association.CallingAE;

        var negotiation = DicomAssociationNegotiator.Negotiate(
            association,
            _options.AeTitle,
            _compatibilityPolicy);
        if (!negotiation.Accepted)
        {
            if (negotiation.RejectReason == DicomRejectReason.CalledAENotRecognized)
            {
                LogAssociationRejectedCalledAe(Logger, _correlationId, association.CallingAE, association.CalledAE, _options.AeTitle);
            }
            else
            {
                LogAssociationRejectedNoContext(Logger, _correlationId, association.CallingAE);
            }

            await SendAssociationRejectAsync(
                negotiation.RejectResult,
                negotiation.RejectSource,
                negotiation.RejectReason).ConfigureAwait(false);
            return;
        }

        if (negotiation.PermissiveModeUsed)
        {
            var audited = await TryAuditPermissiveParsingAsync(
                association.CallingAE,
                $"association:{association.CallingAE}",
                $"Permissive parsing accepted for CallingAE '{association.CallingAE}'.").ConfigureAwait(false);
            if (!audited)
            {
                LogPermissiveAuditFailed(Logger, _correlationId, association.CallingAE);
                await SendAssociationRejectAsync(
                    DicomRejectResult.Permanent,
                    DicomRejectSource.ServiceProviderACSE,
                    DicomRejectReason.NoReasonGiven).ConfigureAwait(false);
                return;
            }

            LogPermissiveParsingAccepted(Logger, _correlationId, association.CallingAE);
        }

        LogAssociationAccepted(
            Logger,
            _correlationId,
            association.CallingAE,
            association.CalledAE,
            negotiation.AcceptedContextCount,
            negotiation.RejectedContextCount);
        await SendAssociationAcceptAsync(association).ConfigureAwait(false);
    }

    public Task OnReceiveAssociationReleaseRequestAsync()
        => SendAssociationReleaseResponseAsync();

    public void OnReceiveAbort(DicomAbortSource source, DicomAbortReason reason)
        => LogAbortReceived(Logger, _correlationId, source, reason);

    public void OnConnectionClosed(Exception exception)
    {
        if (exception is not null)
        {
            LogConnectionClosedWithError(Logger, _correlationId, exception);
        }
    }

    public Task<DicomCEchoResponse> OnCEchoRequestAsync(DicomCEchoRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        LogCEchoReceived(Logger, _correlationId);
        return Task.FromResult(new DicomCEchoResponse(request, DicomStatus.Success));
    }

    public async Task<DicomCStoreResponse> OnCStoreRequestAsync(DicomCStoreRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_resourceLimiter.TryAcquireStoreSlot())
        {
            LogConcurrentStoreLimitReached(Logger, _correlationId, _resourceLimiter.MaxConcurrentStores);
            var rejectedTempFile = request.File?.File?.Name;
            if (!string.IsNullOrWhiteSpace(rejectedTempFile))
            {
                TryDeleteTempFile(rejectedTempFile);
            }

            return Failure(
                request,
                DicomStatus.StorageStorageOutOfResources,
                "Too many concurrent C-STORE requests are being processed.");
        }

        IStorageReservationLease? reservationLease = null;
        var reservationCommitted = false;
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

            var sopInstanceUid = TryResolveSopInstanceUid(file);
            if (_admissionControl is not null)
            {
                var admission = await _admissionControl
                    .TryBeginAsync(sopInstanceUid, CancellationToken.None)
                    .ConfigureAwait(false);
                if (!admission.Granted || admission.Lease is null)
                {
                    TryDeleteTempFile(tempFilePath);
                    var rejection = admission.Rejection;
                    LogStorageAdmissionRejected(Logger, _correlationId, rejection?.ErrorCode, rejection?.Message);
                    return Failure(
                        request,
                        DicomStatus.StorageStorageOutOfResources,
                        rejection?.Message ?? "Storage capacity is unavailable.");
                }

                reservationLease = admission.Lease;
            }

            var callerAe = ResolveCallerAe(file);
            var validation = await _ingestionValidator
                .ValidateFileAsync(tempFilePath, callerAe, CancellationToken.None)
                .ConfigureAwait(false);
            if (!validation.Success || validation.ValidatedObject is null)
            {
                TryDeleteTempFile(tempFilePath);
                if (string.Equals(validation.ErrorCode, DicomIngestionValidator.MaxObjectSizeExceededErrorCode, StringComparison.Ordinal))
                {
                    await TryWriteStorageRejectionEventAsync(
                        validation.ErrorCode,
                        validation.ErrorMessage,
                        sopInstanceUid,
                        reservationLease?.ReservedBytes ?? 0).ConfigureAwait(false);
                }

                return Failure(
                    request,
                    MapObjectValidationStatus(validation.ErrorCode),
                    validation.ErrorMessage);
            }

            var validated = validation.ValidatedObject;
            var metadata = validated.Metadata;
            if (validated.PermissiveSyntaxUsed)
            {
                var audited = await TryAuditPermissiveParsingAsync(
                    callerAe,
                    $"dicom_object:{metadata.SopInstanceUid}",
                    $"Permissive parsing used for SOP Instance '{metadata.SopInstanceUid}' from CallingAE '{callerAe}'.").ConfigureAwait(false);
                if (!audited)
                {
                    TryDeleteTempFile(tempFilePath);
                    LogPermissiveAuditFailed(Logger, _correlationId, callerAe);
                    return Failure(
                        request,
                        DicomStatus.StorageCannotUnderstand,
                        "Permissive parsing usage could not be audited.");
                }

                LogPermissiveParsingAccepted(Logger, _correlationId, callerAe);
            }

            var result = await _ingestionService.IngestAsync(
                new CStoreIngestionRequest(
                    tempFilePath,
                    metadata,
                    validated.SizeBytes,
                    validated.Sha256,
                    reservationLease),
                CancellationToken.None).ConfigureAwait(false);

            if (result.Success)
            {
                reservationLease?.Commit(validated.SizeBytes);
                reservationCommitted = reservationLease is not null;
                LogCStoreAccepted(Logger, _correlationId, metadata.SopInstanceUid, validated.SizeBytes, result.JobCount);
                return new DicomCStoreResponse(request, DicomStatus.Success);
            }

            if (result.FailureKind == CStoreFailureKind.Capacity)
            {
                TryDeleteTempFile(tempFilePath);
            }

            if (result.FailureKind is CStoreFailureKind.Storage or CStoreFailureKind.Persistence)
            {
                await TryWriteStorageRejectionEventAsync(
                    result.ErrorCode,
                    result.ErrorMessage,
                    metadata.SopInstanceUid,
                    reservationLease?.ReservedBytes ?? 0).ConfigureAwait(false);
            }

            LogCStoreRejected(
                Logger,
                _correlationId,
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
            LogCStoreUnexpectedError(Logger, _correlationId, exception);
            return Failure(request, DicomStatus.ProcessingFailure, "Failed to process the C-STORE request.");
        }
        finally
        {
            if (reservationLease is not null && !reservationCommitted)
            {
                reservationLease.Release();
            }

            _resourceLimiter.ReleaseStoreSlot();
        }
    }

    public async Task OnCStoreRequestExceptionAsync(string tempFileName, Exception e)
    {
        LogCStoreParseFailed(Logger, _correlationId, e, tempFileName);

        if (string.IsNullOrWhiteSpace(tempFileName) || !File.Exists(tempFileName))
        {
            return;
        }

        try
        {
            await _spoolStorage.QuarantineAsync(tempFileName, "C_STORE_PARSE_FAILED", CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogQuarantineFailed(Logger, _correlationId, exception, tempFileName);
        }
    }

    private string? ResolveCallerAe(DicomFile file)
        => Association?.CallingAE
            ?? _callingAe
            ?? (Association is null ? file.FileMetaInfo?.SourceApplicationEntityTitle : null);

    private static string? TryResolveSopInstanceUid(DicomFile? file)
    {
        if (file?.Dataset is null)
        {
            return null;
        }

        try
        {
            var uid = file.Dataset.GetSingleValueOrDefault(DicomTag.SOPInstanceUID, string.Empty);
            return string.IsNullOrWhiteSpace(uid) ? null : uid;
        }
        catch (Exception exception) when (exception is DicomDataException or DicomValidationException or InvalidOperationException)
        {
            return null;
        }
    }

    private async Task TryWriteStorageRejectionEventAsync(
        string? reasonCode,
        string? reasonMessage,
        string? sopInstanceUid,
        long reservedBytes)
    {
        if (_storageEventWriter is null || string.IsNullOrWhiteSpace(reasonCode))
        {
            return;
        }

        try
        {
            await _storageEventWriter.WriteAsync(
                new StorageProtectionEventEntry(
                    VolumeId: null,
                    StorageProtectionEventType.CapacityRejected,
                    FromStatus: null,
                    ToStatus: null,
                    reasonCode,
                    reasonMessage,
                    CapacityBytes: 0,
                    FreeBytes: 0,
                    reservedBytes,
                    ThresholdPercent: null,
                    ThresholdBytes: null,
                    sopInstanceUid,
                    DateTimeOffset.UtcNow),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogStorageRejectionEventWriteFailed(Logger, _correlationId, reasonCode, exception);
        }
    }

    private async Task<bool> TryAuditPermissiveParsingAsync(string? callingAe, string resource, string description)
    {
        if (_auditEventWriter is null)
        {
            return false;
        }

        try
        {
            await _auditEventWriter.WriteAsync(
                new AuditEntry(
                    string.IsNullOrWhiteSpace(callingAe) ? "UNKNOWN" : callingAe.Trim(),
                    DicomCompatibilityPolicy.PermissiveParsingAuditAction,
                    resource,
                    DateTimeOffset.UtcNow,
                    Core.Domain.AuditOutcome.Success),
                CancellationToken.None).ConfigureAwait(false);
            LogPermissiveAuditWritten(Logger, _correlationId, callingAe, resource, description);
            return true;
        }
        catch (Exception exception)
        {
            LogPermissiveAuditWriteFailed(Logger, _correlationId, callingAe, resource, exception);
            return false;
        }
    }

    private static DicomCStoreResponse Failure(DicomCStoreRequest request, DicomStatus status, string errorComment)
        => new(request, new DicomStatus(status, DicomStatusMapper.TruncateErrorComment(errorComment)));

    private static DicomStatus MapFailureStatus(CStoreFailureKind failureKind)
        => DicomStatusMapper.MapFailureKind(failureKind);

    internal static DicomStatus MapObjectValidationStatus(string errorCode)
        => errorCode switch
        {
            DicomObjectValidator.UnsupportedSopClassErrorCode => DicomStatus.SOPClassNotSupported,
            DicomObjectValidator.UnsupportedTransferSyntaxErrorCode => DicomStatus.StorageCannotUnderstand,
            DicomIngestionValidator.MaxObjectSizeExceededErrorCode => DicomStatus.StorageStorageOutOfResources,
            _ => DicomStatus.ProcessingFailure,
        };

    private static void TryDeleteTempFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of a rejected temp file.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of a rejected temp file.
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Rejected association CorrelationId={CorrelationId} CallingAE={CallingAe} CalledAE={CalledAe}: expected CalledAE={ExpectedAe}")]
    private static partial void LogAssociationRejectedCalledAe(ILogger logger, string correlationId, string? callingAe, string? calledAe, string expectedAe);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Rejected association CorrelationId={CorrelationId} CallingAE={CallingAe}: no supported presentation context was proposed")]
    private static partial void LogAssociationRejectedNoContext(ILogger logger, string correlationId, string? callingAe);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Accepted association CorrelationId={CorrelationId} CallingAE={CallingAe} CalledAE={CalledAe} AcceptedContexts={AcceptedContexts} RejectedContexts={RejectedContexts}")]
    private static partial void LogAssociationAccepted(
        ILogger logger,
        string correlationId,
        string? callingAe,
        string? calledAe,
        int acceptedContexts,
        int rejectedContexts);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Rejected C-STORE request CorrelationId={CorrelationId} ErrorCode={ErrorCode} ErrorMessage={ErrorMessage}: storage capacity admission denied")]
    private static partial void LogStorageAdmissionRejected(ILogger logger, string correlationId, string? errorCode, string? errorMessage);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to write storage rejection event CorrelationId={CorrelationId} ReasonCode={ReasonCode}")]
    private static partial void LogStorageRejectionEventWriteFailed(ILogger logger, string correlationId, string? reasonCode, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Rejected C-STORE request CorrelationId={CorrelationId}: concurrent store limit {MaxConcurrentStores} reached")]
    private static partial void LogConcurrentStoreLimitReached(ILogger logger, string correlationId, int maxConcurrentStores);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Received DICOM abort CorrelationId={CorrelationId} from {Source} with reason {Reason}")]
    private static partial void LogAbortReceived(ILogger logger, string correlationId, DicomAbortSource source, DicomAbortReason reason);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "DICOM connection closed with an error CorrelationId={CorrelationId}")]
    private static partial void LogConnectionClosedWithError(ILogger logger, string correlationId, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Received C-ECHO request CorrelationId={CorrelationId}")]
    private static partial void LogCEchoReceived(ILogger logger, string correlationId);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "C-STORE accepted CorrelationId={CorrelationId} SopInstanceUid={SopInstanceUid} SizeBytes={SizeBytes} Jobs={JobCount}")]
    private static partial void LogCStoreAccepted(ILogger logger, string correlationId, string sopInstanceUid, long sizeBytes, int jobCount);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "C-STORE rejected CorrelationId={CorrelationId} SopInstanceUid={SopInstanceUid} FailureKind={FailureKind} ErrorCode={ErrorCode} ErrorMessage={ErrorMessage}")]
    private static partial void LogCStoreRejected(
        ILogger logger,
        string correlationId,
        string sopInstanceUid,
        Core.Contracts.CStoreFailureKind failureKind,
        string? errorCode,
        string? errorMessage);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "C-STORE request failed with an unexpected error CorrelationId={CorrelationId}")]
    private static partial void LogCStoreUnexpectedError(ILogger logger, string correlationId, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Failed to parse a received C-STORE dataset CorrelationId={CorrelationId} TempFile={TempFile}")]
    private static partial void LogCStoreParseFailed(ILogger logger, string correlationId, Exception exception, string? tempFile);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to quarantine unparsable C-STORE temp file CorrelationId={CorrelationId} TempFile={TempFile}")]
    private static partial void LogQuarantineFailed(ILogger logger, string correlationId, Exception exception, string tempFile);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Permissive parsing mode accepted CorrelationId={CorrelationId} CallingAE={CallingAe}")]
    private static partial void LogPermissiveParsingAccepted(ILogger logger, string correlationId, string? callingAe);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Permissive parsing mode could not be audited CorrelationId={CorrelationId} CallingAE={CallingAe}")]
    private static partial void LogPermissiveAuditFailed(ILogger logger, string correlationId, string? callingAe);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Recorded permissive parsing audit event CorrelationId={CorrelationId} CallingAE={CallingAe} Resource={Resource} Description={Description}")]
    private static partial void LogPermissiveAuditWritten(ILogger logger, string correlationId, string? callingAe, string resource, string description);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Failed to record permissive parsing audit event CorrelationId={CorrelationId} CallingAE={CallingAe} Resource={Resource}")]
    private static partial void LogPermissiveAuditWriteFailed(ILogger logger, string correlationId, string? callingAe, string resource, Exception exception);
}
