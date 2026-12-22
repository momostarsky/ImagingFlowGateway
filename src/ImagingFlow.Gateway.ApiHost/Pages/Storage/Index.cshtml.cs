using System.Globalization;
using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.ApiHost.Resources;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace ImagingFlow.Gateway.ApiHost.Pages.Storage;

/// <summary>
/// 存储保护页面模型：容量状态、接收策略、保护事件与清理任务展示，以及存储策略更新。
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

    [BindProperty(SupportsGet = true, Name = "from")]
    public string? From { get; set; }

    [BindProperty(SupportsGet = true, Name = "to")]
    public string? To { get; set; }

    [BindProperty(SupportsGet = true, Name = "eventType")]
    public string? EventType { get; set; }

    [BindProperty(SupportsGet = true, Name = "pageSize")]
    public string? PageSizeToken { get; set; }

    [BindProperty(SupportsGet = true, Name = "sort")]
    public string? Sort { get; set; }

    public PagedResponse<StorageProtectionEventResponse> Events { get; private set; } =
        new([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);

    public StorageStatusResponse? Status { get; private set; }

    public StoragePolicyResponse? Policy { get; private set; }

    public PagedResponse<CleanupJobResponse> CleanupJobs { get; private set; } =
        new([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);

    public string SortFieldName { get; private set; } = StorageProtectionEventSortField.OccurredAt.ToString();

    public bool SortDescending { get; private set; } = true;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        return IsHtmxRequest ? Partial("_StorageEventsResults", this) : Page();
    }

    public async Task<PartialViewResult> OnGetStatusBarAsync(CancellationToken cancellationToken)
    {
        var dashboard = await _adminUi.GetDashboardAsync(cancellationToken);
        return Partial("_StorageStatusBar", dashboard);
    }

    public async Task<IActionResult> OnPostUpdatePolicyAsync(
        int? retentionDays,
        string? syncWindowStart,
        string? syncWindowEnd,
        bool? cleanupEnabled,
        bool? allowCleanupWithoutArchive,
        bool? confirmHighRisk,
        CancellationToken cancellationToken)
    {
        if (!CanOperate)
        {
            return Forbid();
        }

        var errors = new List<string>();
        if (retentionDays is null)
        {
            errors.Add("retentionDays is required.");
        }

        var start = ParseWindowTime(syncWindowStart, "syncWindowStart", errors);
        var end = ParseWindowTime(syncWindowEnd, "syncWindowEnd", errors);
        if (errors.Count > 0 || retentionDays is null)
        {
            await LoadAsync(cancellationToken);
            SetOperationError("Error.Validation", errors);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        var policy = new StoragePolicySnapshot(
            retentionDays.Value,
            start,
            end,
            cleanupEnabled ?? false,
            allowCleanupWithoutArchive ?? false);
        var result = await _adminUi.UpdateStoragePolicyAsync(policy, confirmHighRisk ?? false, cancellationToken);
        if (result.Status == StoragePolicyUpdateStatus.Success)
        {
            SetSuccess("Message.PolicyUpdated");
            return RedirectToCurrentPage();
        }

        await LoadAsync(cancellationToken);
        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(result.ErrorCode))
        {
            details.Add(result.ErrorCode);
        }

        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            details.Add(result.ErrorMessage);
        }

        SetOperationError(
            result.Status == StoragePolicyUpdateStatus.HighRiskConfirmationRequired
                ? "Error.HighRiskConfirmation"
                : "Error.Validation",
            details);
        Response.StatusCode = StatusCodes.Status400BadRequest;
        return Page();
    }

    public string SortIndicator(string field)
    {
        if (!SortFieldName.Equals(field, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return SortDescending ? "▼" : "▲";
    }

    public string SortLink(string field)
    {
        var nextDesc = SortFieldName.Equals(field, StringComparison.OrdinalIgnoreCase) && !SortDescending;
        var sort = nextDesc ? $"{field}:desc" : $"{field}:asc";
        var values = BuildRouteValues(1);
        values["sort"] = sort;
        return Url.Page("/Storage/Index", values) ?? "/Storage";
    }

    public Dictionary<string, string> RouteValues(int page)
        => BuildRouteValues(page);

    public string FormatTime(TimeOnly? time)
        => time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;

    public string FormatTimestamp(DateTimeOffset? timestamp)
        => timestamp?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "-";

    private Dictionary<string, string> BuildRouteValues(int page)
    {
        var values = new Dictionary<string, string?>
        {
            ["from"] = string.IsNullOrWhiteSpace(From) ? null : From.Trim(),
            ["to"] = string.IsNullOrWhiteSpace(To) ? null : To.Trim(),
            ["eventType"] = string.IsNullOrWhiteSpace(EventType) ? null : EventType.Trim(),
            ["pageNumber"] = page.ToString(CultureInfo.InvariantCulture),
            ["pageSize"] = string.IsNullOrWhiteSpace(PageSizeToken) ? null : PageSizeToken.Trim(),
            ["sort"] = string.IsNullOrWhiteSpace(Sort) ? null : Sort.Trim(),
        }
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value!);
        return values;
    }

    private RedirectToPageResult RedirectToCurrentPage()
        => RedirectToPage(BuildRouteValues(Events.Page));

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        var valid = StorageApiMapper.TryParseEventQuery(
            From,
            To,
            EventType,
            ReadPageToken(),
            PageSizeToken,
            Sort,
            out var query,
            out var errors);
        if (valid && query is not null)
        {
            SortFieldName = query.SortField.ToString();
            SortDescending = query.SortDescending;
            var view = await _adminUi.GetStorageAsync(query, cancellationToken);
            Status = view.Summary.StorageStatus;
            Policy = view.Summary.Policy;
            Events = view.Events;
            CleanupJobs = view.CleanupJobs;
        }
        else
        {
            var dashboard = await _adminUi.GetDashboardAsync(cancellationToken);
            Status = dashboard.StorageStatus;
            Policy = dashboard.Policy;
            Events = new PagedResponse<StorageProtectionEventResponse>(
                [],
                Pagination.DefaultPage,
                Pagination.DefaultPageSize,
                0);
            CleanupJobs = new PagedResponse<CleanupJobResponse>(
                [],
                Pagination.DefaultPage,
                Pagination.DefaultPageSize,
                0);
            SetOperationError("Error.InvalidQuery", errors);
            Response.StatusCode = StatusCodes.Status400BadRequest;
        }

        SortIndicatorValues();
    }

    private void SortIndicatorValues()
    {
        // 保持排序指示与默认值一致；解析失败时回落到 OccurredAt 倒序。
        if (string.IsNullOrWhiteSpace(SortFieldName))
        {
            SortFieldName = StorageProtectionEventSortField.OccurredAt.ToString();
            SortDescending = true;
        }
    }

    private static TimeOnly? ParseWindowTime(string? value, string name, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (TimeOnly.TryParseExact(
            value.Trim(),
            ["HH:mm", "HH:mm:ss"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var parsed))
        {
            return parsed;
        }

        errors.Add($"{name} must use HH:mm format.");
        return null;
    }
}
