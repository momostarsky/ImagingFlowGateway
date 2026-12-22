using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.ApiHost.Resources;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace ImagingFlow.Gateway.ApiHost.Pages.Transfers;

/// <summary>
/// 传输任务页面模型：列表筛选、排序分页、任务详情与重试/取消/暂停/恢复操作。
/// </summary>
[Authorize(Policy = GatewayPolicies.Reader)]
public sealed class IndexModel : AdminPageModel
{
    private readonly IAdminUiService _adminUi;
    private IReadOnlyList<DicomNodeDetails> _nodes = [];

    public IndexModel(IAdminUiService adminUi, IStringLocalizer<SharedResources> localizer)
        : base(localizer)
    {
        _adminUi = adminUi;
    }

    [BindProperty(SupportsGet = true, Name = "status")]
    public string? StatusFilter { get; set; }

    [BindProperty(SupportsGet = true, Name = "destinationId")]
    public string? DestinationFilter { get; set; }

    [BindProperty(SupportsGet = true, Name = "objectId")]
    public string? ObjectFilter { get; set; }

    [BindProperty(SupportsGet = true, Name = "pageSize")]
    public string? PageSizeToken { get; set; }

    [BindProperty(SupportsGet = true, Name = "sort")]
    public string? Sort { get; set; }

    [BindProperty(SupportsGet = true, Name = "id")]
    public string? IdToken { get; set; }

    public PagedResponse<JobListItemResponse> Results { get; private set; } =
        new([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);

    public JobDetailsResponse? Detail { get; private set; }

    public IReadOnlyList<DicomNodeDetails> Nodes => _nodes;

    public string? FlashMessage { get; private set; }

    public string? DisplayMessage => FlashMessage ?? StatusMessage;

    public string SortFieldName { get; private set; } = TransferJobSortField.CreatedAt.ToString();

    public bool SortDescending { get; private set; } = true;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        return IsHtmxRequest ? Partial("_TransfersResults", this) : Page();
    }

    public async Task<IActionResult> OnPostOperateAsync(
        Guid id,
        string? action,
        CancellationToken cancellationToken)
    {
        if (!CanOperate)
        {
            return Forbid();
        }

        IdToken = id.ToString();
        if (!TryParseAction(action, out var operation))
        {
            await LoadAsync(cancellationToken);
            SetOperationError("Error.InvalidQuery", ["action must be Retry, Cancel, Pause or Resume."]);
            return await FailedResponseAsync(StatusCodes.Status400BadRequest);
        }

        var result = await _adminUi.OperateJobAsync(id, operation, Actor, cancellationToken);
        switch (result.Outcome)
        {
            case TransferJobOperationOutcome.Success:
            case TransferJobOperationOutcome.Idempotent:
                {
                    var message = ResolveSuccessKey(operation);
                    if (IsHtmxRequest)
                    {
                        FlashMessage = Localizer[message].Value;
                        ErrorMessage = null;
                        ErrorDetails = [];
                        await LoadAsync(cancellationToken);
                        return Partial("_TransfersResults", this);
                    }

                    SetSuccess(message);
                    return RedirectToCurrentPage();
                }
            case TransferJobOperationOutcome.NotFound:
                {
                    var details = DescribeErrors(result.Message, result.ErrorCode);
                    await LoadAsync(cancellationToken);
                    SetOperationError("Error.NotFound", details);
                    return await FailedResponseAsync(StatusCodes.Status404NotFound);
                }
            default:
                {
                    var details = DescribeErrors(result.Message, result.ErrorCode);
                    await LoadAsync(cancellationToken);
                    SetOperationError("Error.OperationFailed", details);
                    return await FailedResponseAsync(
                        result.Outcome == TransferJobOperationOutcome.Conflict
                            ? StatusCodes.Status409Conflict
                            : StatusCodes.Status400BadRequest);
                }
        }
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
        return Url.Page("/Transfers/Index", values) ?? "/Transfers";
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

    private async Task<IActionResult> FailedResponseAsync(int statusCode)
    {
        Response.StatusCode = IsHtmxRequest ? StatusCodes.Status200OK : statusCode;
        return IsHtmxRequest ? Partial("_TransfersResults", this) : Page();
    }

    private RedirectToPageResult RedirectToCurrentPage()
    {
        var values = BuildRouteValues(Results.Page);
        if (!string.IsNullOrWhiteSpace(IdToken))
        {
            values["id"] = IdToken.Trim();
        }

        return RedirectToPage(values);
    }

    private Dictionary<string, string> BuildRouteValues(int page)
    {
        var values = new Dictionary<string, string?>
        {
            ["status"] = string.IsNullOrWhiteSpace(StatusFilter) ? null : StatusFilter.Trim(),
            ["destinationId"] = string.IsNullOrWhiteSpace(DestinationFilter) ? null : DestinationFilter.Trim(),
            ["objectId"] = string.IsNullOrWhiteSpace(ObjectFilter) ? null : ObjectFilter.Trim(),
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
        _nodes = await _adminUi.ListNodesAsync(cancellationToken);
        var valid = JobApiMapper.TryParseListQuery(
            StatusFilter,
            DestinationFilter,
            ObjectFilter,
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
            Results = new PagedResponse<JobListItemResponse>([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);
            SetOperationError("Error.InvalidQuery", errors);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            Detail = null;
            return;
        }

        var result = await _adminUi.QueryJobsAsync(query, cancellationToken);
        Results = JobApiMapper.ToPagedResponse(result, query);
        Detail = null;

        if (!string.IsNullOrWhiteSpace(IdToken))
        {
            if (Guid.TryParse(IdToken, out var jobId))
            {
                var details = await _adminUi.GetJobAsync(jobId, cancellationToken);
                if (details is not null)
                {
                    Detail = JobApiMapper.ToDetailsResponse(details);
                }
            }

            if (Detail is null)
            {
                SetError("Error.NotFound");
                Response.StatusCode = StatusCodes.Status404NotFound;
            }
        }
    }

    private static bool TryParseAction(string? action, out TransferJobUiAction operation)
    {
        operation = default;
        if (string.IsNullOrWhiteSpace(action))
        {
            return false;
        }

        return Enum.TryParse(action.Trim(), ignoreCase: true, out operation)
            && Enum.IsDefined(operation);
    }

    private static string ResolveSuccessKey(TransferJobUiAction action)
        => action switch
        {
            TransferJobUiAction.Retry => "Message.JobRetried",
            TransferJobUiAction.Cancel => "Message.JobCancelled",
            TransferJobUiAction.Pause => "Message.JobPaused",
            TransferJobUiAction.Resume => "Message.JobResumed",
            _ => "Message.Updated",
        };

    private static List<string> DescribeErrors(string? message, string? errorCode)
    {
        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(message))
        {
            details.Add(message);
        }

        if (!string.IsNullOrWhiteSpace(errorCode))
        {
            details.Add(errorCode);
        }

        return details;
    }
}
