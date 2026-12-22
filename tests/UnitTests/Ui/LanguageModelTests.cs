using System.Globalization;
using ImagingFlow.Gateway.ApiHost.Pages;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace ImagingFlow.Gateway.UnitTests.Ui;

/// <summary>
/// 验证语言切换页模型的受支持文化白名单、Cookie 持久化属性与本地跳转保护。
/// </summary>
public sealed class LanguageModelTests
{
    [Fact]
    public void OnPost_SupportedCulture_WritesPersistentCultureCookieAndRedirectsLocally()
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        var model = CreateModel(context);

        var result = model.OnPost("es", "/Nodes?q=abc");

        var redirect = Assert.IsType<LocalRedirectResult>(result);
        Assert.Equal("/Nodes?q=abc", redirect.Url);
        var cookie = Assert.Single(context.Response.Headers.SetCookie);
        Assert.StartsWith($"{LanguageModel.CultureCookieName}=", cookie);
        Assert.Contains("c=es", Uri.UnescapeDataString(cookie!), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OnPost_UnsupportedCulture_DoesNotWriteCookie()
    {
        var context = new DefaultHttpContext();
        var model = CreateModel(context);

        var result = model.OnPost("fr", "/Nodes");

        var redirect = Assert.IsType<LocalRedirectResult>(result);
        Assert.Equal("/Nodes", redirect.Url);
        Assert.Equal(0, context.Response.Headers.SetCookie.Count);
    }

    [Fact]
    public void OnPost_ExternalReturnUrl_FallsBackToIndex()
    {
        var context = new DefaultHttpContext();
        var model = CreateModel(context);

        var result = model.OnPost("en", "https://evil.example/steal");

        Assert.IsType<RedirectToPageResult>(result);
        var cookie = Assert.Single(context.Response.Headers.SetCookie);
        Assert.Contains("c=en", Uri.UnescapeDataString(cookie!), StringComparison.OrdinalIgnoreCase);
    }

    private static LanguageModel CreateModel(HttpContext context)
    {
        var cultures = new[]
        {
            CultureInfo.GetCultureInfo("zh-CN"),
            CultureInfo.GetCultureInfo("en"),
            CultureInfo.GetCultureInfo("es"),
        };
        var options = new RequestLocalizationOptions
        {
            DefaultRequestCulture = new RequestCulture("zh-CN"),
            SupportedCultures = cultures,
            SupportedUICultures = cultures,
        };
        var actionContext = new ActionContext(context, new RouteData(), new PageActionDescriptor());
        return new LanguageModel(Options.Create(options))
        {
            PageContext = new PageContext(actionContext),
            Url = new UrlHelper(actionContext),
        };
    }
}
