using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Routing;

/// <summary>
/// Selects destination nodes for a received object using enabled rules ordered by priority.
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
            return RoutingDecision.NoRoute("NO_ROUTE_RULES");
        }

        var nodes = await _store.GetEnabledNodesAsync(cancellationToken).ConfigureAwait(false);
        var enabledNodeIds = nodes.Select(node => node.Id).ToHashSet();

        foreach (var rule in rules.OrderBy(rule => rule.Priority).ThenBy(rule => rule.Id))
        {
            RouteRuleCondition condition;
            try
            {
                condition = RouteRuleCondition.Parse(rule.Conditions);
            }
            catch (System.Text.Json.JsonException)
            {
                continue;
            }

            if (!RouteMatcher.Matches(condition, metadata))
            {
                continue;
            }

            var destinations = rule.DestinationIds
                .Where(enabledNodeIds.Contains)
                .Distinct()
                .ToArray();

            if (destinations.Length == 0)
            {
                continue;
            }

            return new RoutingDecision(true, destinations, rule.Id, null);
        }

        return RoutingDecision.NoRoute("NO_MATCHING_RULE");
    }
}
