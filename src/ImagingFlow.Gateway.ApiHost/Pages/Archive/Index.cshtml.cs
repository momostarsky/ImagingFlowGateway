using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.ApiHost.Resources;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Lifecycle;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace ImagingFlow.Gateway.ApiHost.Pages.Archive;

/// <summary>
/// 归档与清理页面模型：归档任务/尝试、验证副本查询、人工重试与按 Study/Series 恢复，以及清理任务与逐对象记录。
/// </summary>
[Authorize(Policy = GatewayPolicies.Reader)]
public sealed class IndexModel : AdminPageModel
{
    private readonly IAdminUiService _adminUi;

    public IndexModel(IAdminUiService adminUi, IStringLocalizer<SharedResources> localizer)
        : base(localizer)
    {
        _adminUi = adminUi;
    }

    public string? StatusFilter { get; set; }

    public string? PageToken { get; set; }

    public string? PageSizeToken { get; set; }

    public string? Sort { get; set; }

    public string? SopInstanceUid { get; set; }

    public Guid? CleanupJobId { get; set; }

    public PagedResponse<ArchiveJobListItemResponse> Jobs { get; private set; } =
        new([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);

    public PagedResponse<CleanupJobResponse> CleanupJobs { get; private set; } =
        new([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);

    public ArchiveCopyResponse? Copy { get; private set; }

    public bool CopySearched { get; private set; }

    public IReadOnlyList<CleanupRecordResponse> CleanupRecords { get; private set; } = [];

    public ArchiveJobOperationResult? RetryResult { get; private set; }

    public ArchiveRestoreResult? RestoreResult { get; private set; }

    public async Task<IActionResult> OnGetAsync(
        [FromQuery(Name = "status")] string? status,
        [FromQuery(Name = "page")] string? page,
        [FromQuery(Name = "pageSize")] string? pageSize,
        [FromQuery(Name = "sort")] string? sort,
        [FromQuery(Name = "sop")] string? sop,
        [FromQuery(Name = "cleanupJobId")] Guid? cleanupJobId,
        CancellationToken cancellationToken)
    {
        StatusFilter = status;
        PageToken = page;
        PageSizeToken = pageSize;
        Sort = sort;
        SopInstanceUid = sop;
        CleanupJobId = cleanupJobId;
        var statusCode = await LoadAsync(cancellationToken);
        Response.StatusCode = statusCode;
        return Page();
    }

    public Task<IActionResult> OnPostRetryAsync(Guid jobId, CancellationToken cancellationToken)
        => RetryAsync(jobId, cancellationToken);

    public async Task<IActionResult> OnPostRestoreAsync(
        string? studyInstanceUid,
        string? seriesInstanceUid,
        CancellationToken cancellationToken)
    {
        if (!CanOperate)
        {
            return Forbid();
        }

        if (string.IsNullOrWhiteSpace(studyInstanceUid) && string.IsNullOrWhiteSpace(seriesInstanceUid))
        {
            SetError("Error.Validation", [Localizer["Page.Archive.RestoreHint"].Value]);
            await LoadAsync(cancellationToken);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        if (!string.IsNullOrWhiteSpace(studyInstanceUid)
            && !RestorePlanner.IsValidUid(studyInstanceUid, out _))
        {
            SetError("Error.Validation", ["studyInstanceUid must be a valid DICOM UID."]);
            await LoadAsync(cancellationToken);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        if (!string.IsNullOrWhiteSpace(seriesInstanceUid)
            && !RestorePlanner.IsValidUid(seriesInstanceUid, out _))
        {
            SetError("Error.Validation", ["seriesInstanceUid must be a valid DICOM UID."]);
            await LoadAsync(cancellationToken);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        RestoreResult = await _adminUi.RestoreArchiveAsync(
            studyInstanceUid,
            seriesInstanceUid,
            Actor,
            cancellationToken);
        if (RestoreResult.Success)
        {
            SetSuccess("Message.RestoreCompleted");
        }
        else
        {
            var details = new List<string>();
            if (!string.IsNullOrWhiteSpace(RestoreResult.ErrorCode))
            {
                details.Add(RestoreResult.ErrorCode!);
            }

            if (!string.IsNullOrWhiteSpace(RestoreResult.ErrorMessage))
            {
                details.Add(RestoreResult.ErrorMessage!);
            }

            details.AddRange(RestoreResult.Items
                .Where(item => !item.Success)
                .Select(item => $"{item.SopInstanceUid ?? item.ObjectId.ToString()}: {item.ErrorCode} {item.ErrorMessage}"));
            SetError("Error.RestoreFailed", details);
        }

        await LoadAsync(cancellationToken);
        Response.StatusCode = RestoreResult.Success
            ? StatusCodes.Status200OK
            : StatusCodes.Status422UnprocessableEntity;
        return Page();
    }

    private async Task<IActionResult> RetryAsync(Guid jobId, CancellationToken cancellationToken)
    {
        if (!CanOperate)
        {
            return Forbid();
        }

        RetryResult = await _adminUi.RetryArchiveJobAsync(jobId, Actor, cancellationToken);
        if (RetryResult.Success)
        {
            SetSuccess("Message.ArchiveRetried");
        }
        else
        {
            var details = new List<string>();
            if (!string.IsNullOrWhiteSpace(RetryResult.ErrorCode))
            {
                details.Add(RetryResult.ErrorCode!);
            }

            if (!string.IsNullOrWhiteSpace(RetryResult.ErrorMessage))
            {
                details.Add(RetryResult.ErrorMessage!);
            }

            SetError("Error.OperationFailed", details);
        }

        await LoadAsync(cancellationToken);
        Response.StatusCode = RetryResult.Success
            ? StatusCodes.Status200OK
            : RetryResult.Outcome == ArchiveJobOperationOutcome.JobNotFound
                ? StatusCodes.Status404NotFound
                : StatusCodes.Status409Conflict;
        return Page();
    }

    private async Task<int> LoadAsync(CancellationToken cancellationToken)
    {
        var valid = ArchiveApiMapper.TryParseJobsQuery(
            StatusFilter,
            PageToken,
            PageSizeToken,
            Sort,
            out var query,
            out var errors);
        if (!valid || query is null)
        {
            query = new ArchiveJobQuery(null, Pagination.DefaultPageSize, 0);
            var jobs = await _adminUi.QueryArchiveJobsAsync(query, cancellationToken);
            Jobs = ArchiveApiMapper.ToPagedResponse(jobs, query);
            SetOperationError("Error.InvalidQuery", errors);
        }
        else
        {
            var jobs = await _adminUi.QueryArchiveJobsAsync(query, cancellationToken);
            Jobs = ArchiveApiMapper.ToPagedResponse(jobs, query);
        }

        var cleanupQuery = new CleanupJobQuery(10, 0);
        var cleanupJobs = await _adminUi.QueryCleanupJobsAsync(cleanupQuery, cancellationToken);
        CleanupJobs = CleanupApiMapper.ToPagedResponse(cleanupJobs, cleanupQuery);

        CopySearched = !string.IsNullOrWhiteSpace(SopInstanceUid);
        if (CopySearched)
        {
            var copy = await _adminUi.GetArchiveCopyAsync(SopInstanceUid!.Trim(), cancellationToken);
            Copy = copy is null ? null : ArchiveApiMapper.ToCopyResponse(copy);
        }

        if (CleanupJobId is { } cleanupJobId && cleanupJobId != Guid.Empty)
        {
            var records = await _adminUi.ListCleanupRecordsAsync(cleanupJobId, cancellationToken);
            CleanupRecords = records.Select(CleanupApiMapper.ToRecordResponse).ToArray();
        }

        return valid ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest;
    }

    public string FormatTimestamp(DateTimeOffset? timestamp)
        => timestamp?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) ?? "-";

    public string StatusFilterValue => string.IsNullOrWhiteSpace(StatusFilter) ? string.Empty : StatusFilter.Trim();
}
