using System.Security.Claims;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Api;

/// <summary>
/// 任务 API 查询参数解析、响应映射与审计操作者解析。
/// </summary>
public static class JobApiMapper
{
    /// <summary>未配置认证主体时使用的默认操作者。</summary>
    public const string DefaultActor = "API";

    /// <summary>解析任务列表查询参数（查询字符串形式），非法参数返回错误列表。</summary>
    public static bool TryParseListQuery(
        string? status,
        string? destinationId,
        string? objectId,
        string? limit,
        string? offset,
        out TransferJobQuery? query,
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

        return TryParseListQuery(
            status,
            destinationId,
            objectId,
            parsedLimit,
            parsedOffset,
            out query,
            out errors);
    }

    /// <summary>解析任务列表查询参数，非法参数返回错误列表。</summary>
    public static bool TryParseListQuery(
        string? status,
        string? destinationId,
        string? objectId,
        int? limit,
        int? offset,
        out TransferJobQuery? query,
        out IReadOnlyList<string> errors)
    {
        query = null;
        var validationErrors = new List<string>();

        var parsedStatus = ParseStatus(status, validationErrors);
        var parsedDestinationId = ParseGuid(destinationId, "destinationId", validationErrors);
        var parsedObjectId = ParseGuid(objectId, "objectId", validationErrors);
        var parsedLimit = limit ?? TransferJobOperationLimits.DefaultListLimit;
        if (parsedLimit is < 1 or > TransferJobOperationLimits.MaxListLimit)
        {
            validationErrors.Add(
                $"limit must be between 1 and {TransferJobOperationLimits.MaxListLimit}.");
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

        query = new TransferJobQuery(
            parsedStatus,
            parsedDestinationId,
            parsedObjectId,
            parsedLimit,
            parsedOffset);
        errors = [];
        return true;
    }

    /// <summary>从当前请求主体解析任务操作审计操作者，缺失时回退 API。</summary>
    public static string ResolveActor(ClaimsPrincipal? principal)
    {
        var name = principal?.Identity?.Name;
        return string.IsNullOrWhiteSpace(name)
            ? DefaultActor
            : TransferJobActorNormalizer.Normalize(name);
    }

    public static JobListResponse ToListResponse(TransferJobQueryResult result, int limit, int offset)
    {
        ArgumentNullException.ThrowIfNull(result);

        return new JobListResponse(
            result.Items.Select(ToListItemResponse).ToArray(),
            result.TotalCount,
            limit,
            offset);
    }

    public static JobListItemResponse ToListItemResponse(TransferJobListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        return new JobListItemResponse(
            item.Id,
            item.ObjectId,
            item.DestinationId,
            item.Status.ToString(),
            item.Attempts,
            item.NextRetryAt,
            item.LastErrorCode,
            item.LastErrorMessage,
            item.Paused,
            item.StatusChangedAt,
            item.CreatedAt);
    }

    public static JobDetailsResponse ToDetailsResponse(TransferJobDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);

        return new JobDetailsResponse(
            details.Id,
            details.ObjectId,
            details.DestinationId,
            details.Status.ToString(),
            details.Attempts,
            details.NextRetryAt,
            details.LastErrorCode,
            details.LastErrorMessage,
            details.Paused,
            details.StatusChangedAt,
            details.CreatedAt,
            details.DicomObject is null ? null : ToObjectResponse(details.DicomObject),
            details.Destination is null ? null : ToDestinationResponse(details.Destination),
            new JobRoutingResponse(details.Routing.RouteRuleId, details.Routing.RouteSnapshotHash),
            details.AttemptHistory.Select(ToAttemptResponse).ToArray());
    }

    public static JobObjectResponse ToObjectResponse(TransferJobObjectSummary item) => new(
        item.Id,
        item.SopInstanceUid,
        item.SopClassUid,
        item.StudyUid,
        item.SeriesUid,
        item.Modality,
        item.Size,
        item.Checksum);

    public static JobDestinationResponse ToDestinationResponse(TransferJobDestinationSummary item) => new(
        item.Id,
        item.Name,
        item.AeTitle,
        item.Host,
        item.Port,
        item.Enabled);

    public static JobAttemptResponse ToAttemptResponse(TransferJobAttemptSummary item) => new(
        item.Id,
        item.Result.ToString(),
        item.ErrorCode,
        item.ErrorMessage,
        item.StartedAt,
        item.EndedAt);

    public static JobOperationResponse ToOperationResponse(TransferJobOperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Job is null)
        {
            throw new InvalidOperationException("Successful job operation result must include job details.");
        }

        return new JobOperationResponse(result.Outcome.ToString(), ToDetailsResponse(result.Job));
    }

    public static ApiErrorResponse ToError(TransferJobOperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return new ApiErrorResponse(
            result.ErrorCode ?? TransferJobOperationErrorCodes.NotFound,
            result.Message ?? "The transfer job operation failed.",
            []);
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

    private static TransferJobStatus? ParseStatus(string? value, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (Enum.GetValues<TransferJobStatus>()
            .Any(status => string.Equals(status.ToString(), trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return Enum.Parse<TransferJobStatus>(trimmed, ignoreCase: true);
        }

        errors.Add("status is not a valid transfer job status.");
        return null;
    }

    private static Guid? ParseGuid(string? value, string name, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (Guid.TryParse(value.Trim(), out var parsed) && parsed != Guid.Empty)
        {
            return parsed;
        }

        errors.Add($"{name} must be a non-empty GUID.");
        return null;
    }
}
