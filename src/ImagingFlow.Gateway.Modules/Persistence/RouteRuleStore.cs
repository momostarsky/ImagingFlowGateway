using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Reads enabled routing rules and destination nodes from PostgreSQL.
/// </summary>
public sealed class RouteRuleStore : IRouteRuleStore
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
            .Select(node => new DicomNodeData(node.Id, node.Name, node.AeTitle, node.Host, node.Port, node.Enabled))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
