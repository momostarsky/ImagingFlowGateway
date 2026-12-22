using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.ApiHost.Resources;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace ImagingFlow.Gateway.ApiHost.Pages.Logs;

/// <summary>
/// 审计日志页面模型：仅 admin 与 auditor 可访问，展示审计元数据并支持筛选、排序与分页。
/// </summary>
[Authorize(Policy = GatewayPolicies.Auditor)]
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

    [BindProperty(SupportsGet = true, Name = "actor")]
    public string? ActorFilter { get; set; }

    [BindProperty(SupportsGet = true, Name = "action")]
    public string? Action { get; set; }

    [BindProperty(SupportsGet = true, Name = "resource")]
    public string? Resource { get; set; }

    [BindProperty(SupportsGet = true, Name = "outcome")]
    public string? Outcome { get; set; }

    [BindProperty(SupportsGet = true, Name = "pageSize")]
    public string? PageSizeToken { get; set; }

    [BindProperty(SupportsGet = true, Name = "sort")]
    public string? Sort { get; set; }

    public PagedResponse<AuditEventResponse> Results { get; private set; } =
        new([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);

    public string SortFieldName { get; private set; } = AuditEventSortField.Timestamp.ToString();

    public bool SortDescending { get; private set; } = true;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        return IsHtmxRequest ? Partial("_AuditResults", this) : Page();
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
        return Url.Page("/Logs/Index", values) ?? "/Logs";
    }

    public Dictionary<string, string> RouteValues(int page)
        => BuildRouteValues(page);

    private Dictionary<string, string> BuildRouteValues(int page)
    {
        var values = new Dictionary<string, string?>
        {
            ["from"] = string.IsNullOrWhiteSpace(From) ? null : From.Trim(),
            ["to"] = string.IsNullOrWhiteSpace(To) ? null : To.Trim(),
            ["actor"] = string.IsNullOrWhiteSpace(ActorFilter) ? null : ActorFilter.Trim(),
            ["action"] = string.IsNullOrWhiteSpace(Action) ? null : Action.Trim(),
            ["resource"] = string.IsNullOrWhiteSpace(Resource) ? null : Resource.Trim(),
            ["outcome"] = string.IsNullOrWhiteSpace(Outcome) ? null : Outcome.Trim(),
            ["pageNumber"] = page.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["pageSize"] = string.IsNullOrWhiteSpace(PageSizeToken) ? null : PageSizeToken.Trim(),
            ["sort"] = string.IsNullOrWhiteSpace(Sort) ? null : Sort.Trim(),
        }
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value!);
        return values;
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        var valid = AuditApiMapper.TryParseListQuery(
            From,
            To,
            ActorFilter,
            Action,
            Resource,
            Outcome,
            ReadPageToken(),
            PageSizeToken,
            Sort,
            out var query,
            out var errors);
        if (!valid || query is null)
        {
            Results = new PagedResponse<AuditEventResponse>([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);
            SetOperationError("Error.InvalidQuery", errors);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        SortFieldName = query.SortField.ToString();
        SortDescending = query.SortDescending;
        var result = await _adminUi.QueryAuditAsync(query, cancellationToken);
        Results = AuditApiMapper.ToPagedResponse(result, query);
    }
}
