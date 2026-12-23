using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Persists and queries system alerts with per-dedup-key cooldown suppression.
/// </summary>
public sealed class AlertStore : IAlertEventStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public AlertStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<AlertEventRecord?> TryWriteAsync(
        AlertEventWriteRequest request,
        TimeSpan cooldown,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (cooldown < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cooldown), cooldown, "Cooldown must not be negative.");
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (cooldown > TimeSpan.Zero)
        {
            var windowStart = request.TriggeredAt - cooldown;
            var dedupKey = request.DedupKey;
            var suppressed = await context.AlertEvents
                .AsNoTracking()
                .AnyAsync(
                    item => item.DedupKey == dedupKey && item.TriggeredAt >= windowStart,
                    cancellationToken)
                .ConfigureAwait(false);
            if (suppressed)
            {
                return null;
            }
        }

        var entity = new AlertEvent
        {
            Id = Guid.NewGuid(),
            AlertType = request.AlertType,
            DedupKey = request.DedupKey,
            Severity = request.Severity,
            Message = request.Message,
            Status = AlertStatuses.Open,
            TriggeredAt = request.TriggeredAt,
        };
        context.AlertEvents.Add(entity);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<AlertEventQueryResult> QueryAsync(
        AlertEventQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Page < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(query), query.Page, "Page must be greater than or equal to 1.");
        }

        if (query.PageSize is < 1 or > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(query), query.PageSize, "PageSize must be between 1 and 200.");
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var events = context.AlertEvents.AsNoTracking();
        var total = await events.CountAsync(cancellationToken).ConfigureAwait(false);
        var ordered = (query.SortField, query.Descending) switch
        {
            (AlertEventSortField.AlertType, true) => events
                .OrderByDescending(item => item.AlertType)
                .ThenByDescending(item => item.TriggeredAt)
                .ThenByDescending(item => item.Id),
            (AlertEventSortField.AlertType, false) => events
                .OrderBy(item => item.AlertType)
                .ThenBy(item => item.TriggeredAt)
                .ThenBy(item => item.Id),
            (AlertEventSortField.Severity, true) => events
                .OrderByDescending(item => item.Severity)
                .ThenByDescending(item => item.TriggeredAt)
                .ThenByDescending(item => item.Id),
            (AlertEventSortField.Severity, false) => events
                .OrderBy(item => item.Severity)
                .ThenBy(item => item.TriggeredAt)
                .ThenBy(item => item.Id),
            (_, true) => events
                .OrderByDescending(item => item.TriggeredAt)
                .ThenByDescending(item => item.Id),
            _ => events
                .OrderBy(item => item.TriggeredAt)
                .ThenBy(item => item.Id),
        };
        var offset = (query.Page - 1) * query.PageSize;
        var rows = await ordered
            .Skip(offset)
            .Take(query.PageSize)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        return new AlertEventQueryResult(rows.Select(ToRecord).ToArray(), total);
    }

    private static AlertEventRecord ToRecord(AlertEvent entity)
        => new(
            entity.Id,
            entity.AlertType,
            entity.DedupKey,
            entity.Severity,
            entity.Message,
            entity.Status,
            entity.TriggeredAt);
}
