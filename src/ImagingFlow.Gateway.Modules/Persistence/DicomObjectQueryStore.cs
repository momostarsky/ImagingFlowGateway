using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Queries persisted DICOM objects together with storage and routing status.
/// </summary>
public sealed class DicomObjectQueryStore : IDicomObjectQueryService
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public DicomObjectQueryStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<DicomObjectQueryResult> QueryAsync(DicomObjectQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Limit is < 1 or > DicomObjectQueryLimits.MaxListLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(query),
                query.Limit,
                $"Limit must be between 1 and {DicomObjectQueryLimits.MaxListLimit}.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(query.Offset);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var filtered = context.DicomObjects.AsNoTracking().AsQueryable();
        if (query.RoutingStatus is not null)
        {
            filtered = filtered.Where(item => item.RoutingStatus == query.RoutingStatus.Value);
        }

        var totalCount = await filtered.CountAsync(cancellationToken).ConfigureAwait(false);
        var ordered = (query.SortField, query.SortDescending) switch
        {
            (DicomObjectSortField.Id, true) => filtered
                .OrderByDescending(item => item.Id)
                .ThenByDescending(item => item.ReceivedAt),
            (DicomObjectSortField.Id, false) => filtered
                .OrderBy(item => item.Id)
                .ThenBy(item => item.ReceivedAt),
            (DicomObjectSortField.SizeBytes, true) => filtered
                .OrderByDescending(item => item.Size)
                .ThenByDescending(item => item.Id),
            (DicomObjectSortField.SizeBytes, false) => filtered
                .OrderBy(item => item.Size)
                .ThenBy(item => item.Id),
            (_, true) => filtered
                .OrderByDescending(item => item.ReceivedAt)
                .ThenByDescending(item => item.Id),
            _ => filtered
                .OrderBy(item => item.ReceivedAt)
                .ThenBy(item => item.Id),
        };
        var objects = await ordered
            .Skip(query.Offset)
            .Take(query.Limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var items = await BuildSummariesAsync(context, objects, cancellationToken).ConfigureAwait(false);
        return new DicomObjectQueryResult(items, totalCount);
    }

    public async Task<DicomObjectSummary?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await context.DicomObjects
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (item is null)
        {
            return null;
        }

        var summaries = await BuildSummariesAsync(context, [item], cancellationToken).ConfigureAwait(false);
        return summaries.Single();
    }

    private static async Task<IReadOnlyList<DicomObjectSummary>> BuildSummariesAsync(
        GatewayDbContext context,
        List<DicomObject> objects,
        CancellationToken cancellationToken)
    {
        if (objects.Count == 0)
        {
            return [];
        }

        var objectIds = objects.Select(item => item.Id).ToList();
        var storageObjects = await context.StorageObjects
            .AsNoTracking()
            .Where(storage => objectIds.Contains(storage.ObjectId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var storageByObject = new Dictionary<Guid, StorageObject>();
        foreach (var storage in storageObjects)
        {
            storageByObject.TryAdd(storage.ObjectId, storage);
        }

        var jobCounts = await context.TransferJobs
            .AsNoTracking()
            .Where(job => objectIds.Contains(job.ObjectId))
            .GroupBy(job => job.ObjectId)
            .Select(group => new { ObjectId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(entry => entry.ObjectId, entry => entry.Count, cancellationToken)
            .ConfigureAwait(false);

        return objects
            .Select(item =>
            {
                storageByObject.TryGetValue(item.Id, out var storage);
                jobCounts.TryGetValue(item.Id, out var jobCount);
                return new DicomObjectSummary(
                    item.Id,
                    item.SopInstanceUid,
                    item.SopClassUid,
                    item.StudyUid,
                    item.SeriesUid,
                    item.Modality,
                    item.Size,
                    item.Checksum,
                    item.SourceAeTitle,
                    item.ReceivedAt,
                    item.RoutingStatus,
                    item.RouteRuleId,
                    storage?.LocalStorageStatus,
                    storage?.ArchiveStatus,
                    jobCount);
            })
            .ToList();
    }
}
