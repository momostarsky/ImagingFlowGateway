using System.Text.Encodings.Web;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ImagingFlow.Gateway.UnitTests.Auth;

public sealed class ApiKeyAuthenticationHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AuthenticateAsync_ReturnsNoResultWhenHeaderMissingOrBlank()
    {
        var (_, tokenService) = CreateServices();
        var missingContext = new DefaultHttpContext();
        var missingHandler = CreateHandler(tokenService, missingContext);

        var missing = await missingHandler.AuthenticateAsync();

        Assert.False(missing.Succeeded);
        Assert.Null(missing.Principal);
        Assert.Null(missing.Failure);

        var blankContext = new DefaultHttpContext();
        blankContext.Request.Headers[ApiKeyAuthenticationHandler.HeaderName] = "   ";
        var blankHandler = CreateHandler(tokenService, blankContext);

        var blank = await blankHandler.AuthenticateAsync();

        Assert.False(blank.Succeeded);
        Assert.Null(blank.Principal);
        Assert.Null(blank.Failure);
    }

    [Fact]
    public async Task AuthenticateAsync_FailsForInvalidToken()
    {
        var (_, tokenService) = CreateServices();
        var context = new DefaultHttpContext();
        context.Request.Headers[ApiKeyAuthenticationHandler.HeaderName] = "ifg_INVALID_TOKEN";
        var handler = CreateHandler(tokenService, context);

        var result = await handler.AuthenticateAsync();

        Assert.False(result.Succeeded);
        Assert.Null(result.Principal);
        Assert.NotNull(result.Failure);
        Assert.Contains("Invalid API token.", result.Failure!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AuthenticateAsync_SucceedsForValidTokenAndMapsClaims()
    {
        var (store, tokenService) = CreateServices();
        var issued = await tokenService.CreateTokenAsync("admin", "ci-token", GatewayRoles.Operator, null);
        var context = new DefaultHttpContext();
        context.Request.Headers[ApiKeyAuthenticationHandler.HeaderName] = issued.RawToken;
        var handler = CreateHandler(tokenService, context);

        var result = await handler.AuthenticateAsync();

        Assert.True(result.Succeeded);
        var principal = Assert.IsType<System.Security.Claims.ClaimsPrincipal>(result.Principal);
        var identity = Assert.IsType<System.Security.Claims.ClaimsIdentity>(principal.Identity);
        Assert.Equal(AuthenticationSchemes.ApiKey, identity.AuthenticationType);
        Assert.Equal("ci-token", identity.Name);
        Assert.Equal(GatewayRoles.Operator, principal.FindFirst(ClaimTypes.Role)?.Value);
        Assert.Equal(store.Tokens[0].Id.ToString(), principal.FindFirst(ClaimTypes.TokenId)?.Value);
        Assert.Equal(Now, store.Tokens[0].LastUsedAt);
    }

    [Fact]
    public async Task AuthenticateAsync_FailsForRevokedToken()
    {
        var (store, tokenService) = CreateServices();
        var issued = await tokenService.CreateTokenAsync("admin", "ci-token", GatewayRoles.Operator, null);
        await tokenService.RevokeTokenAsync("admin", store.Tokens[0].Id);
        var context = new DefaultHttpContext();
        context.Request.Headers[ApiKeyAuthenticationHandler.HeaderName] = issued.RawToken;
        var handler = CreateHandler(tokenService, context);

        var result = await handler.AuthenticateAsync();

        Assert.False(result.Succeeded);
        Assert.Null(result.Principal);
        Assert.NotNull(result.Failure);
    }

    [Fact]
    public async Task ChallengeAndForbidden_ReturnExpectedStatusCodes()
    {
        var (_, tokenService) = CreateServices();
        var context = new DefaultHttpContext();
        var handler = CreateHandler(tokenService, context);

        await handler.ChallengeAsync(new AuthenticationProperties());
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Equal("ApiKey", context.Response.Headers.WWWAuthenticate.ToString());

        await handler.ForbidAsync(new AuthenticationProperties());
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    private static (InMemoryAuthStore Store, TokenService TokenService) CreateServices()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        var clock = new MutableTimeProvider(Now);
        var tokenService = new TokenService(store, new AuditAuthWriter(sink, clock), clock);
        return (store, tokenService);
    }

    private static ApiKeyAuthenticationHandler CreateHandler(TokenService tokenService, DefaultHttpContext context)
    {
        var monitor = new StaticOptionsMonitor<AuthenticationSchemeOptions>(new AuthenticationSchemeOptions());
        var handler = new ApiKeyAuthenticationHandler(
            monitor,
            NullLoggerFactory.Instance,
            UrlEncoder.Default,
            tokenService);
        var scheme = new AuthenticationScheme(
            AuthenticationSchemes.ApiKey,
            AuthenticationSchemes.ApiKey,
            typeof(ApiKeyAuthenticationHandler));
        handler.InitializeAsync(scheme, context).GetAwaiter().GetResult();
        return handler;
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
