using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ImagingFlow.Gateway.ApiHost.Pages;

/// <summary>
/// 界面登出页模型：仅接受带防跨站令牌的 POST。
/// </summary>
[Authorize]
public sealed class LogoutModel : PageModel
{
    private readonly AuditAuthWriter _auditWriter;

    public LogoutModel(AuditAuthWriter auditWriter)
    {
        _auditWriter = auditWriter;
    }

    public IActionResult OnGet() => RedirectToPage("/Index");

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var userName = User.Identity?.Name;
        await _auditWriter.WriteAsync(
            userName ?? "anonymous",
            AuthAuditActions.Logout,
            $"user:{userName ?? "unknown"}",
            AuditOutcome.Success,
            cancellationToken);
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Redirect("/login");
    }
}
