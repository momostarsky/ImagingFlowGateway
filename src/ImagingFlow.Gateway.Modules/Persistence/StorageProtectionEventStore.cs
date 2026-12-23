using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Queries storage protection events with time/type filters and a bounded page size.
/// </summary>
public sealed class StorageProtectionEventStore : IStorageProtectionEventQueryStore, IStorageCriticalStateReader
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public StorageProtectionEventStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<StorageProtectionEventQueryResult> QueryAsync(
        StorageProtectionEventQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Limit is < 1 or > StorageEventQueryLimits.MaxLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(query),
                query.Limit,
                $"Limit must be between 1 and {StorageEventQueryLimits.MaxLimit}.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(query.Offset);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var events = context.StorageProtectionEvents.AsNoTracking().AsQueryable();
        if (query.From.HasValue)
        {
            var from = query.From.Value;
            events = events.Where(item => item.OccurredAt >= from);
        }

        if (query.To.HasValue)
        {
            var to = query.To.Value;
            events = events.Where(item => item.OccurredAt <= to);
        }

        if (query.EventType.HasValue)
        {
            var eventType = query.EventType.Value;
            events = events.Where(item => item.EventType == eventType);
        }

        var totalCount = await events.CountAsync(cancellationToken).ConfigureAwait(false);
        var ordered = (query.SortField, query.SortDescending) switch
        {
            (StorageProtectionEventSortField.Id, true) => events
                .OrderByDescending(item => item.Id)
                .ThenByDescending(item => item.OccurredAt),
            (StorageProtectionEventSortField.Id, false) => events
                .OrderBy(item => item.Id)
                .ThenBy(item => item.OccurredAt),
            (StorageProtectionEventSortField.EventType, true) => events
                .OrderByDescending(item => item.EventType)
                .ThenByDescending(item => item.Id),
            (StorageProtectionEventSortField.EventType, false) => events
                .OrderBy(item => item.EventType)
                .ThenBy(item => item.Id),
            (_, true) => events
                .OrderByDescending(item => item.OccurredAt)
                .ThenByDescending(item => item.Id),
            _ => events
                .OrderBy(item => item.OccurredAt)
                .ThenBy(item => item.Id),
        };
        var rows = await ordered
            .Skip(query.Offset)
            .Take(query.Limit)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        return new StorageProtectionEventQueryResult(rows.Select(ToEntry).ToArray(), totalCount);
    }

    public async Task<StorageProtectionEventEntry?> GetLatestRejectionAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await context.StorageProtectionEvents
            .AsNoTracking()
            .Where(item => item.EventType == StorageProtectionEventType.CapacityRejected
                || item.EventType == StorageProtectionEventType.ReceiveAborted)
            .OrderByDescending(item => item.OccurredAt)
            .ThenByDescending(item => item.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : ToEntry(row);
    }

    public async Task<StorageProtectionEventEntry?> GetLatestStateChangedAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await context.StorageProtectionEvents
            .AsNoTracking()
            .Where(item => item.EventType == StorageProtectionEventType.StateChanged)
            .OrderByDescending(item => item.OccurredAt)
            .ThenByDescending(item => item.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : ToEntry(row);
    }

    private static StorageProtectionEventEntry ToEntry(StorageProtectionEvent item)
        => new(
            item.VolumeId,
            item.EventType,
            item.FromStatus,
            item.ToStatus,
            item.ReasonCode,
            item.ReasonMessage,
            item.CapacityBytes,
            item.FreeBytes,
            item.ReservedBytes,
            item.ThresholdPercent,
            item.ThresholdBytes,
            item.SopInstanceUid,
            item.OccurredAt,
            item.Id);
}
