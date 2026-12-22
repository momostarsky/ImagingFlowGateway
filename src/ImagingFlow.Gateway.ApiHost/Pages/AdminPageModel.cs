using ImagingFlow.Gateway.ApiHost.Resources;
using ImagingFlow.Gateway.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace ImagingFlow.Gateway.ApiHost.Pages;

/// <summary>
/// 管理界面页面模型基类：提供基于 ClaimsPrincipal 的权限判断、HTMX 识别与本地化消息辅助。
/// </summary>
public abstract class AdminPageModel : PageModel
{
    public const string HtmxRequestHeader = "HX-Request";

    protected AdminPageModel(IStringLocalizer<SharedResources> localizer)
    {
        Localizer = localizer;
    }

    protected IStringLocalizer<SharedResources> Localizer { get; }

    [TempData]
    public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; set; }

    public IReadOnlyList<string> ErrorDetails { get; set; } = [];

    public bool IsHtmxRequest
        => string.Equals(Request.Headers[HtmxRequestHeader], "true", StringComparison.OrdinalIgnoreCase);

    protected string? ReadPageToken()
    {
        if (Request.Query.TryGetValue("pageNumber", out var queryValue))
        {
            return queryValue.ToString();
        }

        if (Request.HasFormContentType && Request.Form.TryGetValue("pageNumber", out var formValue))
        {
            return formValue.ToString();
        }

        return null;
    }

    public bool CanAdmin => User.IsInRole(GatewayRoles.Admin);

    public bool CanOperate => CanAdmin || User.IsInRole(GatewayRoles.Operator);

    protected string Actor
    {
        get
        {
            var name = User.Identity?.Name;
            return string.IsNullOrWhiteSpace(name) ? "UI" : name.Trim();
        }
    }

    protected void SetSuccess(string messageKey)
    {
        StatusMessage = Localizer[messageKey].Value;
        ErrorMessage = null;
        ErrorDetails = [];
    }

    protected void SetError(string messageKey, IReadOnlyList<string>? details = null)
    {
        ErrorMessage = Localizer[messageKey].Value;
        ErrorDetails = details ?? [];
        StatusMessage = null;
    }

    protected void SetOperationError(string messageKey, IEnumerable<string> details)
    {
        ErrorMessage = Localizer[messageKey].Value;
        ErrorDetails = details.Where(detail => !string.IsNullOrWhiteSpace(detail)).ToArray();
        StatusMessage = null;
    }

    public string CurrentCulture => System.Globalization.CultureInfo.CurrentUICulture.Name;

    public string StatusLabel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var localized = Localizer[$"Status.{value.Trim()}"];
        return localized.ResourceNotFound ? value.Trim() : localized.Value;
    }

    public string StatusBadgeClass(string? status)
    {
        return status?.ToLowerInvariant() switch
        {
            "active" or "completed" or "delivered" or "success" or "succeeded" or "sent" or "routed" or "normal" or "true" => "bg-emerald-100 text-emerald-800",
            "pending" or "queued" or "inprogress" or "running" or "warning" or "paused" or "received" or "retrying" => "bg-amber-100 text-amber-800",
            "failed" or "dead" or "error" or "critical" or "blocked" or "rejected" or "false" or "denied" => "bg-rose-100 text-rose-800",
            _ => "bg-slate-100 text-slate-700",
        };
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{value:0.##} {units[unit]}");
    }

    public string BuildLanguageReturnUrl()
    {
        var path = Request.Path.HasValue ? Request.Path.Value! : "/";
        var query = Request.QueryString.HasValue ? Request.QueryString.Value! : string.Empty;
        var combined = path + query;
        return combined.StartsWith('/') && !combined.StartsWith("//", StringComparison.Ordinal)
            ? combined
            : "/";
    }
}
