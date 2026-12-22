using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Api;

/// <summary>
/// Parses received object query parameters and maps object summaries to API responses.
/// </summary>
public static class ObjectApiMapper
{
    public const int DefaultListLimit = Pagination.DefaultPageSize;

    public static bool TryParseListQuery(
        string? routingStatus,
        string? page,
        string? pageSize,
        string? sort,
        out DicomObjectQuery? query,
        out IReadOnlyList<string> errors)
    {
        var validationErrors = new List<string>();
        var valid = Pagination.TryParse(page, pageSize, validationErrors, out var parsedPage, out var parsedPageSize);
        var parsedStatus = ParseRoutingStatus(routingStatus, validationErrors);

        if (!Pagination.TryParseSort(
            sort,
            DicomObjectSortField.ReceivedAt,
            defaultDescending: true,
            out var sortField,
            out var sortDescending,
            out var sortError))
        {
            validationErrors.Add(sortError!);
        }

        if (validationErrors.Count > 0)
        {
            valid = false;
        }

        if (!valid)
        {
            query = null;
            errors = validationErrors;
            return false;
        }

        query = new DicomObjectQuery(
            parsedStatus,
            parsedPageSize,
            (parsedPage - 1) * parsedPageSize,
            sortField,
            sortDescending);
        errors = [];
        return true;
    }

    public static PagedResponse<ObjectSummaryResponse> ToPagedResponse(
        DicomObjectQueryResult result,
        DicomObjectQuery query)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(query);

        return ApiResults.PagedFromOffset(
            result.Items.Select(ToSummaryResponse).ToArray(),
            query.Limit,
            query.Offset,
            result.Total);
    }

    public static ObjectSummaryResponse ToSummaryResponse(DicomObjectSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        return new ObjectSummaryResponse(
            summary.Id,
            summary.SopInstanceUid,
            summary.SopClassUid,
            summary.StudyUid,
            summary.SeriesUid,
            summary.Modality,
            summary.SizeBytes,
            summary.Sha256,
            summary.SourceAeTitle,
            summary.ReceivedAt,
            summary.RoutingStatus.ToString(),
            summary.RouteRuleId,
            summary.LocalStorageStatus?.ToString(),
            summary.ArchiveStatus?.ToString(),
            summary.JobCount);
    }

    private static RoutingStatus? ParseRoutingStatus(string? value, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (Enum.GetValues<RoutingStatus>()
            .Any(status => string.Equals(status.ToString(), trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return Enum.Parse<RoutingStatus>(trimmed, ignoreCase: true);
        }

        errors.Add($"routingStatus must be one of: {string.Join(", ", Enum.GetNames<RoutingStatus>())}.");
        return null;
    }
}
