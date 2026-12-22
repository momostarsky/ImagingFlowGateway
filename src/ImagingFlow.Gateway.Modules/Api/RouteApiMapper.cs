using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Api;

/// <summary>
/// Maps routing rule API payloads to Core contracts and back.
/// </summary>
public static class RouteApiMapper
{
    public static bool TryMapCreate(
        RouteWriteRequest? request,
        out RouteRuleRegistration? registration,
        out IReadOnlyList<string> errors)
    {
        registration = null;

        if (request is null)
        {
            errors = ["Request body is required."];
            return false;
        }

        var validationErrors = new List<string>();
        if (request.Priority is null)
        {
            validationErrors.Add("priority is required.");
        }

        if (request.Conditions is null)
        {
            validationErrors.Add("conditions is required.");
        }

        if (request.DestinationIds is null)
        {
            validationErrors.Add("destinationIds is required.");
        }

        if (validationErrors.Count > 0)
        {
            errors = validationErrors;
            return false;
        }

        registration = new RouteRuleRegistration
        {
            Priority = request.Priority!.Value,
            Conditions = request.Conditions,
            DestinationIds = request.DestinationIds!,
            Enabled = request.Enabled ?? true,
        };
        errors = [];
        return true;
    }

    public static bool TryMapUpdate(
        RouteWriteRequest? request,
        out RouteRuleUpdate? update,
        out IReadOnlyList<string> errors)
    {
        update = null;

        if (request is null)
        {
            errors = ["Request body is required."];
            return false;
        }

        update = new RouteRuleUpdate
        {
            Priority = request.Priority,
            Conditions = request.Conditions,
            DestinationIds = request.DestinationIds,
            Enabled = request.Enabled,
        };
        errors = [];
        return true;
    }

    public static RouteResponse ToResponse(RouteRuleDetails rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return new RouteResponse(
            rule.Id,
            rule.Priority,
            rule.Conditions,
            rule.DestinationIds,
            rule.Enabled);
    }

    public static ApiErrorResponse ToError(RouteRuleOperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return new ApiErrorResponse(
            result.ErrorCode ?? RouteApiErrorCodes.OperationFailed,
            result.ErrorMessage ?? "The route rule operation failed.",
            result.Errors);
    }
}
