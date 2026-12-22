using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// 提供审计事件元数据的分页、过滤与排序查询。
/// </summary>
public sealed class AuditEventQueryStore : IAuditEventQueryStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public AuditEventQueryStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<AuditEventQueryResult> QueryAsync(
        AuditEventQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Limit is < 1 or > AuditEventQueryLimits.MaxListLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(query),
                query.Limit,
                $"Limit must be between 1 and {AuditEventQueryLimits.MaxListLimit}.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(query.Offset);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var events = context.AuditEvents.AsNoTracking().AsQueryable();

        if (query.From.HasValue)
        {
            var from = query.From.Value;
            events = events.Where(item => item.Timestamp >= from);
        }

        if (query.To.HasValue)
        {
            var to = query.To.Value;
            events = events.Where(item => item.Timestamp <= to);
        }

        if (!string.IsNullOrWhiteSpace(query.Actor))
        {
            var actor = query.Actor.Trim();
            events = events.Where(item => item.Actor == actor);
        }

        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            var action = query.Action.Trim();
            events = events.Where(item => item.Action == action);
        }

        if (!string.IsNullOrWhiteSpace(query.Resource))
        {
            var resource = query.Resource.Trim();
            events = events.Where(item => item.Resource == resource);
        }

        if (query.Outcome.HasValue)
        {
            var outcome = query.Outcome.Value;
            events = events.Where(item => item.Outcome == outcome);
        }

        var totalCount = await events.CountAsync(cancellationToken).ConfigureAwait(false);
        var ordered = (query.SortField, query.SortDescending) switch
        {
            (AuditEventSortField.Id, true) => events
                .OrderByDescending(item => item.Id)
                .ThenByDescending(item => item.Timestamp),
            (AuditEventSortField.Id, false) => events
                .OrderBy(item => item.Id)
                .ThenBy(item => item.Timestamp),
            (AuditEventSortField.Actor, true) => events
                .OrderByDescending(item => item.Actor)
                .ThenByDescending(item => item.Id),
            (AuditEventSortField.Actor, false) => events
                .OrderBy(item => item.Actor)
                .ThenBy(item => item.Id),
            (AuditEventSortField.Action, true) => events
                .OrderByDescending(item => item.Action)
                .ThenByDescending(item => item.Id),
            (AuditEventSortField.Action, false) => events
                .OrderBy(item => item.Action)
                .ThenBy(item => item.Id),
            (_, true) => events
                .OrderByDescending(item => item.Timestamp)
                .ThenByDescending(item => item.Id),
            _ => events
                .OrderBy(item => item.Timestamp)
                .ThenBy(item => item.Id),
        };
        var rows = await ordered
            .Skip(query.Offset)
            .Take(query.Limit)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);

        return new AuditEventQueryResult(rows.Select(ToRecord).ToArray(), totalCount);
    }

    private static AuditEventRecord ToRecord(AuditEvent entity)
        => new(
            entity.Id,
            entity.Actor,
            entity.Action,
            entity.Resource,
            entity.Timestamp,
            entity.Outcome);
}
