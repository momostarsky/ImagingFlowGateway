using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.ApiHost.Resources;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace ImagingFlow.Gateway.ApiHost.Pages.Objects;

/// <summary>
/// DICOM 对象页面模型：按路由状态筛选并查看对象元数据详情（只读）。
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

    [BindProperty(SupportsGet = true, Name = "routingStatus")]
    public string? RoutingStatusFilter { get; set; }

    [BindProperty(SupportsGet = true, Name = "pageSize")]
    public string? PageSizeToken { get; set; }

    [BindProperty(SupportsGet = true, Name = "sort")]
    public string? Sort { get; set; }

    [BindProperty(SupportsGet = true, Name = "id")]
    public string? IdToken { get; set; }

    public PagedResponse<ObjectSummaryResponse> Results { get; private set; } =
        new([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);

    public ObjectSummaryResponse? Detail { get; private set; }

    public string SortFieldName { get; private set; } = DicomObjectSortField.ReceivedAt.ToString();

    public bool SortDescending { get; private set; } = true;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        return IsHtmxRequest ? Partial("_ObjectsResults", this) : Page();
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
        values["id"] = string.Empty;
        return Url.Page("/Objects/Index", values) ?? "/Objects";
    }

    public Dictionary<string, string> RouteValues(int page, string? detailId = null)
    {
        var values = BuildRouteValues(page);
        if (!string.IsNullOrWhiteSpace(detailId))
        {
            values["id"] = detailId;
        }
        else
        {
            values.Remove("id");
        }

        return values;
    }

    private Dictionary<string, string> BuildRouteValues(int page)
    {
        var values = new Dictionary<string, string?>
        {
            ["routingStatus"] = string.IsNullOrWhiteSpace(RoutingStatusFilter) ? null : RoutingStatusFilter.Trim(),
            ["pageNumber"] = page.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["pageSize"] = string.IsNullOrWhiteSpace(PageSizeToken) ? null : PageSizeToken.Trim(),
            ["sort"] = string.IsNullOrWhiteSpace(Sort) ? null : Sort.Trim(),
            ["id"] = string.IsNullOrWhiteSpace(IdToken) ? null : IdToken.Trim(),
        }
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value!);
        return values;
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        var valid = ObjectApiMapper.TryParseListQuery(
            RoutingStatusFilter,
            ReadPageToken(),
            PageSizeToken,
            Sort,
            out var query,
            out var errors);
        if (query is not null)
        {
            SortFieldName = query.SortField.ToString();
            SortDescending = query.SortDescending;
        }

        if (!valid || query is null)
        {
            Results = new PagedResponse<ObjectSummaryResponse>([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);
            SetOperationError("Error.InvalidQuery", errors);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            Detail = null;
            return;
        }

        var result = await _adminUi.QueryObjectsAsync(query, cancellationToken);
        Results = ObjectApiMapper.ToPagedResponse(result, query);
        Detail = null;

        if (!string.IsNullOrWhiteSpace(IdToken))
        {
            if (Guid.TryParse(IdToken, out var objectId))
            {
                var summary = await _adminUi.GetObjectAsync(objectId, cancellationToken);
                if (summary is not null)
                {
                    Detail = ObjectApiMapper.ToSummaryResponse(summary);
                }
            }

            if (Detail is null)
            {
                SetError("Error.NotFound");
                Response.StatusCode = StatusCodes.Status404NotFound;
            }
        }
    }
}
