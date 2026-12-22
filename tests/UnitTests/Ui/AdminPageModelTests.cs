using System.Globalization;
using System.Security.Claims;
using ImagingFlow.Gateway.ApiHost.Pages;
using ImagingFlow.Gateway.ApiHost.Resources;
using ImagingFlow.Gateway.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using ClaimTypes = System.Security.Claims.ClaimTypes;

namespace ImagingFlow.Gateway.UnitTests.Ui;

/// <summary>
/// 验证管理界面页面模型基类的展示辅助、权限判断与安全跳转逻辑。
/// </summary>
public sealed class AdminPageModelTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1 KiB")]
    [InlineData(1536, "1.5 KiB")]
    [InlineData(1048576, "1 MiB")]
    [InlineData(-5, "0 B")]
    public void FormatBytes_UsesBinaryUnits(long bytes, string expected)
    {
        Assert.Equal(expected, AdminPageModel.FormatBytes(bytes));
    }

    [Theory]
    [InlineData("active", "bg-emerald-100 text-emerald-800")]
    [InlineData("Pending", "bg-amber-100 text-amber-800")]
    [InlineData("failed", "bg-rose-100 text-rose-800")]
    [InlineData("unknown", "bg-slate-100 text-slate-700")]
    [InlineData(null, "bg-slate-100 text-slate-700")]
    public void StatusBadgeClass_MapsKnownAndUnknownStatuses(string? status, string expected)
    {
        var model = CreateModel();

        Assert.Equal(expected, model.StatusBadgeClass(status));
    }

    [Fact]
    public void StatusLabel_UsesLocalizerAndFallsBackToRawValue()
    {
        var model = CreateModel();

        Assert.Equal("localized:Status.Failed", model.StatusLabel("Failed"));
        Assert.Equal("raw-value", model.StatusLabel("raw-value"));
        Assert.Equal(string.Empty, model.StatusLabel("   "));
    }

    [Fact]
    public void Permissions_AreDerivedFromRoles()
    {
        var admin = CreateModel([GatewayRoles.Admin]);
        var @operator = CreateModel([GatewayRoles.Operator]);
        var reader = CreateModel([GatewayRoles.ReadOnly]);
        var auditor = CreateModel([GatewayRoles.Auditor]);

        Assert.True(admin.CanAdmin);
        Assert.True(admin.CanOperate);
        Assert.False(@operator.CanAdmin);
        Assert.True(@operator.CanOperate);
        Assert.False(reader.CanAdmin);
        Assert.False(reader.CanOperate);
        Assert.False(auditor.CanAdmin);
        Assert.False(auditor.CanOperate);
    }

    [Fact]
    public void IsHtmxRequest_IsCaseInsensitiveAndRequiresTrue()
    {
        var model = CreateModel();

        model.HttpContext.Request.Headers[AdminPageModel.HtmxRequestHeader] = "TRUE";
        Assert.True(model.IsHtmxRequest);

        model.HttpContext.Request.Headers[AdminPageModel.HtmxRequestHeader] = "false";
        Assert.False(model.IsHtmxRequest);
    }

    [Theory]
    [InlineData("/Nodes", "?q=abc", "/Nodes?q=abc")]
    [InlineData("/Logs", "?page=2", "/Logs?page=2")]
    public void BuildLanguageReturnUrl_AllowsLocalUrls(string path, string query, string expected)
    {
        var model = CreateModel();
        model.HttpContext.Request.Path = path;
        model.HttpContext.Request.QueryString = new QueryString(query);

        Assert.Equal(expected, model.BuildLanguageReturnUrl());
    }

    [Fact]
    public void BuildLanguageReturnUrl_RejectsProtocolRelativeUrls()
    {
        var model = CreateModel();
        model.HttpContext.Request.Path = "//evil.example/steal";
        Assert.Equal("/", model.BuildLanguageReturnUrl());
    }

    [Fact]
    public void Actor_FallsBackToUiWhenIdentityMissing()
    {
        var model = CreateModel();
        Assert.Equal("UI", model.ActorValue);

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "admin")],
            "Test");
        model.HttpContext.User = new ClaimsPrincipal(identity);
        Assert.Equal("admin", model.ActorValue);
    }

    private static TestPageModel CreateModel(string[]? roles = null)
    {
        var context = new DefaultHttpContext();
        if (roles is not null)
        {
            var claims = roles.Select(role => new Claim(ClaimTypes.Role, role));
            context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
        }

        var routeData = new RouteData();
        var actionContext = new ActionContext(context, routeData, new PageActionDescriptor());
        var model = new TestPageModel(new PrefixLocalizer<SharedResources>());
        model.PageContext = new PageContext(actionContext);
        return model;
    }

    private sealed class TestPageModel(IStringLocalizer<SharedResources> localizer)
        : AdminPageModel(localizer)
    {
        public string ActorValue => Actor;
    }

    private sealed class PrefixLocalizer<T> : IStringLocalizer<T>
    {
        public LocalizedString this[string name]
            => new(name, $"localized:{name}", resourceNotFound: !name.StartsWith("Status.", StringComparison.Ordinal) || name == "Status.raw-value");

        public LocalizedString this[string name, params object[] arguments]
            => new(name, $"localized:{string.Format(CultureInfo.InvariantCulture, name, arguments)}");

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures)
            => [];
    }
}
