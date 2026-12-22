using System.Security.Claims;
using System.Text.Encodings.Web;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using AuthClaimTypes = ImagingFlow.Gateway.Auth.ClaimTypes;

namespace ImagingFlow.Gateway.UnitTests.Auth;

public sealed class AuthorizationPoliciesTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(GatewayRoles.Admin, GatewayPolicies.Admin, true)]
    [InlineData(GatewayRoles.Admin, GatewayPolicies.Operator, true)]
    [InlineData(GatewayRoles.Admin, GatewayPolicies.Reader, true)]
    [InlineData(GatewayRoles.Admin, GatewayPolicies.Auditor, true)]
    [InlineData(GatewayRoles.Operator, GatewayPolicies.Admin, false)]
    [InlineData(GatewayRoles.Operator, GatewayPolicies.Operator, true)]
    [InlineData(GatewayRoles.Operator, GatewayPolicies.Reader, true)]
    [InlineData(GatewayRoles.Operator, GatewayPolicies.Auditor, false)]
    [InlineData(GatewayRoles.ReadOnly, GatewayPolicies.Admin, false)]
    [InlineData(GatewayRoles.ReadOnly, GatewayPolicies.Operator, false)]
    [InlineData(GatewayRoles.ReadOnly, GatewayPolicies.Reader, true)]
    [InlineData(GatewayRoles.ReadOnly, GatewayPolicies.Auditor, false)]
    [InlineData(GatewayRoles.Auditor, GatewayPolicies.Admin, false)]
    [InlineData(GatewayRoles.Auditor, GatewayPolicies.Operator, false)]
    [InlineData(GatewayRoles.Auditor, GatewayPolicies.Reader, true)]
    [InlineData(GatewayRoles.Auditor, GatewayPolicies.Auditor, true)]
    public async Task RolePolicyMatrix_EnforcesLeastPrivilege(string role, string policy, bool expected)
    {
        var authorization = CreateAuthorizationService();
        var principal = SessionAuthentication.CreateUserPrincipal(CreateUser(role));

        var result = await authorization.AuthorizeAsync(principal, resource: null, policy);

        Assert.Equal(expected, result.Succeeded);
    }

    [Theory]
    [InlineData(GatewayPolicies.Admin)]
    [InlineData(GatewayPolicies.Operator)]
    [InlineData(GatewayPolicies.Reader)]
    [InlineData(GatewayPolicies.Auditor)]
    public async Task AnonymousPrincipal_IsRejectedByEveryPolicy(string policy)
    {
        var authorization = CreateAuthorizationService();
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());

        var result = await authorization.AuthorizeAsync(anonymous, resource: null, policy);

        Assert.False(result.Succeeded);
        Assert.NotNull(result.Failure);
    }

    [Fact]
    public async Task ForbiddenResult_WritesAuthorizationDeniedAuditAndPreserves403()
    {
        var sink = new RecordingAuditWriter();
        var handler = CreateHandler(sink, out var provider);
        using (provider)
        {
            var nextCalled = false;
            var context = CreateRequestContext(provider, "POST", "/api/v1/nodes");
            context.User = SessionAuthentication.CreateUserPrincipal(CreateUser(GatewayRoles.ReadOnly));

            await handler.HandleAsync(
                _ => { nextCalled = true; return Task.CompletedTask; },
                context,
                new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(),
                PolicyAuthorizationResult.Forbid());

            Assert.False(nextCalled);
            Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
            var audit = Assert.Single(sink.Entries);
            Assert.Equal("alice", audit.Actor);
            Assert.Equal(AuthAuditActions.AuthorizationDenied, audit.Action);
            Assert.Equal("POST /api/v1/nodes", audit.Resource);
            Assert.Equal(AuditOutcome.Denied, audit.Outcome);
            Assert.Equal(Now, audit.Timestamp);
        }
    }

    [Fact]
    public async Task ForbiddenResult_ForAnonymousUsesAnonymousActor()
    {
        var sink = new RecordingAuditWriter();
        var handler = CreateHandler(sink, out var provider);
        using (provider)
        {
            var context = CreateRequestContext(provider, "DELETE", "/api/v1/auth/users");
            context.User = new ClaimsPrincipal(new ClaimsIdentity());

            await handler.HandleAsync(
                _ => Task.CompletedTask,
                context,
                new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(),
                PolicyAuthorizationResult.Forbid());

            var audit = Assert.Single(sink.Entries);
            Assert.Equal("anonymous", audit.Actor);
            Assert.Equal("DELETE /api/v1/auth/users", audit.Resource);
            Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        }
    }

    [Fact]
    public async Task ForbiddenResult_ContinuesWhenAuditWriteFails()
    {
        var sink = new RecordingAuditWriter { ShouldThrow = true };
        var handler = CreateHandler(sink, out var provider);
        using (provider)
        {
            var context = CreateRequestContext(provider, "POST", "/api/v1/routes");
            context.User = SessionAuthentication.CreateUserPrincipal(CreateUser(GatewayRoles.ReadOnly));

            await handler.HandleAsync(
                _ => Task.CompletedTask,
                context,
                new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(),
                PolicyAuthorizationResult.Forbid());

            Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
            Assert.Empty(sink.Entries);
        }
    }

    [Fact]
    public async Task SuccessfulResult_DoesNotWriteDeniedAuditAndCallsNext()
    {
        var sink = new RecordingAuditWriter();
        var handler = CreateHandler(sink, out var provider);
        using (provider)
        {
            var nextCalled = false;
            var context = CreateRequestContext(provider, "GET", "/api/v1/nodes");

            await handler.HandleAsync(
                _ => { nextCalled = true; return Task.CompletedTask; },
                context,
                new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(),
                PolicyAuthorizationResult.Success());

            Assert.True(nextCalled);
            Assert.Empty(sink.Entries);
        }
    }

    private static IAuthorizationService CreateAuthorizationService()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddGatewayAuthorization();
        var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IAuthorizationService>();
    }

    private static AuditAuthorizationMiddlewareResultHandler CreateHandler(
        RecordingAuditWriter sink,
        out ServiceProvider provider)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthentication("TestScheme")
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("TestScheme", _ => { });
        provider = services.BuildServiceProvider();
        var clock = new MutableTimeProvider(Now);
        return new AuditAuthorizationMiddlewareResultHandler(
            new AuditAuthWriter(sink, clock),
            NullLogger<AuditAuthorizationMiddlewareResultHandler>.Instance);
    }

    private static DefaultHttpContext CreateRequestContext(IServiceProvider provider, string method, string path)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = provider,
        };
        context.Request.Method = method;
        context.Request.Path = path;
        return context;
    }

    private static AppUserRecord CreateUser(string role)
    {
        return new AppUserRecord(
            Guid.NewGuid(),
            "alice",
            "hash",
            role,
            Enabled: true,
            FailedLoginAttempts: 0,
            LockedUntil: null,
            LastLoginAt: null,
            MustChangePassword: false,
            CreatedAt: Now);
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            => Task.FromResult(AuthenticateResult.NoResult());

        protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }
    }
}

public sealed class SessionAuthenticationTests
{
    [Fact]
    public void AddGatewayAuthentication_ConfiguresSecureCookie()
    {
        var options = new AuthOptions
        {
            CookieName = "custom.session",
            SessionHours = 12,
        };

        using var provider = BuildProvider(options, useHttps: true);
        var cookie = GetCookieOptions(provider);

        Assert.Equal("custom.session", cookie.Cookie.Name);
        Assert.True(cookie.Cookie.HttpOnly);
        Assert.Equal(SameSiteMode.Strict, cookie.Cookie.SameSite);
        Assert.Equal(CookieSecurePolicy.Always, cookie.Cookie.SecurePolicy);
        Assert.Equal(TimeSpan.FromHours(12), cookie.ExpireTimeSpan);
        Assert.False(cookie.SlidingExpiration);
        Assert.Equal("/login", cookie.LoginPath.Value);
        Assert.Equal("/login", cookie.AccessDeniedPath.Value);
    }

    [Fact]
    public void AddGatewayAuthentication_UsesSameAsRequestWhenHttpOnly()
    {
        using var provider = BuildProvider(new AuthOptions(), useHttps: false);
        var cookie = GetCookieOptions(provider);

        Assert.Equal(CookieSecurePolicy.SameAsRequest, cookie.Cookie.SecurePolicy);
    }

    [Fact]
    public async Task CookieEvents_ChallengeApiWith401AndRedirectPages()
    {
        using var provider = BuildProvider(new AuthOptions(), useHttps: false);
        var cookie = GetCookieOptions(provider);
        var scheme = new AuthenticationScheme(
            AuthenticationSchemes.Cookies,
            AuthenticationSchemes.Cookies,
            typeof(CookieAuthenticationHandler));

        var apiContext = new DefaultHttpContext();
        apiContext.Request.Path = "/api/v1/nodes";
        await cookie.Events.OnRedirectToLogin(
            new RedirectContext<CookieAuthenticationOptions>(
                apiContext,
                scheme,
                cookie,
                new AuthenticationProperties(),
                "/login?ReturnUrl=%2Fapi%2Fv1%2Fnodes"));
        Assert.Equal(StatusCodes.Status401Unauthorized, apiContext.Response.StatusCode);
        Assert.Equal(string.Empty, apiContext.Response.Headers.Location.ToString());

        var pageContext = new DefaultHttpContext();
        pageContext.Request.Path = "/dashboard";
        await cookie.Events.OnRedirectToLogin(
            new RedirectContext<CookieAuthenticationOptions>(
                pageContext,
                scheme,
                cookie,
                new AuthenticationProperties(),
                "/login?ReturnUrl=%2Fdashboard"));
        Assert.Equal(StatusCodes.Status302Found, pageContext.Response.StatusCode);
        Assert.Equal("/login?ReturnUrl=%2Fdashboard", pageContext.Response.Headers.Location.ToString());

        var deniedContext = new DefaultHttpContext();
        deniedContext.Request.Path = "/api/v1/nodes";
        await cookie.Events.OnRedirectToAccessDenied(
            new RedirectContext<CookieAuthenticationOptions>(
                deniedContext,
                scheme,
                cookie,
                new AuthenticationProperties(),
                "/login"));
        Assert.Equal(StatusCodes.Status403Forbidden, deniedContext.Response.StatusCode);
    }

    [Fact]
    public void PolicyScheme_SelectsApiKeyWhenHeaderPresentAndCookieOtherwise()
    {
        using var provider = BuildProvider(new AuthOptions(), useHttps: false);
        var schemeOptions = provider.GetRequiredService<IOptionsMonitor<PolicySchemeOptions>>()
            .Get(AuthenticationSchemes.Gateway);

        Assert.NotNull(schemeOptions.ForwardDefaultSelector);
        var context = new DefaultHttpContext();
        Assert.Equal(AuthenticationSchemes.Cookies, schemeOptions.ForwardDefaultSelector!(context));

        context.Request.Headers[ApiKeyAuthenticationHandler.HeaderName] = "ifg_ABCDEFGH_secret";
        Assert.Equal(AuthenticationSchemes.ApiKey, schemeOptions.ForwardDefaultSelector!(context));

        context.Request.Headers[ApiKeyAuthenticationHandler.HeaderName] = "   ";
        Assert.Equal(AuthenticationSchemes.Cookies, schemeOptions.ForwardDefaultSelector!(context));
    }

    [Fact]
    public void CreateUserPrincipal_MapsClaims()
    {
        var user = new AppUserRecord(
            Guid.NewGuid(),
            "alice",
            "hash",
            GatewayRoles.Operator,
            true,
            0,
            null,
            null,
            MustChangePassword: true,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        var principal = SessionAuthentication.CreateUserPrincipal(user);

        var identity = Assert.IsType<ClaimsIdentity>(principal.Identity);
        Assert.Equal(AuthenticationSchemes.Cookies, identity.AuthenticationType);
        Assert.Equal("alice", identity.Name);
        Assert.Equal(user.Id.ToString(), principal.FindFirst(AuthClaimTypes.UserId)?.Value);
        Assert.Equal("alice", principal.FindFirst(AuthClaimTypes.UserName)?.Value);
        Assert.Equal(GatewayRoles.Operator, principal.FindFirst(AuthClaimTypes.Role)?.Value);
        Assert.Equal("true", principal.FindFirst(AuthClaimTypes.MustChangePassword)?.Value);
        Assert.Null(principal.FindFirst(AuthClaimTypes.TokenId));

        var withoutChange = SessionAuthentication.CreateUserPrincipal(user with { MustChangePassword = false });
        Assert.Equal("false", withoutChange.FindFirst(AuthClaimTypes.MustChangePassword)?.Value);
    }

    [Fact]
    public void CreateTokenPrincipal_MapsClaims()
    {
        var token = new ApiTokenRecord(
            Guid.NewGuid(),
            "ci-token",
            "ABCDEFGH",
            "salt",
            "hash",
            GatewayRoles.Auditor,
            null,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            null,
            false,
            null);

        var principal = SessionAuthentication.CreateTokenPrincipal(token);

        var identity = Assert.IsType<ClaimsIdentity>(principal.Identity);
        Assert.Equal(AuthenticationSchemes.ApiKey, identity.AuthenticationType);
        Assert.Equal("ci-token", identity.Name);
        Assert.Equal(token.Id.ToString(), principal.FindFirst(AuthClaimTypes.TokenId)?.Value);
        Assert.Equal(GatewayRoles.Auditor, principal.FindFirst(AuthClaimTypes.Role)?.Value);
        Assert.Null(principal.FindFirst(AuthClaimTypes.UserId));
        Assert.Null(principal.FindFirst(AuthClaimTypes.MustChangePassword));
    }

    [Fact]
    public void Principals_RejectNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => SessionAuthentication.CreateUserPrincipal(null!));
        Assert.Throws<ArgumentNullException>(() => SessionAuthentication.CreateTokenPrincipal(null!));
    }

    private static ServiceProvider BuildProvider(AuthOptions options, bool useHttps)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddGatewayAuthentication(options, useHttps);
        return services.BuildServiceProvider();
    }

    private static CookieAuthenticationOptions GetCookieOptions(IServiceProvider provider)
    {
        return provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(AuthenticationSchemes.Cookies);
    }
}

public sealed class AuthOptionsValidatorTests
{
    [Fact]
    public void Validate_AcceptsDefaultAndConfiguredBootstrapOptions()
    {
        Assert.Empty(AuthOptionsValidator.Validate(new AuthOptions()));
        Assert.Empty(AuthOptionsValidator.Validate(new AuthOptions
        {
            BootstrapAdminUser = "admin",
            BootstrapAdminPasswordHash = "hash",
            SessionHours = 24,
            LockoutMaxAttempts = 10,
            LockoutMinutes = 30,
        }));
    }

    [Fact]
    public void Validate_RejectsOutOfRangeAndInvalidValues()
    {
        var errors = AuthOptionsValidator.Validate(new AuthOptions
        {
            SessionHours = 0,
            CookieName = " ",
            KeyRingRelativePath = " ",
            LockoutMaxAttempts = 0,
            LockoutMinutes = 0,
            BootstrapAdminUser = "admin",
        });

        Assert.Equal(6, errors.Count);
        Assert.Contains(errors, error => error.Contains("SessionHours", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("CookieName", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("KeyRingRelativePath", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("LockoutMaxAttempts", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("LockoutMinutes", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("BootstrapAdminUser", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_RejectsUpperBoundsAndRootedKeyRing()
    {
        var errors = AuthOptionsValidator.Validate(new AuthOptions
        {
            SessionHours = 721,
            KeyRingRelativePath = "/etc/keys",
            LockoutMaxAttempts = 101,
            LockoutMinutes = 1441,
            BootstrapAdminPasswordHash = "hash",
        });

        Assert.Equal(5, errors.Count);
        Assert.Contains(errors, error => error.Contains("relative path", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ThrowsForNullOptions()
    {
        Assert.Throws<ArgumentNullException>(() => AuthOptionsValidator.Validate(null!));
    }
}
