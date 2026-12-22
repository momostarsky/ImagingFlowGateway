namespace ImagingFlow.Gateway.Api;

/// <summary>
/// Error codes returned by the routing rule management API.
/// </summary>
public static class RouteApiErrorCodes
{
    public const string RouteNotFound = "ROUTE_NOT_FOUND";
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string PriorityConflict = "ROUTE_PRIORITY_CONFLICT";
    public const string OperationFailed = "ROUTE_OPERATION_FAILED";
}

/// <summary>
/// Sort fields supported by the route rule list endpoint.
/// </summary>
public enum RouteSortField
{
    Priority,
    Id,
}

/// <summary>
/// JSON payload accepted by the routing rule create and update endpoints.
/// </summary>
public sealed record RouteWriteRequest(
    int? Priority,
    string? Conditions,
    Guid[]? DestinationIds,
    bool? Enabled);

/// <summary>
/// JSON representation of a routing rule returned by the API.
/// </summary>
public sealed record RouteResponse(
    Guid Id,
    int Priority,
    string Conditions,
    Guid[] DestinationIds,
    bool Enabled);
