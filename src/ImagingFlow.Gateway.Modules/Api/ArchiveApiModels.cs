using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Api;

/// <summary>
/// 归档 API 错误码（与核心错误码保持同一字符串契约）。
/// </summary>
public static class ArchiveApiErrorCodes
{
    public const string ValidationFailed = "ARCHIVE_VALIDATION_FAILED";
    public const string InvalidQuery = "ARCHIVE_QUERY_INVALID";
    public const string JobNotFound = "ARCHIVE_JOB_NOT_FOUND";
    public const string CopyNotFound = "ARCHIVE_COPY_NOT_FOUND";
    public const string RetryNotAllowed = "ARCHIVE_RETRY_NOT_ALLOWED";
    public const string RestoreRequestInvalid = "ARCHIVE_RESTORE_REQUEST_INVALID";
}

public sealed record ArchiveJobAttemptResponse(
    Guid Id,
    Guid ObjectId,
    string? SopInstanceUid,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    string Result,
    string? ErrorCode,
    string? ErrorMessage,
    long BytesTransferred,
    long ResumeOffset,
    string? ChecksumRemote);

public sealed record ArchiveJobListItemResponse(
    Guid Id,
    string Status,
    string? Window,
    DateTimeOffset? WindowStart,
    DateTimeOffset? WindowEnd,
    int TotalObjects,
    int CompletedObjects,
    int FailedObjects,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? CancelledAt);

public sealed record ArchiveJobDetailsResponse(
    Guid Id,
    string Status,
    string? Window,
    DateTimeOffset? WindowStart,
    DateTimeOffset? WindowEnd,
    int TotalObjects,
    int CompletedObjects,
    int FailedObjects,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? CancelledAt,
    IReadOnlyList<ArchiveJobAttemptResponse> Attempts);

public sealed record ArchiveCopyResponse(
    Guid CopyId,
    Guid ObjectId,
    string SopInstanceUid,
    string StudyUid,
    string SeriesUid,
    Guid VolumeId,
    string Status,
    string RemotePath,
    long SizeBytes,
    long? VerifiedSize,
    string Checksum,
    DateTimeOffset? VerifiedAt,
    int AttemptCount);

public sealed record ArchiveJobOperationResponse(
    string Outcome,
    ArchiveJobListItemResponse? Job,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record ArchiveRestoreRequest(
    string? StudyInstanceUid,
    string? SeriesInstanceUid);

public sealed record ArchiveRestoreItemResponse(
    Guid ObjectId,
    string? SopInstanceUid,
    bool Success,
    bool AlreadyRestored,
    int CreatedTransferJobs,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record ArchiveRestoreResponse(
    bool Success,
    int TotalCount,
    int RestoredCount,
    int FailedCount,
    IReadOnlyList<ArchiveRestoreItemResponse> Items,
    string? ErrorCode,
    string? ErrorMessage);

/// <summary>
/// 归档/恢复 API 响应映射与请求校验。
/// </summary>
public static class ArchiveApiMapper
{
    public const string DefaultActor = "API";

    public static bool TryParseJobsQuery(
        string? status,
        string? page,
        string? pageSize,
        string? sort,
        out ArchiveJobQuery? query,
        out IReadOnlyList<string> errors)
    {
        query = null;
        var validationErrors = new List<string>();
        ArchiveJobStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<ArchiveJobStatus>(status.Trim(), ignoreCase: true, out var statusValue)
                || !Enum.IsDefined(statusValue))
            {
                validationErrors.Add(
                    $"status '{status}' is not supported. Supported values: {string.Join(", ", Enum.GetNames<ArchiveJobStatus>())}.");
            }
            else
            {
                parsedStatus = statusValue;
            }
        }

        var valid = Pagination.TryParse(page, pageSize, validationErrors, out var parsedPage, out var parsedPageSize);
        if (!Pagination.TryParseSort(
                sort,
                ArchiveJobSortField.StartedAt,
                defaultDescending: true,
                out var sortField,
                out var descending,
                out var sortError))
        {
            validationErrors.Add(sortError!);
        }

        if (validationErrors.Count > 0)
        {
            valid = false;
        }

        if (valid)
        {
            query = new ArchiveJobQuery(
                parsedStatus,
                parsedPageSize,
                (parsedPage - 1) * parsedPageSize,
                sortField,
                descending);
        }

        errors = validationErrors;
        return valid;
    }

    public static string ResolveActor(System.Security.Claims.ClaimsPrincipal? principal)
    {
        var name = principal?.Identity?.Name;
        return string.IsNullOrWhiteSpace(name) ? DefaultActor : name.Trim();
    }

    public static PagedResponse<ArchiveJobListItemResponse> ToPagedResponse(
        ArchiveJobQueryResult result,
        ArchiveJobQuery query)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(query);
        return ApiResults.PagedFromOffset(
            result.Items.Select(ToListItemResponse).ToArray(),
            query.Limit,
            query.Offset,
            result.Total);
    }

    public static ArchiveJobListItemResponse ToListItemResponse(ArchiveJobListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new ArchiveJobListItemResponse(
            item.Id,
            item.Status.ToString(),
            item.Window,
            item.WindowStart,
            item.WindowEnd,
            item.TotalObjects,
            item.CompletedObjects,
            item.FailedObjects,
            item.StartedAt,
            item.FinishedAt,
            item.CancelledAt);
    }

    public static ArchiveJobDetailsResponse ToDetailsResponse(ArchiveJobDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        return new ArchiveJobDetailsResponse(
            details.Id,
            details.Status.ToString(),
            details.Window,
            details.WindowStart,
            details.WindowEnd,
            details.TotalObjects,
            details.CompletedObjects,
            details.FailedObjects,
            details.StartedAt,
            details.FinishedAt,
            details.CancelledAt,
            details.Attempts.Select(attempt => new ArchiveJobAttemptResponse(
                attempt.Id,
                attempt.ObjectId,
                attempt.SopInstanceUid,
                attempt.StartedAt,
                attempt.EndedAt,
                attempt.Result.ToString(),
                attempt.ErrorCode,
                attempt.ErrorMessage,
                attempt.BytesTransferred,
                attempt.ResumeOffset,
                attempt.ChecksumRemote)).ToArray());
    }

    public static ArchiveCopyResponse ToCopyResponse(ArchiveCopyDetails copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return new ArchiveCopyResponse(
            copy.Id,
            copy.ObjectId,
            copy.SopInstanceUid,
            copy.StudyUid,
            copy.SeriesUid,
            copy.VolumeId,
            copy.Status.ToString(),
            copy.RemotePath,
            copy.Size,
            copy.VerifiedSize,
            copy.Checksum,
            copy.VerifiedAt,
            copy.AttemptCount);
    }

    public static ArchiveJobOperationResponse ToOperationResponse(ArchiveJobOperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new ArchiveJobOperationResponse(
            result.Outcome.ToString(),
            result.Job is null ? null : ToListItemResponse(result.Job),
            result.ErrorCode,
            result.ErrorMessage);
    }

    public static ArchiveRestoreResponse ToRestoreResponse(ArchiveRestoreResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new ArchiveRestoreResponse(
            result.Success,
            result.Total,
            result.RestoredCount,
            result.FailedCount,
            result.Items.Select(item => new ArchiveRestoreItemResponse(
                item.ObjectId,
                item.SopInstanceUid,
                item.Success,
                item.AlreadyRestored,
                item.CreatedJobCount,
                item.ErrorCode,
                item.ErrorMessage)).ToArray(),
            result.ErrorCode,
            result.ErrorMessage);
    }
}
