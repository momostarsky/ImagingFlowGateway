using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Reads the known spool object paths from the storage_object table for startup orphan detection
/// and marks indexed objects whose files disappeared as missing.
/// </summary>
public sealed class SpoolObjectIndex : ISpoolObjectIndex, ISpoolConsistencyStore
{
    public const string MissingObjectReasonCode = "MISSING_OBJECT_FILE";

    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public SpoolObjectIndex(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<IReadOnlyList<string>> GetKnownObjectPathsAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.StorageObjects
            .AsNoTracking()
            .Where(item => item.LocalStorageStatus != LocalStorageStatus.Deleted)
            .Select(item => item.LocalPath)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SpoolMissingObjectResult>> MarkMissingAsync(
        IReadOnlyList<string> relativePaths,
        DateTimeOffset detectedAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(relativePaths);

        if (relativePaths.Count == 0)
        {
            return [];
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await (
            from storage in context.StorageObjects
            where relativePaths.Contains(storage.LocalPath)
                && storage.LocalStorageStatus == LocalStorageStatus.Persisted
            join dicom in context.DicomObjects on storage.ObjectId equals dicom.Id
            select new { Storage = storage, dicom.SopInstanceUid }).ToListAsync(cancellationToken).ConfigureAwait(false);

        if (rows.Count == 0)
        {
            return [];
        }

        var results = new List<SpoolMissingObjectResult>(rows.Count);
        foreach (var row in rows)
        {
            row.Storage.LocalStorageStatus = LocalStorageStatus.Missing;
            context.StorageProtectionEvents.Add(new StorageProtectionEvent
            {
                Id = Guid.NewGuid(),
                VolumeId = null,
                EventType = StorageProtectionEventType.StartupConsistency,
                FromStatus = null,
                ToStatus = null,
                ReasonCode = MissingObjectReasonCode,
                ReasonMessage = StorageProtectionEventWriter.Truncate(
                    $"Indexed object file is missing at startup: {row.Storage.LocalPath}",
                    StorageProtectionEventWriter.MaxReasonMessageLength),
                CapacityBytes = 0,
                FreeBytes = 0,
                ReservedBytes = 0,
                ThresholdPercent = null,
                ThresholdBytes = null,
                SopInstanceUid = row.SopInstanceUid,
                OccurredAt = detectedAt,
            });
            results.Add(new SpoolMissingObjectResult(row.Storage.ObjectId, row.SopInstanceUid));
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return results;
    }
}
