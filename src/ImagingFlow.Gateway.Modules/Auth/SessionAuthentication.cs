using System.Security.Claims;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ImagingFlow.Gateway.Auth;

public static class AuthenticationSchemes
{
    public const string Gateway = "Gateway";
    public const string ApiKey = "ApiKey";
    public const string Cookies = CookieAuthenticationDefaults.AuthenticationScheme;
}

public static class SessionAuthentication
{
    public static IServiceCollection AddGatewayAuthentication(
        this IServiceCollection services,
        AuthOptions options,
        bool useHttps)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        services
            .AddAuthentication(AuthenticationSchemes.Gateway)
            .AddPolicyScheme(AuthenticationSchemes.Gateway, "Gateway Authentication", scheme =>
            {
                scheme.ForwardDefaultSelector = context =>
                {
                    var apiKeyValues = context.Request.Headers[ApiKeyAuthenticationHandler.HeaderName];
                    return apiKeyValues.Count > 0 && !string.IsNullOrWhiteSpace(apiKeyValues.ToString())
                        ? AuthenticationSchemes.ApiKey
                        : AuthenticationSchemes.Cookies;
                };
            })
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
                AuthenticationSchemes.ApiKey,
                _ => { })
            .AddCookie(AuthenticationSchemes.Cookies, cookie =>
            {
                cookie.Cookie.Name = options.CookieName;
                cookie.Cookie.HttpOnly = true;
                cookie.Cookie.SameSite = SameSiteMode.Strict;
                cookie.Cookie.SecurePolicy = useHttps
                    ? CookieSecurePolicy.Always
                    : CookieSecurePolicy.SameAsRequest;
                cookie.LoginPath = "/login";
                cookie.AccessDeniedPath = "/login";
                cookie.ExpireTimeSpan = TimeSpan.FromHours(options.SessionHours);
                cookie.SlidingExpiration = false;
                cookie.Events = new CookieAuthenticationEvents
                {
                    OnRedirectToLogin = context =>
                    {
                        if (context.Request.Path.StartsWithSegments("/api"))
                        {
                            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            return Task.CompletedTask;
                        }

                        context.Response.Redirect(context.RedirectUri);
                        return Task.CompletedTask;
                    },
                    OnRedirectToAccessDenied = context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return Task.CompletedTask;
                    },
                };
            });

        return services;
    }

    public static ClaimsPrincipal CreateUserPrincipal(AppUserRecord user)
    {
        ArgumentNullException.ThrowIfNull(user);

        var claims = new List<Claim>
        {
            new(ClaimTypes.UserId, user.Id.ToString()),
            new(ClaimTypes.UserName, user.UserName),
            new(ClaimTypes.Role, user.Role),
            new(ClaimTypes.MustChangePassword, user.MustChangePassword ? "true" : "false"),
        };

        var identity = new ClaimsIdentity(
            claims,
            AuthenticationSchemes.Cookies,
            ClaimTypes.UserName,
            ClaimTypes.Role);

        return new ClaimsPrincipal(identity);
    }

    public static ClaimsPrincipal CreateTokenPrincipal(ApiTokenRecord token)
    {
        ArgumentNullException.ThrowIfNull(token);

        var claims = new List<Claim>
        {
            new(ClaimTypes.TokenId, token.Id.ToString()),
            new(ClaimTypes.UserName, token.Name),
            new(ClaimTypes.Role, token.Role),
        };

        var identity = new ClaimsIdentity(
            claims,
            AuthenticationSchemes.ApiKey,
            ClaimTypes.UserName,
            ClaimTypes.Role);

        return new ClaimsPrincipal(identity);
    }
}
