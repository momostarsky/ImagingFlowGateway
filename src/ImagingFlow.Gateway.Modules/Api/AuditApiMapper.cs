using System.Globalization;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Api;

/// <summary>
/// 解析审计事件查询参数并映射审计记录为 API 响应。
/// </summary>
public static class AuditApiMapper
{
    /// <summary>
    /// 解析审计事件列表查询参数，非法参数统一收集到 <paramref name="errors"/>。
    /// </summary>
    public static bool TryParseListQuery(
        string? from,
        string? to,
        string? actor,
        string? action,
        string? resource,
        string? outcome,
        string? page,
        string? pageSize,
        string? sort,
        out AuditEventQuery? query,
        out IReadOnlyList<string> errors)
    {
        var validationErrors = new List<string>();
        var parsedFrom = ParseDate(from, "from", validationErrors);
        var parsedTo = ParseDate(to, "to", validationErrors);
        if (parsedFrom.HasValue && parsedTo.HasValue && parsedFrom.Value > parsedTo.Value)
        {
            validationErrors.Add("from must not be later than to.");
        }

        var parsedOutcome = ParseOutcome(outcome, validationErrors);
        var valid = Pagination.TryParse(page, pageSize, validationErrors, out var parsedPage, out var parsedPageSize);
        if (!Pagination.TryParseSort(
            sort,
            AuditEventSortField.Timestamp,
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

        query = valid
            ? new AuditEventQuery(
                parsedFrom,
                parsedTo,
                NormalizeFilter(actor),
                NormalizeFilter(action),
                NormalizeFilter(resource),
                parsedOutcome,
                parsedPageSize,
                (parsedPage - 1) * parsedPageSize,
                sortField,
                sortDescending)
            : null;
        errors = validationErrors;
        return valid;
    }

    /// <summary>映射单条审计事件。</summary>
    public static AuditEventResponse ToResponse(AuditEventRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        return new AuditEventResponse(
            record.Id,
            record.Actor,
            record.Action,
            record.Resource,
            record.Timestamp,
            record.Outcome.ToString());
    }

    /// <summary>映射分页审计事件结果。</summary>
    public static PagedResponse<AuditEventResponse> ToPagedResponse(
        AuditEventQueryResult result,
        AuditEventQuery query)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(query);

        return ApiResults.PagedFromOffset(
            result.Items.Select(ToResponse).ToArray(),
            query.Limit,
            query.Offset,
            result.Total);
    }

    private static string? NormalizeFilter(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static DateTimeOffset? ParseDate(string? value, string name, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(
            value.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed))
        {
            return parsed;
        }

        errors.Add($"{name} must be an ISO-8601 date-time.");
        return null;
    }

    private static AuditOutcome? ParseOutcome(string? value, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        foreach (var name in Enum.GetNames<AuditOutcome>())
        {
            if (string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return Enum.Parse<AuditOutcome>(name);
            }
        }

        errors.Add($"outcome must be one of: {string.Join(", ", Enum.GetNames<AuditOutcome>())}.");
        return null;
    }
}
