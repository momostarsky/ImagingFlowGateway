using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.ApiHost.Resources;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace ImagingFlow.Gateway.ApiHost.Pages.Nodes;

/// <summary>
/// 节点管理页面模型：列表筛选、排序分页以及创建、编辑、删除与 C-ECHO 操作。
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

    [BindProperty(SupportsGet = true, Name = "q")]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true, Name = "role")]
    public string? RoleFilter { get; set; }

    [BindProperty(SupportsGet = true, Name = "pageSize")]
    public string? PageSizeToken { get; set; }

    [BindProperty(SupportsGet = true, Name = "sort")]
    public string? Sort { get; set; }

    [BindProperty(SupportsGet = true, Name = "editId")]
    public string? EditIdToken { get; set; }

    public PagedResponse<NodeResponse> Results { get; private set; } =
        new([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);

    public NodeResponse? EditNode { get; private set; }

    public string SortFieldName { get; private set; } = NodeSortField.Name.ToString();

    public bool SortDescending { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        return IsHtmxRequest ? Partial("_NodesResults", this) : Page();
    }

    public async Task<IActionResult> OnPostCreateAsync(
        string? nodeName,
        string? nodeAeTitle,
        string? nodeHost,
        int? nodePort,
        string? nodeRole,
        bool? nodeEnabled,
        CancellationToken cancellationToken)
    {
        if (!CanOperate)
        {
            return Forbid();
        }

        var request = new NodeWriteRequest(
            nodeName,
            nodeAeTitle,
            nodeHost,
            nodePort ?? 0,
            nodeRole,
            nodeEnabled ?? true);
        if (!NodeApiMapper.TryMapCreate(request, out var registration, out var errors))
        {
            await LoadAsync(cancellationToken);
            SetOperationError("Error.Validation", errors);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        var result = await _adminUi.CreateNodeAsync(registration!, cancellationToken);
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
        string? nodeName,
        string? nodeAeTitle,
        string? nodeHost,
        int? nodePort,
        string? nodeRole,
        bool? nodeEnabled,
        CancellationToken cancellationToken)
    {
        if (!CanOperate)
        {
            return Forbid();
        }

        var request = new NodeWriteRequest(
            nodeName,
            nodeAeTitle,
            nodeHost,
            nodePort ?? 0,
            nodeRole,
            nodeEnabled ?? true);
        if (!NodeApiMapper.TryMapUpdate(request, out var update, out var errors))
        {
            EditIdToken = id.ToString();
            await LoadAsync(cancellationToken);
            SetOperationError("Error.Validation", errors);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        var result = await _adminUi.UpdateNodeAsync(id, update!, cancellationToken);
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

        if (!await _adminUi.DeleteNodeAsync(id, cancellationToken))
        {
            await LoadAsync(cancellationToken);
            SetError("Error.NotFound");
            Response.StatusCode = StatusCodes.Status404NotFound;
            return Page();
        }

        SetSuccess("Message.Deleted");
        return RedirectToCurrentPage();
    }

    public async Task<IActionResult> OnPostEchoAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!CanOperate)
        {
            return Forbid();
        }

        var result = await _adminUi.EchoNodeAsync(id, cancellationToken);
        if (result is null)
        {
            await LoadAsync(cancellationToken);
            SetError("Error.NotFound");
            Response.StatusCode = StatusCodes.Status404NotFound;
            return Page();
        }

        if (!result.Succeeded)
        {
            await LoadAsync(cancellationToken);
            SetOperationError("Error.EchoFailed", DescribeErrors(result.ErrorMessage, result.Errors));
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        SetSuccess("Message.EchoSuccess");
        return RedirectToCurrentPage();
    }

    public bool IsRemoteEnabled(NodeResponse node)
        => node.Role.Equals(nameof(DicomNodeRole.Remote), StringComparison.OrdinalIgnoreCase) && node.Enabled;

    public string RoleLabel(string? role)
        => string.Equals(role, nameof(DicomNodeRole.Remote), StringComparison.OrdinalIgnoreCase)
            ? Localizer["Page.Nodes.RoleRemote"].Value
            : Localizer["Page.Nodes.RoleLocal"].Value;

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
        return Url.Page("/Nodes/Index", values) ?? "/Nodes";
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
            ["role"] = string.IsNullOrWhiteSpace(RoleFilter) ? null : RoleFilter.Trim(),
            ["pageNumber"] = page.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["pageSize"] = string.IsNullOrWhiteSpace(PageSizeToken) ? null : PageSizeToken.Trim(),
            ["sort"] = string.IsNullOrWhiteSpace(Sort) ? null : Sort.Trim(),
        }
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value!);
        return values;
    }

    private RedirectToPageResult RedirectToCurrentPage()
    {
        var values = BuildRouteValues(Results.Page);
        return RedirectToPage(values);
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        var allNodes = await _adminUi.ListNodesAsync(cancellationToken);
        var errors = new List<string>();
        var validQuery = NodeApiMapper.TryParseListQuery(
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

        IEnumerable<DicomNodeDetails> filtered = allNodes;
        if (!string.IsNullOrWhiteSpace(Search))
        {
            var term = Search.Trim();
            filtered = filtered.Where(node =>
                node.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                || node.AeTitle.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (node.Host?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        if (!string.IsNullOrWhiteSpace(RoleFilter))
        {
            if (Enum.TryParse<DicomNodeRole>(RoleFilter.Trim(), ignoreCase: true, out var role)
                && Enum.IsDefined(role))
            {
                filtered = filtered.Where(node => node.Role == role);
            }
            else
            {
                validQuery = false;
                errors.Add("role must be Local or Remote.");
            }
        }

        if (!validQuery || pageRequest is null)
        {
            Results = new PagedResponse<NodeResponse>([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);
            SetOperationError("Error.InvalidQuery", errors);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            EditNode = null;
            return;
        }

        var filteredArray = filtered.ToArray();
        Results = NodeApiMapper.ToPagedResponse(filteredArray, pageRequest, sortField, sortDescending);
        EditNode = null;

        if (!string.IsNullOrWhiteSpace(EditIdToken))
        {
            if (Guid.TryParse(EditIdToken, out var editId))
            {
                var details = allNodes.FirstOrDefault(node => node.Id == editId);
                if (details is not null)
                {
                    EditNode = NodeApiMapper.ToResponse(details);
                }
            }

            if (EditNode is null)
            {
                SetError("Error.NotFound");
                Response.StatusCode = StatusCodes.Status404NotFound;
            }
        }
    }

    private static string ResolveErrorKey(NodeOperationStatus status)
        => status switch
        {
            NodeOperationStatus.NotFound => "Error.NotFound",
            NodeOperationStatus.ValidationFailed => "Error.Validation",
            _ => "Error.OperationFailed",
        };

    private static int ResolveStatusCode(NodeOperationStatus status)
        => status switch
        {
            NodeOperationStatus.NotFound => StatusCodes.Status404NotFound,
            NodeOperationStatus.ValidationFailed or NodeOperationStatus.Conflict => StatusCodes.Status400BadRequest,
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
