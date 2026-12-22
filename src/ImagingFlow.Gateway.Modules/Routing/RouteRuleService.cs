using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Routing;

/// <summary>
/// Validates, normalizes, and persists routing rule registrations.
/// </summary>
public sealed class RouteRuleService : IRouteRuleService
{
    private readonly IRouteRuleRepository _repository;

    public RouteRuleService(IRouteRuleRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    public async Task<IReadOnlyList<RouteRuleDetails>> ListAsync(CancellationToken cancellationToken)
    {
        var rules = await _repository.ListAsync(cancellationToken).ConfigureAwait(false);
        return rules.Select(NormalizeConditions).ToArray();
    }

    public async Task<RouteRuleDetails?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var rule = await _repository.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return rule is null ? null : NormalizeConditions(rule);
    }

    public async Task<RouteRuleOperationResult> CreateAsync(
        RouteRuleRegistration registration,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registration);

        var errors = Validate(
            registration.Priority,
            registration.Conditions,
            registration.DestinationIds,
            out var conditions,
            out var destinations);
        if (errors.Count > 0)
        {
            return RouteRuleOperationResult.Invalid(errors);
        }

        var conflict = await _repository.FindByPriorityAsync(registration.Priority, cancellationToken).ConfigureAwait(false);
        if (conflict is not null)
        {
            return PriorityConflict(registration.Priority);
        }

        var created = await _repository.AddAsync(
            new RouteRuleDetails(
                Guid.NewGuid(),
                registration.Priority,
                conditions,
                destinations,
                registration.Enabled),
            cancellationToken).ConfigureAwait(false);

        return RouteRuleOperationResult.Succeeded(created);
    }

    public async Task<RouteRuleOperationResult> UpdateAsync(
        Guid id,
        RouteRuleUpdate update,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        var existing = await _repository.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return RouteRuleOperationResult.NotFound();
        }

        var priority = update.Priority ?? existing.Priority;
        var conditionsJson = update.Conditions ?? existing.Conditions;
        var destinationIds = update.DestinationIds ?? existing.DestinationIds;
        var enabled = update.Enabled ?? existing.Enabled;

        var errors = Validate(priority, conditionsJson, destinationIds, out var conditions, out var destinations);
        if (errors.Count > 0)
        {
            return RouteRuleOperationResult.Invalid(errors);
        }

        var conflict = await _repository.FindByPriorityAsync(priority, cancellationToken).ConfigureAwait(false);
        if (conflict is not null && conflict.Id != id)
        {
            return PriorityConflict(priority);
        }

        var updated = await _repository.UpdateAsync(
            new RouteRuleDetails(id, priority, conditions, destinations, enabled),
            cancellationToken).ConfigureAwait(false);

        return updated is null
            ? RouteRuleOperationResult.NotFound()
            : RouteRuleOperationResult.Succeeded(updated);
    }

    public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
        => _repository.DeleteAsync(id, cancellationToken);

    private static List<string> Validate(
        int priority,
        string? conditionsJson,
        Guid[]? destinationIds,
        out string conditions,
        out Guid[] destinations)
    {
        var errors = new List<string>();
        conditions = string.Empty;
        destinations = [];

        if (priority < 0)
        {
            errors.Add("Priority must be zero or greater.");
        }

        if (!RouteRuleCondition.TryValidate(conditionsJson, out var condition, out var conditionErrors))
        {
            errors.AddRange(conditionErrors);
        }
        else
        {
            conditions = condition.ToCanonicalJson();
        }

        if (destinationIds is null || destinationIds.Length == 0)
        {
            errors.Add("At least one destination node is required.");
        }
        else if (destinationIds.Contains(Guid.Empty))
        {
            errors.Add("Destination node identifiers must not be empty.");
        }
        else
        {
            destinations = destinationIds.Distinct().ToArray();
        }

        return errors;
    }

    private static RouteRuleDetails NormalizeConditions(RouteRuleDetails rule)
        => RouteRuleCondition.TryValidate(rule.Conditions, out var condition, out _)
            ? rule with { Conditions = condition.ToCanonicalJson() }
            : rule;

    private static RouteRuleOperationResult PriorityConflict(int priority)
        => RouteRuleOperationResult.Conflict(
            "ROUTE_PRIORITY_CONFLICT",
            $"A routing rule with priority {priority} already exists.");
}
