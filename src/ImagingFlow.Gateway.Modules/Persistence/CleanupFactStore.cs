using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Loads retention-relevant facts from storage_object, dicom_object, transfer_job, and archive_copy.
/// </summary>
public sealed class CleanupFactStore : ICleanupFactProvider
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public CleanupFactStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<IReadOnlyList<CleanupObjectFacts>> GetFactsAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var storageObjects = await context.StorageObjects
            .AsNoTracking()
            .OrderBy(item => item.ObjectId)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var uidByObjectId = await context.DicomObjects
            .AsNoTracking()
            .Select(item => new { item.Id, item.SopInstanceUid })
            .ToDictionaryAsync(item => item.Id, item => item.SopInstanceUid, cancellationToken)
            .ConfigureAwait(false);
        var transferStatuses = await context.TransferJobs
            .AsNoTracking()
            .Select(item => new { item.ObjectId, item.Status })
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var verifiedArchiveObjectIds = await context.ArchiveCopies
            .AsNoTracking()
            .Where(copy => copy.Status == ArchiveCopyStatus.Verified && copy.VerifiedAt != null)
            .Select(copy => copy.ObjectId)
            .Distinct()
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);

        var statusLookup = transferStatuses
            .GroupBy(item => item.ObjectId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<TransferJobStatus>)group.Select(item => item.Status).ToArray());
        var verifiedArchiveSet = verifiedArchiveObjectIds.ToHashSet();

        return storageObjects
            .Select(storage =>
            {
                var archivedOnStorage = storage.ArchiveStatus is ArchiveStatus.Archived or ArchiveStatus.Verified
                    && storage.ArchiveVerifiedAt.HasValue;
                return new CleanupObjectFacts(
                    storage.ObjectId,
                    uidByObjectId.GetValueOrDefault(storage.ObjectId),
                    storage.LocalSize,
                    storage.LocalStorageStatus,
                    storage.LocalCreatedAt,
                    statusLookup.GetValueOrDefault(storage.ObjectId) ?? [],
                    archivedOnStorage || verifiedArchiveSet.Contains(storage.ObjectId));
            })
            .ToArray();
    }
}
