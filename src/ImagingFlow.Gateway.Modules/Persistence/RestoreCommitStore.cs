using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// 恢复提交：原子更新 storage_object 状态并按配置重建 transfer_job，写入审计与告警。
/// </summary>
public sealed class RestoreCommitStore : IRestoreCommitStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;
    private readonly StorageOptions _storageOptions;
    private readonly IRoutingEngine _routingEngine;

    public RestoreCommitStore(
        IDbContextFactory<GatewayDbContext> contextFactory,
        StorageOptions storageOptions,
        IRoutingEngine routingEngine)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _storageOptions = storageOptions ?? throw new ArgumentNullException(nameof(storageOptions));
        _routingEngine = routingEngine ?? throw new ArgumentNullException(nameof(routingEngine));
    }

    private StorageArchiveOptions ArchiveOptions => _storageOptions.Archive;

    public async Task<RestoreObjectState?> GetObjectStateAsync(Guid objectId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await (
                from dicom in context.DicomObjects.AsNoTracking()
                join storage in context.StorageObjects.AsNoTracking() on dicom.Id equals storage.ObjectId
                where dicom.Id == objectId
                select new { dicom, storage })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        return new RestoreObjectState(
            row.dicom.Id,
            row.dicom.SopInstanceUid,
            row.dicom.FilePath,
            row.storage.LocalStorageStatus,
            row.storage.ArchiveStatus,
            row.storage.LocalSize,
            row.storage.ChecksumValue);
    }

    public async Task<RestoreCommitResult> CommitRestoreAsync(
        RestoreCommitRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var dicom = await context.DicomObjects
                .SingleOrDefaultAsync(item => item.Id == request.ObjectId, cancellationToken)
                .ConfigureAwait(false);
            if (dicom is null)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new RestoreCommitResult(
                    RestoreCommitOutcome.ObjectMissing,
                    0,
                    ArchiveErrorCodes.RestoreObjectMissing,
                    "Object metadata was not found.");
            }

            var storage = await context.StorageObjects
                .SingleOrDefaultAsync(item => item.ObjectId == request.ObjectId, cancellationToken)
                .ConfigureAwait(false);
            if (storage is null)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new RestoreCommitResult(
                    RestoreCommitOutcome.StorageMissing,
                    0,
                    ArchiveErrorCodes.RestoreObjectMissing,
                    "Storage object was not found.");
            }

            if (storage.LocalStorageStatus == LocalStorageStatus.Persisted
                && storage.ArchiveStatus == ArchiveStatus.Restored)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new RestoreCommitResult(RestoreCommitOutcome.AlreadyRestored, 0, null, null);
            }

            storage.LocalStorageStatus = LocalStorageStatus.Persisted;
            storage.ArchiveStatus = ArchiveStatus.Restored;
            storage.LocalDeletedAt = null;

            var createdJobs = 0;
            if (ArchiveOptions.RestoreJobRoutingMode != ArchiveRestoreJobRoutingMode.None)
            {
                var existingActiveDestinations = await context.TransferJobs
                    .AsNoTracking()
                    .Where(job => job.ObjectId == request.ObjectId
                        && (job.Status == TransferJobStatus.Pending
                            || job.Status == TransferJobStatus.InProgress
                            || job.Status == TransferJobStatus.RetryWait))
                    .Select(job => job.DestinationId)
                    .ToArrayAsync(cancellationToken)
                    .ConfigureAwait(false);
                var activeDestinationSet = existingActiveDestinations.ToHashSet();

                Guid[] destinationIds = [];
                Guid? ruleId = null;
                string? snapshotHash = null;
                if (ArchiveOptions.RestoreJobRoutingMode == ArchiveRestoreJobRoutingMode.CurrentRules)
                {
                    var metadata = new CStoreMetadata(
                        dicom.SopInstanceUid,
                        dicom.SopClassUid,
                        dicom.StudyUid,
                        dicom.SeriesUid,
                        dicom.Modality,
                        StudyDescription: null,
                        TransferSyntaxUid: string.Empty,
                        dicom.SourceAeTitle);
                    var decision = await _routingEngine.RouteAsync(metadata, cancellationToken).ConfigureAwait(false);
                    destinationIds = decision.Matched ? decision.DestinationIds.Distinct().ToArray() : [];
                    ruleId = decision.Matched ? decision.RuleId : null;
                    snapshotHash = decision.Matched ? decision.RouteSnapshotHash : null;
                    dicom.RoutingStatus = decision.Matched ? RoutingStatus.Routed : RoutingStatus.NoRoute;
                    dicom.RouteRuleId = ruleId;
                }
                else
                {
                    var previous = await context.TransferJobs
                        .AsNoTracking()
                        .Where(job => job.ObjectId == request.ObjectId)
                        .OrderByDescending(job => job.CreatedAt)
                        .ThenByDescending(job => job.Id)
                        .ToArrayAsync(cancellationToken)
                        .ConfigureAwait(false);
                    destinationIds = previous.Select(job => job.DestinationId).Distinct().ToArray();
                    ruleId = previous.FirstOrDefault()?.RouteRuleId ?? dicom.RouteRuleId;
                    snapshotHash = previous.FirstOrDefault()?.RouteSnapshotHash;
                }

                foreach (var destinationId in destinationIds)
                {
                    if (activeDestinationSet.Contains(destinationId))
                    {
                        continue;
                    }

                    context.TransferJobs.Add(new TransferJob
                    {
                        Id = Guid.NewGuid(),
                        ObjectId = request.ObjectId,
                        DestinationId = destinationId,
                        Status = TransferJobStatus.Pending,
                        Attempts = 0,
                        StatusChangedAt = request.RestoredAt,
                        CreatedAt = request.RestoredAt,
                        RouteRuleId = ruleId,
                        RouteSnapshotHash = snapshotHash,
                    });
                    createdJobs++;
                }
            }

            context.AuditEvents.Add(new AuditEvent
            {
                Id = Guid.NewGuid(),
                Actor = request.Actor,
                Action = ArchiveAuditActions.Restored,
                Resource = $"storage_object:{request.ObjectId:D}",
                Timestamp = request.RestoredAt,
                Outcome = AuditOutcome.Success,
            });

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new RestoreCommitResult(RestoreCommitOutcome.Committed, createdJobs, null, null);
        }
        catch (DbUpdateException exception)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new RestoreCommitResult(
                RestoreCommitOutcome.Failed,
                0,
                ArchiveErrorCodes.RestoreCommitFailed,
                exception.Message);
        }
    }

    public async Task WriteRestoreAuditAsync(
        Guid objectId,
        string actor,
        AuditOutcome outcome,
        DateTimeOffset occurredAt,
        string? errorCode,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            Actor = actor,
            Action = outcome == AuditOutcome.Success
                ? ArchiveAuditActions.Restored
                : ArchiveAuditActions.RestoreFailed,
            Resource = string.IsNullOrEmpty(errorCode)
                ? $"storage_object:{objectId:D}"
                : $"storage_object:{objectId:D} error={errorCode}",
            Timestamp = occurredAt,
            Outcome = outcome,
        });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task WriteRestoreAlertAsync(
        Guid objectId,
        string sopInstanceUid,
        string errorCode,
        string message,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.AlertEvents.Add(new AlertEvent
        {
            Id = Guid.NewGuid(),
            AlertType = ArchiveAlertTypes.RestoreFailed,
            Severity = "warning",
            Status = "open",
            DedupKey = $"archive_restore:{objectId:D}",
            Message = $"{sopInstanceUid}: {errorCode}: {message}",
            TriggeredAt = occurredAt,
        });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
