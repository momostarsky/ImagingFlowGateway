using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace ImagingFlow.Gateway.ApiHost.Pages;

/// <summary>
/// 语言切换页模型：仅接受 POST，并通过受支持文化白名单写入本地化 Cookie。
/// </summary>
[Authorize(Policy = GatewayPolicies.Reader)]
public sealed class LanguageModel(IOptions<RequestLocalizationOptions> localizationOptions) : PageModel
{
    public const string CultureCookieName = ".ImagingFlowGatway.Culture";

    public IActionResult OnGet() => RedirectToPage("/Index");

    public IActionResult OnPost(string? culture, string? returnUrl)
    {
        var supported = localizationOptions.Value.SupportedCultures ?? [];
        var matched = supported.FirstOrDefault(item =>
            string.Equals(item.Name, culture?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (matched is not null)
        {
            var cookieValue = CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(matched.Name));
            Response.Cookies.Append(
                CultureCookieName,
                cookieValue,
                new CookieOptions
                {
                    HttpOnly = true,
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = Request.IsHttps,
                    Path = "/",
                    Expires = DateTimeOffset.UtcNow.AddYears(1),
                });
        }

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }

        return RedirectToPage("/Index");
    }
}
