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

    public static bool TryParseListQuery(
        string? page,
        string? pageSize,
        string? sort,
        out PageRequest? request,
        out RouteSortField sortField,
        out bool sortDescending,
        out IReadOnlyList<string> errors)
    {
        var validationErrors = new List<string>();
        var valid = Pagination.TryParse(page, pageSize, validationErrors, out var parsedPage, out var parsedPageSize);
        if (!Pagination.TryParseSort(
            sort,
            RouteSortField.Priority,
            defaultDescending: false,
            out sortField,
            out sortDescending,
            out var sortError))
        {
            validationErrors.Add(sortError!);
            valid = false;
        }

        request = valid ? new PageRequest(parsedPage, parsedPageSize) : null;
        errors = validationErrors;
        return valid;
    }

    public static PagedResponse<RouteResponse> ToPagedResponse(
        IReadOnlyList<RouteRuleDetails> rules,
        PageRequest request,
        RouteSortField sortField,
        bool sortDescending)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(request);

        var ordered = rules.ToArray();
        Array.Sort(ordered, CreateComparison(sortField, sortDescending));
        return Pagination.Slice(ordered, request.Page, request.PageSize, ToResponse);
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

        return ApiResults.Error(
            result.ErrorCode ?? RouteApiErrorCodes.OperationFailed,
            result.ErrorMessage ?? "The route rule operation failed.",
            result.Errors);
    }

    private static Comparison<RouteRuleDetails> CreateComparison(RouteSortField sortField, bool descending)
    {
        return (left, right) =>
        {
            var primary = sortField == RouteSortField.Id
                ? left.Id.CompareTo(right.Id)
                : left.Priority.CompareTo(right.Priority);
            var result = primary != 0 ? primary : left.Id.CompareTo(right.Id);
            return descending ? -result : result;
        };
    }
}
