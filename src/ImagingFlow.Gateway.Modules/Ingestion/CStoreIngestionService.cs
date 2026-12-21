using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Ingestion;

/// <summary>
/// Orchestrates validation, durable spool write, routing, and persistence for a received C-STORE object.
/// Never reports success unless the object and its routing jobs are committed.
/// </summary>
public sealed class CStoreIngestionService : ICStoreIngestionService
{
    private readonly ISpoolStorage _spoolStorage;
    private readonly IRoutingEngine _routingEngine;
    private readonly ICStorePersistence _persistence;

    public CStoreIngestionService(
        ISpoolStorage spoolStorage,
        IRoutingEngine routingEngine,
        ICStorePersistence persistence)
    {
        _spoolStorage = spoolStorage ?? throw new ArgumentNullException(nameof(spoolStorage));
        _routingEngine = routingEngine ?? throw new ArgumentNullException(nameof(routingEngine));
        _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
    }

    public async Task<CStoreIngestionResult> IngestAsync(
        CStoreIngestionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var validationError = Validate(request);
        if (validationError is not null)
        {
            await QuarantineAsync(request.TempFilePath, validationError, cancellationToken).ConfigureAwait(false);
            return CStoreIngestionResult.Failed(CStoreFailureKind.Validation, "VALIDATION_FAILED", validationError);
        }

        var objectId = Guid.NewGuid();
        SpoolWriteResult spoolResult;
        try
        {
            spoolResult = await _spoolStorage
                .WriteAsync(request.TempFilePath, objectId, request.Metadata.SopInstanceUid, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await QuarantineAsync(request.TempFilePath, exception.Message, cancellationToken).ConfigureAwait(false);
            return CStoreIngestionResult.Failed(CStoreFailureKind.Storage, "SPOOL_WRITE_FAILED", exception.Message);
        }

        RoutingDecision decision;
        try
        {
            decision = await _routingEngine.RouteAsync(request.Metadata, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await QuarantineAsync(spoolResult.FullPath, exception.Message, cancellationToken).ConfigureAwait(false);
            return CStoreIngestionResult.Failed(CStoreFailureKind.Routing, "ROUTING_FAILED", exception.Message);
        }

        if (!decision.Matched || decision.DestinationIds.Length == 0)
        {
            await QuarantineAsync(spoolResult.FullPath, decision.Reason ?? "NO_ROUTE", cancellationToken).ConfigureAwait(false);
            return CStoreIngestionResult.Failed(
                CStoreFailureKind.Routing,
                "NO_ROUTE",
                decision.Reason ?? "No routing rule matched the received object.");
        }

        var persisted = await _persistence.PersistAsync(
            new PersistedObjectData(
                objectId,
                request.Metadata,
                spoolResult.RelativePath,
                spoolResult.SizeBytes,
                spoolResult.Sha256,
                decision.DestinationIds,
                decision.RuleId),
            cancellationToken).ConfigureAwait(false);

        if (!persisted.Success)
        {
            await QuarantineAsync(spoolResult.FullPath, persisted.ErrorMessage ?? "PERSISTENCE_FAILED", cancellationToken)
                .ConfigureAwait(false);
            return CStoreIngestionResult.Failed(
                CStoreFailureKind.Persistence,
                persisted.ErrorCode ?? "PERSISTENCE_FAILED",
                persisted.ErrorMessage ?? "Failed to persist the received object.");
        }

        return CStoreIngestionResult.Succeeded(persisted.ObjectId ?? objectId, persisted.JobCount);
    }

    private static string? Validate(CStoreIngestionRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.TempFilePath))
        {
            return "Temp file path is required.";
        }

        if (request.SizeBytes <= 0)
        {
            return "Object size must be greater than zero.";
        }

        if (string.IsNullOrWhiteSpace(request.Sha256))
        {
            return "SHA-256 checksum is required.";
        }

        if (!DicomUidRules.IsValid(request.Metadata.SopInstanceUid))
        {
            return $"Invalid SOP Instance UID: '{request.Metadata.SopInstanceUid}'.";
        }

        if (!DicomUidRules.IsValid(request.Metadata.SopClassUid))
        {
            return $"Invalid SOP Class UID: '{request.Metadata.SopClassUid}'.";
        }

        if (!DicomUidRules.IsValid(request.Metadata.StudyInstanceUid))
        {
            return $"Invalid Study Instance UID: '{request.Metadata.StudyInstanceUid}'.";
        }

        if (!DicomUidRules.IsValid(request.Metadata.SeriesInstanceUid))
        {
            return $"Invalid Series Instance UID: '{request.Metadata.SeriesInstanceUid}'.";
        }

        if (!DicomUidRules.IsValid(request.Metadata.TransferSyntaxUid))
        {
            return $"Invalid Transfer Syntax UID: '{request.Metadata.TransferSyntaxUid}'.";
        }

        return null;
    }

    private async Task QuarantineAsync(string path, string reason, CancellationToken cancellationToken)
    {
        try
        {
            await _spoolStorage.QuarantineAsync(path, reason, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Quarantine is best-effort; the original failure is reported to the caller.
        }
    }
}
