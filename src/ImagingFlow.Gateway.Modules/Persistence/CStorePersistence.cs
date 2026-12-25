using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Persists a received DICOM object, its storage record, routing jobs, and audit event in one transaction.
/// </summary>
public sealed class CStorePersistence : ICStorePersistence
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public CStorePersistence(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<PersistedObjectResult> PersistAsync(PersistedObjectData data, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var duplicate = await context.DicomObjects
            .AnyAsync(candidate => candidate.SopInstanceUid == data.Metadata.SopInstanceUid, cancellationToken)
            .ConfigureAwait(false);
        if (duplicate)
        {
            return PersistedObjectResult.Failed(
                "DUPLICATE_SOP_INSTANCE",
                $"A DICOM object with SOP Instance UID '{data.Metadata.SopInstanceUid}' already exists.");
        }

        var now = DateTimeOffset.UtcNow;
        var destinations = data.DestinationIds.Distinct().ToArray();
        var isRouted = destinations.Length > 0;
        var routeRuleId = isRouted ? data.RuleId : null;
        var dicomObject = new DicomObject
        {
            Id = data.ObjectId,
            SopInstanceUid = data.Metadata.SopInstanceUid,
            SopClassUid = data.Metadata.SopClassUid,
            StudyUid = data.Metadata.StudyInstanceUid,
            SeriesUid = data.Metadata.SeriesInstanceUid,
            Modality = data.Metadata.Modality,
            StudyDate = data.Metadata.StudyDate,
            SeriesDate = data.Metadata.SeriesDate,
            BodyPartExamined = data.Metadata.BodyPartExamined,
            FilePath = data.RelativePath,
            Size = data.SizeBytes,
            Checksum = data.Sha256,
            SourceAeTitle = data.Metadata.SourceAeTitle,
            ReceivedAt = now,
            RoutingStatus = isRouted ? RoutingStatus.Routed : RoutingStatus.NoRoute,
            RouteRuleId = routeRuleId,
        };

        var storageObject = new StorageObject
        {
            Id = Guid.NewGuid(),
            ObjectId = data.ObjectId,
            LocalPath = data.RelativePath,
            LocalSize = data.SizeBytes,
            ChecksumAlgorithm = "SHA-256",
            ChecksumValue = data.Sha256,
            LocalStorageStatus = LocalStorageStatus.Persisted,
            ArchiveStatus = ArchiveStatus.NotArchived,
            LocalCreatedAt = now,
        };

        var jobs = destinations
            .Select(destinationId => new TransferJob
            {
                Id = Guid.NewGuid(),
                ObjectId = data.ObjectId,
                DestinationId = destinationId,
                Status = TransferJobStatus.Pending,
                Attempts = 0,
                NextRetryAt = null,
                StatusChangedAt = now,
                CreatedAt = now,
                RouteRuleId = routeRuleId,
                RouteSnapshotHash = isRouted ? data.RouteSnapshotHash : null,
            })
            .ToArray();

        var audit = new AuditEvent
        {
            Id = Guid.NewGuid(),
            Actor = data.Metadata.SourceAeTitle ?? "UNKNOWN",
            Action = "C_STORE_RECEIVED",
            Resource = $"dicom_object:{data.ObjectId:D}",
            Timestamp = now,
            Outcome = AuditOutcome.Success,
        };

        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            context.DicomObjects.Add(dicomObject);
            context.StorageObjects.Add(storageObject);
            context.TransferJobs.AddRange(jobs);
            context.AuditEvents.Add(audit);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return PersistedObjectResult.Failed("PERSISTENCE_FAILED", exception.Message);
        }

        return PersistedObjectResult.Succeeded(data.ObjectId, jobs.Length);
    }
}
