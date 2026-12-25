using ImagingFlow.Gateway.Core.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Auth;

public static class GatewayRoles
{
    public const string Admin = "admin";
    public const string Operator = "operator";
    public const string ReadOnly = "readonly";
    public const string Auditor = "auditor";
    public const string ResearchExporter = "research_exporter";

    public static IReadOnlyList<string> All { get; } =
    [
        Admin,
        Operator,
        ReadOnly,
        Auditor,
        ResearchExporter,
    ];

    public static bool IsValid(string? role)
    {
        return !string.IsNullOrWhiteSpace(role)
            && All.Contains(role, StringComparer.Ordinal);
    }
}

public static class GatewayPolicies
{
    public const string Admin = "Admin";
    public const string Operator = "Operator";
    public const string Reader = "Reader";
    public const string Auditor = "Auditor";
    public const string ResearchExporter = "ResearchExporter";
}

public static class AuthorizationPolicies
{
    public static IServiceCollection AddGatewayAuthorization(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddAuthorization(options =>
        {
            options.AddPolicy(
                GatewayPolicies.Admin,
                policy => policy
                    .RequireAuthenticatedUser()
                    .RequireRole(GatewayRoles.Admin));

            options.AddPolicy(
                GatewayPolicies.Operator,
                policy => policy
                    .RequireAuthenticatedUser()
                    .RequireRole(GatewayRoles.Admin, GatewayRoles.Operator));

            options.AddPolicy(
                GatewayPolicies.Reader,
                policy => policy
                    .RequireAuthenticatedUser()
                    .RequireRole(
                        GatewayRoles.Admin,
                        GatewayRoles.Operator,
                        GatewayRoles.ReadOnly,
                        GatewayRoles.Auditor));

            options.AddPolicy(
                GatewayPolicies.Auditor,
                policy => policy
                    .RequireAuthenticatedUser()
                    .RequireRole(GatewayRoles.Admin, GatewayRoles.Auditor));

            options.AddPolicy(
                GatewayPolicies.ResearchExporter,
                policy => policy
                    .RequireAuthenticatedUser()
                    .RequireRole(GatewayRoles.Admin, GatewayRoles.ResearchExporter));
        });

        services.AddSingleton<IAuthorizationMiddlewareResultHandler, AuditAuthorizationMiddlewareResultHandler>();

        return services;
    }
}

public sealed class AuditAuthorizationMiddlewareResultHandler : IAuthorizationMiddlewareResultHandler
{
    private static readonly Action<ILogger, Exception?> LogAuditWriteFailed = LoggerMessage.Define(
        LogLevel.Warning,
        new EventId(4001, nameof(LogAuditWriteFailed)),
        "写入授权拒绝审计失败。");

    private readonly AuthorizationMiddlewareResultHandler _inner = new();
    private readonly AuditAuthWriter _audit;
    private readonly ILogger<AuditAuthorizationMiddlewareResultHandler> _logger;

    public AuditAuthorizationMiddlewareResultHandler(
        AuditAuthWriter audit,
        ILogger<AuditAuthorizationMiddlewareResultHandler> logger)
    {
        _audit = audit;
        _logger = logger;
    }

    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden)
        {
            var actor = context.User.Identity?.IsAuthenticated == true
                ? context.User.Identity.Name
                : null;

            try
            {
                await _audit.WriteAsync(
                    actor ?? "anonymous",
                    AuthAuditActions.AuthorizationDenied,
                    $"{context.Request.Method} {context.Request.Path}",
                    AuditOutcome.Denied,
                    context.RequestAborted);
            }
            catch (Exception exception)
            {
                LogAuditWriteFailed(_logger, exception);
            }
        }

        await _inner.HandleAsync(next, context, policy, authorizeResult);
    }
}
