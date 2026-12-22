using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>
/// Request payload for creating a routing rule.
/// </summary>
public sealed record RouteRuleRegistration
{
    public int Priority { get; init; }

    public string? Conditions { get; init; }

    public Guid[] DestinationIds { get; init; } = [];

    public bool Enabled { get; init; } = true;
}

/// <summary>
/// Request payload for updating an existing routing rule. Omitted fields keep their current values.
/// </summary>
public sealed record RouteRuleUpdate
{
    public int? Priority { get; init; }

    public string? Conditions { get; init; }

    public Guid[]? DestinationIds { get; init; }

    public bool? Enabled { get; init; }
}

/// <summary>
/// Persisted routing rule representation returned by the routing rule service.
/// </summary>
public sealed record RouteRuleDetails(
    Guid Id,
    int Priority,
    string Conditions,
    Guid[] DestinationIds,
    bool Enabled);

public enum RouteRuleOperationStatus
{
    Success,
    ValidationFailed,
    NotFound,
    Conflict,
}

public sealed record RouteRuleOperationResult(
    RouteRuleOperationStatus Status,
    RouteRuleDetails? Rule,
    string? ErrorCode,
    string? ErrorMessage,
    IReadOnlyList<string> Errors)
{
    public bool Success => Status == RouteRuleOperationStatus.Success;

    public static RouteRuleOperationResult Succeeded(RouteRuleDetails rule)
        => new(RouteRuleOperationStatus.Success, rule, null, null, []);

    public static RouteRuleOperationResult Invalid(IReadOnlyList<string> errors)
        => new(
            RouteRuleOperationStatus.ValidationFailed,
            null,
            "VALIDATION_FAILED",
            "Route rule configuration is invalid.",
            errors);

    public static RouteRuleOperationResult NotFound()
        => new(
            RouteRuleOperationStatus.NotFound,
            null,
            "ROUTE_NOT_FOUND",
            "The route rule was not found.",
            []);

    public static RouteRuleOperationResult Conflict(string errorCode, string errorMessage)
        => new(RouteRuleOperationStatus.Conflict, null, errorCode, errorMessage, []);
}

/// <summary>
/// Validated routing rule management service used by the API.
/// </summary>
public interface IRouteRuleService
{
    Task<IReadOnlyList<RouteRuleDetails>> ListAsync(CancellationToken cancellationToken);

    Task<RouteRuleDetails?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<RouteRuleOperationResult> CreateAsync(
        RouteRuleRegistration registration,
        CancellationToken cancellationToken);

    Task<RouteRuleOperationResult> UpdateAsync(
        Guid id,
        RouteRuleUpdate update,
        CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>
/// Persistence contract for routing rule CRUD operations.
/// </summary>
public interface IRouteRuleRepository
{
    Task<IReadOnlyList<RouteRuleDetails>> ListAsync(CancellationToken cancellationToken);

    Task<RouteRuleDetails?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<RouteRuleDetails?> FindByPriorityAsync(int priority, CancellationToken cancellationToken);

    Task<RouteRuleDetails> AddAsync(RouteRuleDetails rule, CancellationToken cancellationToken);

    Task<RouteRuleDetails?> UpdateAsync(RouteRuleDetails rule, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
}
