using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Routing;

/// <summary>
/// Selects destination nodes for a received object using enabled rules ordered by priority.
/// Non-default rules are evaluated first; default rules only apply when no other rule matched.
/// </summary>
public sealed class RoutingEngine : IRoutingEngine
{
    private readonly IRouteRuleStore _store;

    public RoutingEngine(IRouteRuleStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public async Task<RoutingDecision> RouteAsync(CStoreMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        var rules = await _store.GetEnabledRulesAsync(cancellationToken).ConfigureAwait(false);
        if (rules.Count == 0)
        {
            return RoutingDecision.NoRoute(CStoreErrorCodes.NoRouteRules);
        }

        var nodes = await _store.GetEnabledNodesAsync(cancellationToken).ConfigureAwait(false);
        var enabledNodeIds = nodes.Select(node => node.Id).ToHashSet();

        var orderedRules = rules
            .OrderBy(rule => rule.Priority)
            .ThenBy(rule => rule.Id)
            .ToArray();

        foreach (var rule in orderedRules)
        {
            if (!RouteRuleCondition.TryValidate(rule.Conditions, out var condition, out _)
                || condition.IsDefault)
            {
                continue;
            }

            var decision = TryMatch(rule, condition, metadata, enabledNodeIds);
            if (decision is not null)
            {
                return decision;
            }
        }

        foreach (var rule in orderedRules)
        {
            if (!RouteRuleCondition.TryValidate(rule.Conditions, out var condition, out _)
                || !condition.IsDefault)
            {
                continue;
            }

            var decision = TryMatch(rule, condition, metadata, enabledNodeIds);
            if (decision is not null)
            {
                return decision;
            }
        }

        return RoutingDecision.NoRoute(CStoreErrorCodes.NoMatchingRule);
    }

    private static RoutingDecision? TryMatch(
        RouteRuleData rule,
        RouteRuleCondition condition,
        CStoreMetadata metadata,
        HashSet<Guid> enabledNodeIds)
    {
        if (!RouteMatcher.Matches(condition, metadata))
        {
            return null;
        }

        var destinations = rule.DestinationIds
            .Where(enabledNodeIds.Contains)
            .Distinct()
            .ToArray();

        if (destinations.Length == 0)
        {
            return null;
        }

        return new RoutingDecision(
            true,
            destinations,
            rule.Id,
            null,
            condition.ComputeSnapshotHash());
    }
}
