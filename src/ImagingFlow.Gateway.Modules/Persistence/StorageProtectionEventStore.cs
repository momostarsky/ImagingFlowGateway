using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Queries storage protection events with time/type filters and a bounded page size.
/// </summary>
public sealed class StorageProtectionEventStore : IStorageProtectionEventQueryStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public StorageProtectionEventStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<IReadOnlyList<StorageProtectionEventEntry>> QueryAsync(
        StorageProtectionEventQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var limit = Math.Clamp(query.Limit, 1, StorageEventQueryLimits.MaxLimit);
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

        var rows = await events
            .OrderByDescending(item => item.OccurredAt)
            .ThenByDescending(item => item.Id)
            .Take(limit)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToEntry).ToArray();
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
