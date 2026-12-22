using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.ApiHost.Resources;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace ImagingFlow.Gateway.ApiHost.Pages.Routes;

/// <summary>
/// 路由规则管理页面模型：列表筛选、排序分页以及创建、编辑与删除规则。
/// </summary>
[Authorize(Policy = GatewayPolicies.Reader)]
public sealed class IndexModel : AdminPageModel
{
    private readonly IAdminUiService _adminUi;
    private IReadOnlyList<RouteRuleDetails> _allRules = [];
    private IReadOnlyList<DicomNodeDetails> _allNodes = [];

    public IndexModel(IAdminUiService adminUi, IStringLocalizer<SharedResources> localizer)
        : base(localizer)
    {
        _adminUi = adminUi;
    }

    [BindProperty(SupportsGet = true, Name = "q")]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true, Name = "enabled")]
    public string? EnabledFilter { get; set; }

    [BindProperty(SupportsGet = true, Name = "pageSize")]
    public string? PageSizeToken { get; set; }

    [BindProperty(SupportsGet = true, Name = "sort")]
    public string? Sort { get; set; }

    [BindProperty(SupportsGet = true, Name = "editId")]
    public string? EditIdToken { get; set; }

    public PagedResponse<RouteResponse> Results { get; private set; } =
        new([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);

    public RouteResponse? EditRule { get; private set; }

    public IReadOnlyList<DicomNodeDetails> DestinationNodes => _allNodes;

    public string SortFieldName { get; private set; } = RouteSortField.Priority.ToString();

    public bool SortDescending { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        return IsHtmxRequest ? Partial("_RoutesResults", this) : Page();
    }

    public async Task<IActionResult> OnPostCreateAsync(
        int? routePriority,
        string? routeConditions,
        Guid[]? destinationIds,
        bool? routeEnabled,
        CancellationToken cancellationToken)
    {
        if (!CanOperate)
        {
            return Forbid();
        }

        var request = new RouteWriteRequest(
            routePriority,
            routeConditions,
            destinationIds ?? [],
            routeEnabled ?? true);
        if (!RouteApiMapper.TryMapCreate(request, out var registration, out var errors))
        {
            await LoadAsync(cancellationToken);
            SetOperationError("Error.Validation", errors);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        var result = await _adminUi.CreateRouteAsync(registration!, cancellationToken);
        if (!result.Success)
        {
            await LoadAsync(cancellationToken);
            SetOperationError(ResolveErrorKey(result.Status), DescribeErrors(result.ErrorMessage, result.Errors));
            Response.StatusCode = ResolveStatusCode(result.Status);
            return Page();
        }

        SetSuccess("Message.Created");
        return RedirectToCurrentPage();
    }

    public async Task<IActionResult> OnPostUpdateAsync(
        Guid id,
        int? routePriority,
        string? routeConditions,
        Guid[]? destinationIds,
        bool? routeEnabled,
        CancellationToken cancellationToken)
    {
        if (!CanOperate)
        {
            return Forbid();
        }

        var request = new RouteWriteRequest(
            routePriority,
            routeConditions,
            destinationIds ?? [],
            routeEnabled ?? true);
        if (!RouteApiMapper.TryMapUpdate(request, out var update, out var errors))
        {
            EditIdToken = id.ToString();
            await LoadAsync(cancellationToken);
            SetOperationError("Error.Validation", errors);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        var result = await _adminUi.UpdateRouteAsync(id, update!, cancellationToken);
        if (!result.Success)
        {
            EditIdToken = id.ToString();
            await LoadAsync(cancellationToken);
            SetOperationError(ResolveErrorKey(result.Status), DescribeErrors(result.ErrorMessage, result.Errors));
            Response.StatusCode = ResolveStatusCode(result.Status);
            return Page();
        }

        SetSuccess("Message.Updated");
        return RedirectToCurrentPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!CanOperate)
        {
            return Forbid();
        }

        if (!await _adminUi.DeleteRouteAsync(id, cancellationToken))
        {
            await LoadAsync(cancellationToken);
            SetError("Error.NotFound");
            Response.StatusCode = StatusCodes.Status404NotFound;
            return Page();
        }

        SetSuccess("Message.Deleted");
        return RedirectToCurrentPage();
    }

    public string DestinationSummary(RouteResponse rule)
    {
        if (rule.DestinationIds.Length == 0)
        {
            return Localizer["Common.NoData"].Value;
        }

        var names = new List<string>();
        foreach (var id in rule.DestinationIds)
        {
            var node = _allNodes.FirstOrDefault(item => item.Id == id);
            names.Add(node is null ? id.ToString() : $"{node.Name} ({node.AeTitle})");
        }

        return string.Join(", ", names);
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
        values["editId"] = string.Empty;
        return Url.Page("/Routes/Index", values) ?? "/Routes";
    }

    public Dictionary<string, string> RouteValues(int page, string? editId = null)
    {
        var values = BuildRouteValues(page);
        values["editId"] = editId ?? string.Empty;
        return values;
    }

    private Dictionary<string, string> BuildRouteValues(int page)
    {
        var values = new Dictionary<string, string?>
        {
            ["q"] = string.IsNullOrWhiteSpace(Search) ? null : Search.Trim(),
            ["enabled"] = string.IsNullOrWhiteSpace(EnabledFilter) ? null : EnabledFilter.Trim(),
            ["pageNumber"] = page.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["pageSize"] = string.IsNullOrWhiteSpace(PageSizeToken) ? null : PageSizeToken.Trim(),
            ["sort"] = string.IsNullOrWhiteSpace(Sort) ? null : Sort.Trim(),
        }
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value!);
        return values;
    }

    private RedirectToPageResult RedirectToCurrentPage()
        => RedirectToPage(BuildRouteValues(Results.Page));

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        _allRules = await _adminUi.ListRoutesAsync(cancellationToken);
        _allNodes = await _adminUi.ListNodesAsync(cancellationToken);

        var errors = new List<string>();
        var validQuery = RouteApiMapper.TryParseListQuery(
            ReadPageToken(),
            PageSizeToken,
            Sort,
            out var pageRequest,
            out var sortField,
            out var sortDescending,
            out var queryErrors);
        errors.AddRange(queryErrors);
        SortFieldName = sortField.ToString();
        SortDescending = sortDescending;

        IEnumerable<RouteRuleDetails> filtered = _allRules;
        if (!string.IsNullOrWhiteSpace(Search))
        {
            var term = Search.Trim();
            filtered = filtered.Where(rule => rule.Conditions.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(EnabledFilter))
        {
            if (EnabledFilter.Trim().Equals("enabled", StringComparison.OrdinalIgnoreCase))
            {
                filtered = filtered.Where(rule => rule.Enabled);
            }
            else if (EnabledFilter.Trim().Equals("disabled", StringComparison.OrdinalIgnoreCase))
            {
                filtered = filtered.Where(rule => !rule.Enabled);
            }
            else
            {
                validQuery = false;
                errors.Add("enabled must be enabled or disabled.");
            }
        }

        if (!validQuery || pageRequest is null)
        {
            Results = new PagedResponse<RouteResponse>([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);
            SetOperationError("Error.InvalidQuery", errors);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            EditRule = null;
            return;
        }

        var filteredArray = filtered.ToArray();
        Results = RouteApiMapper.ToPagedResponse(filteredArray, pageRequest, sortField, sortDescending);
        EditRule = null;

        if (!string.IsNullOrWhiteSpace(EditIdToken))
        {
            if (Guid.TryParse(EditIdToken, out var editId))
            {
                var details = _allRules.FirstOrDefault(rule => rule.Id == editId);
                if (details is not null)
                {
                    EditRule = RouteApiMapper.ToResponse(details);
                }
            }

            if (EditRule is null)
            {
                SetError("Error.NotFound");
                Response.StatusCode = StatusCodes.Status404NotFound;
            }
        }
    }

    private static string ResolveErrorKey(RouteRuleOperationStatus status)
        => status switch
        {
            RouteRuleOperationStatus.NotFound => "Error.NotFound",
            RouteRuleOperationStatus.ValidationFailed => "Error.Validation",
            _ => "Error.OperationFailed",
        };

    private static int ResolveStatusCode(RouteRuleOperationStatus status)
        => status switch
        {
            RouteRuleOperationStatus.NotFound => StatusCodes.Status404NotFound,
            RouteRuleOperationStatus.ValidationFailed or RouteRuleOperationStatus.Conflict => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status500InternalServerError,
        };

    private static List<string> DescribeErrors(string? message, IReadOnlyList<string> errors)
    {
        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(message))
        {
            details.Add(message);
        }

        details.AddRange(errors.Where(error => !string.IsNullOrWhiteSpace(error)));
        return details;
    }
}
