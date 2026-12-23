using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Reads enabled routing rules and destination nodes from PostgreSQL and manages routing rule registrations.
/// </summary>
public sealed class RouteRuleStore : IRouteRuleStore, IRouteRuleRepository
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public RouteRuleStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<IReadOnlyList<RouteRuleData>> GetEnabledRulesAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await context.RouteRules
            .AsNoTracking()
            .Where(rule => rule.Enabled)
            .OrderBy(rule => rule.Priority)
            .ThenBy(rule => rule.Id)
            .Select(rule => new RouteRuleData(rule.Id, rule.Priority, rule.Conditions, rule.DestinationIds, rule.Enabled))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DicomNodeData>> GetEnabledNodesAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await context.DicomNodes
            .AsNoTracking()
            .Where(node => node.Enabled)
            .Select(node => new DicomNodeData(node.Id, node.Name, node.AeTitle, node.Host, node.Port, node.Enabled, node.UseTls))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RouteRuleDetails>> ListAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await context.RouteRules
            .AsNoTracking()
            .OrderBy(rule => rule.Priority)
            .ThenBy(rule => rule.Id)
            .Select(rule => ToDetails(rule))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<RouteRuleDetails?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var rule = await context.RouteRules
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken)
            .ConfigureAwait(false);

        return rule is null ? null : ToDetails(rule);
    }

    public async Task<RouteRuleDetails?> FindByPriorityAsync(int priority, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var rule = await context.RouteRules
            .AsNoTracking()
            .Where(candidate => candidate.Priority == priority)
            .OrderBy(candidate => candidate.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return rule is null ? null : ToDetails(rule);
    }

    public async Task<RouteRuleDetails> AddAsync(RouteRuleDetails rule, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rule);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = new RouteRule
        {
            Id = rule.Id,
            Priority = rule.Priority,
            Conditions = rule.Conditions,
            DestinationIds = rule.DestinationIds,
            Enabled = rule.Enabled,
        };

        context.RouteRules.Add(entity);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return ToDetails(entity);
    }

    public async Task<RouteRuleDetails?> UpdateAsync(RouteRuleDetails rule, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rule);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.RouteRules
            .SingleOrDefaultAsync(candidate => candidate.Id == rule.Id, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        entity.Priority = rule.Priority;
        entity.Conditions = rule.Conditions;
        entity.DestinationIds = rule.DestinationIds;
        entity.Enabled = rule.Enabled;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return ToDetails(entity);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.RouteRules
            .SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return false;
        }

        context.RouteRules.Remove(entity);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static RouteRuleDetails ToDetails(RouteRule rule)
        => new(rule.Id, rule.Priority, rule.Conditions, rule.DestinationIds, rule.Enabled);
}
