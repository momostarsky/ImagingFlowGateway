using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Api;

/// <summary>
/// Parses received object query parameters and maps object summaries to API responses.
/// </summary>
public static class ObjectApiMapper
{
    public const int DefaultListLimit = 50;

    public static bool TryParseListQuery(
        string? routingStatus,
        string? limit,
        string? offset,
        out DicomObjectQuery? query,
        out IReadOnlyList<string> errors)
    {
        var parseErrors = new List<string>();
        var parsedLimit = ParseOptionalInt(limit, "limit", parseErrors);
        var parsedOffset = ParseOptionalInt(offset, "offset", parseErrors);
        if (parseErrors.Count > 0)
        {
            query = null;
            errors = parseErrors;
            return false;
        }

        return TryParseListQuery(routingStatus, parsedLimit, parsedOffset, out query, out errors);
    }

    public static bool TryParseListQuery(
        string? routingStatus,
        int? limit,
        int? offset,
        out DicomObjectQuery? query,
        out IReadOnlyList<string> errors)
    {
        query = null;
        var validationErrors = new List<string>();

        var parsedStatus = ParseRoutingStatus(routingStatus, validationErrors);
        var parsedLimit = limit ?? DefaultListLimit;
        if (parsedLimit is < 1 or > DicomObjectQueryLimits.MaxListLimit)
        {
            validationErrors.Add(
                $"limit must be between 1 and {DicomObjectQueryLimits.MaxListLimit}.");
        }

        var parsedOffset = offset ?? 0;
        if (parsedOffset < 0)
        {
            validationErrors.Add("offset must be greater than or equal to 0.");
        }

        if (validationErrors.Count > 0)
        {
            errors = validationErrors;
            return false;
        }

        query = new DicomObjectQuery(parsedStatus, parsedLimit, parsedOffset);
        errors = [];
        return true;
    }

    public static ObjectListResponse ToListResponse(DicomObjectQueryResult result, int limit, int offset)
    {
        ArgumentNullException.ThrowIfNull(result);

        return new ObjectListResponse(
            result.Items.Select(ToSummaryResponse).ToArray(),
            result.Total,
            limit,
            offset);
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

    private static int? ParseOptionalInt(string? value, string name, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (int.TryParse(
            value.Trim(),
            System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture,
            out var parsed))
        {
            return parsed;
        }

        errors.Add($"{name} must be an integer.");
        return null;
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
