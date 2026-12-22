using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.ApiHost;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Hosting;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.Infrastructure.Hosting;
using ImagingFlow.Gateway.Jobs;
using ImagingFlow.Gateway.Lifecycle;
using ImagingFlow.Gateway.Nodes;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Routing;
using ImagingFlow.Gateway.Storage;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var descriptor = GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Api, builder.Configuration);
var databaseOptions = GatewayHostConfiguration.BindDatabaseOptions(builder.Configuration);
var storageOptions = GatewayHostConfiguration.BindStorageOptions(builder.Configuration);
var dicomOptions = GatewayHostConfiguration.BindDicomOptions(builder.Configuration);
var authOptions = GatewayHostConfiguration.BindAuthOptions(builder.Configuration);
if (descriptor.ListenUrl is not null)
{
    builder.WebHost.UseUrls(descriptor.ListenUrl.ToString());
}

builder.Services.AddSingleton(descriptor);
builder.Services.AddSingleton(descriptor.Options);
builder.Services.AddSingleton(databaseOptions);
builder.Services.AddSingleton(dicomOptions);
builder.Services.AddSingleton(storageOptions);
builder.Services.AddSingleton(authOptions);

builder.Services.AddDbContextFactory<GatewayDbContext>(
    options => options.UseGatewayPostgres(databaseOptions.ConnectionString));
builder.Services.AddSingleton(services => new SpoolLayout(services.GetRequiredService<GatewayOptions>().DataRootPath));
builder.Services.AddSingleton<StorageVolumeStore>();
builder.Services.AddSingleton<IStorageVolumeStore>(services => services.GetRequiredService<StorageVolumeStore>());
builder.Services.AddSingleton<IStorageProtectionEventQueryStore, StorageProtectionEventStore>();
builder.Services.AddSingleton<IStorageProtectionEventWriter, StorageProtectionEventWriter>();
builder.Services.AddSingleton<IAuditEventWriter, AuditEventWriter>();
builder.Services.AddSingleton<IAuthStore, AuthStore>();
builder.Services.AddSingleton<AuditAuthWriter>();
builder.Services.AddSingleton<UserService>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<IStoragePolicyStore, StoragePolicyStore>();
builder.Services.AddSingleton<ICleanupFactProvider, CleanupFactStore>();
builder.Services.AddSingleton<CleanupJobStore>();
builder.Services.AddSingleton<ICleanupJobRepository>(services => services.GetRequiredService<CleanupJobStore>());
builder.Services.AddSingleton<CleanupCandidateCalculator>();
builder.Services.AddSingleton<CleanupDryRunService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<INodeStore, DicomNodeStore>();
builder.Services.AddSingleton<INodeRegistry, NodeRegistry>();
builder.Services.AddSingleton<IDicomEchoScu, DicomEchoScu>();
builder.Services.AddSingleton<ITransferJobTransitionStore, TransferJobTransitionStore>();
builder.Services.AddSingleton<ITransferJobTransitionService, TransferJobTransitionService>();
builder.Services.AddSingleton<ITransferJobPauseStore, JobPauseStore>();
builder.Services.AddSingleton<ITransferJobQueryService, TransferJobQueryStore>();
builder.Services.AddSingleton<ITransferJobOperations, TransferJobOperations>();
builder.Services.AddSingleton<RouteRuleStore>();
builder.Services.AddSingleton<IRouteRuleRepository>(services => services.GetRequiredService<RouteRuleStore>());
builder.Services.AddSingleton<IRouteRuleService, RouteRuleService>();
builder.Services.AddSingleton<IDicomObjectQueryService, DicomObjectQueryStore>();

var useHttps = descriptor.ListenUrl?.Scheme == Uri.UriSchemeHttps;
var keysDirectory = Path.GetFullPath(
    Path.Combine(descriptor.Options.DataRootPath, authOptions.KeyRingRelativePath));
Directory.CreateDirectory(keysDirectory);
builder.Services.AddDataProtection()
    .SetApplicationName("ImagingFlow.Gateway")
    .PersistKeysToFileSystem(new DirectoryInfo(keysDirectory));
builder.Services.AddGatewayAuthentication(authOptions, useHttps);
builder.Services.AddGatewayAuthorization();

var app = builder.Build();

var listenUrl = descriptor.ListenUrl?.ToString() ?? string.Empty;
ApiHostLog.Starting(
    app.Logger,
    descriptor.ServiceName,
    descriptor.Options.InstanceName,
    listenUrl);

if (await app.Services.GetRequiredService<UserService>().BootstrapAdminAsync())
{
    ApiHostLog.BootstrapAdminCreated(app.Logger);
}

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => Results.Ok(new
{
    service = descriptor.ServiceName,
    instance = descriptor.Options.InstanceName,
    environment = descriptor.Options.EnvironmentName,
}));
app.MapGet("/health/live", () => Results.Ok(new { status = "ok", service = descriptor.ServiceName }));
app.MapGet("/health/ready", () => Results.Ok(new { status = "ready", service = descriptor.ServiceName }));

app.MapGet("/login", () => Results.Text(
    AuthPageRenderer.RenderLogin(),
    "text/html; charset=utf-8")).AllowAnonymous();

app.MapPost("/login", async (
    HttpContext httpContext,
    UserService userService,
    CancellationToken cancellationToken) =>
{
    if (!httpContext.Request.HasFormContentType)
    {
        return Results.Text(
            AuthPageRenderer.RenderLogin("请求格式无效。"),
            "text/html; charset=utf-8",
            statusCode: StatusCodes.Status400BadRequest);
    }

    var form = await httpContext.Request.ReadFormAsync(cancellationToken);
    var result = await userService.AuthenticateAsync(
        form["username"].ToString(),
        form["password"].ToString(),
        cancellationToken);

    if (!result.Succeeded || result.User is null)
    {
        return Results.Text(
            AuthPageRenderer.RenderLogin("用户名或密码错误，或账户已被禁用/锁定。"),
            "text/html; charset=utf-8",
            statusCode: StatusCodes.Status401Unauthorized);
    }

    var principal = SessionAuthentication.CreateUserPrincipal(result.User);
    await httpContext.SignInAsync(
        AuthenticationSchemes.Cookies,
        principal,
        new AuthenticationProperties { IsPersistent = false });
    return Results.Redirect("/");
}).AllowAnonymous();

app.MapPost("/logout", async (
    HttpContext httpContext,
    AuditAuthWriter auditWriter,
    CancellationToken cancellationToken) =>
{
    var userName = httpContext.User.Identity?.IsAuthenticated == true
        ? httpContext.User.Identity.Name
        : null;
    await auditWriter.WriteAsync(
        userName ?? "anonymous",
        AuthAuditActions.Logout,
        $"user:{userName ?? "unknown"}",
        AuditOutcome.Success,
        cancellationToken);
    await httpContext.SignOutAsync(AuthenticationSchemes.Cookies);
    return Results.Redirect("/login");
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapGet("/api/v1/auth/me", (HttpContext httpContext) =>
{
    var identity = httpContext.User.Identity;
    var mustChangePassword = string.Equals(
        httpContext.User.FindFirst(ClaimTypes.MustChangePassword)?.Value,
        "true",
        StringComparison.OrdinalIgnoreCase);

    return Results.Ok(new
    {
        userName = identity?.Name ?? string.Empty,
        role = httpContext.User.FindFirst(ClaimTypes.Role)?.Value ?? string.Empty,
        authenticationMethod = identity?.AuthenticationType ?? string.Empty,
        tokenId = httpContext.User.FindFirst(ClaimTypes.TokenId)?.Value,
        mustChangePassword,
    });
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapGet("/api/v1/auth/users", async (
    UserService userService,
    CancellationToken cancellationToken) =>
{
    var users = await userService.ListUsersAsync(cancellationToken);
    return Results.Ok(users.Select(ToUserResponse).ToArray());
}).RequireAuthorization(GatewayPolicies.Admin);

app.MapPost("/api/v1/auth/users", async (
    CreateUserRequest request,
    HttpContext httpContext,
    UserService userService,
    CancellationToken cancellationToken) =>
{
    var result = await userService.CreateUserAsync(
        ResolveActor(httpContext),
        request.UserName,
        request.Password,
        request.Role,
        request.MustChangePassword ?? true,
        cancellationToken);

    return result.Status == UserOperationStatus.Success
        ? Results.Created(
            $"/api/v1/auth/users/{Uri.EscapeDataString(result.User!.UserName)}",
            ToUserResponse(result.User))
        : ToUserError(result);
}).RequireAuthorization(GatewayPolicies.Admin);

app.MapPost("/api/v1/auth/users/{userName}/role", async (
    string userName,
    SetUserRoleRequest request,
    HttpContext httpContext,
    UserService userService,
    CancellationToken cancellationToken) =>
{
    var result = await userService.SetRoleAsync(
        ResolveActor(httpContext),
        userName,
        request.Role,
        cancellationToken);

    return result.Status == UserOperationStatus.Success
        ? Results.Ok(ToUserResponse(result.User!))
        : ToUserError(result);
}).RequireAuthorization(GatewayPolicies.Admin);

app.MapPost("/api/v1/auth/users/{userName}/enabled", async (
    string userName,
    SetUserEnabledRequest request,
    HttpContext httpContext,
    UserService userService,
    CancellationToken cancellationToken) =>
{
    var result = await userService.SetEnabledAsync(
        ResolveActor(httpContext),
        userName,
        request.Enabled,
        cancellationToken);

    return result.Status == UserOperationStatus.Success
        ? Results.Ok(ToUserResponse(result.User!))
        : ToUserError(result);
}).RequireAuthorization(GatewayPolicies.Admin);

app.MapPost("/api/v1/auth/users/{userName}/password", async (
    string userName,
    ResetUserPasswordRequest request,
    HttpContext httpContext,
    UserService userService,
    CancellationToken cancellationToken) =>
{
    var result = await userService.ResetPasswordAsync(
        ResolveActor(httpContext),
        userName,
        request.Password,
        request.MustChangePassword ?? true,
        cancellationToken);

    return result.Status == UserOperationStatus.Success
        ? Results.Ok(ToUserResponse(result.User!))
        : ToUserError(result);
}).RequireAuthorization(GatewayPolicies.Admin);

app.MapGet("/api/v1/auth/tokens", async (
    TokenService tokenService,
    CancellationToken cancellationToken) =>
{
    var tokens = await tokenService.ListTokensAsync(cancellationToken);
    return Results.Ok(tokens.Select(ToTokenResponse).ToArray());
}).RequireAuthorization(GatewayPolicies.Admin);

app.MapPost("/api/v1/auth/tokens", async (
    CreateApiTokenRequest request,
    HttpContext httpContext,
    TokenService tokenService,
    CancellationToken cancellationToken) =>
{
    var result = await tokenService.CreateTokenAsync(
        ResolveActor(httpContext),
        request.Name,
        request.Role,
        request.ExpiresAt,
        cancellationToken);

    return result.Status == TokenOperationStatus.Success
        ? Results.Created(
            $"/api/v1/auth/tokens/{result.Token!.Id}",
            new IssuedAuthTokenResponse(
                result.Token.Id,
                result.Token.Name,
                result.Token.Prefix,
                result.Token.Role,
                result.RawToken!,
                result.Token.ExpiresAt,
                result.Token.CreatedAt))
        : Results.BadRequest(new ApiErrorResponse(
            AuthApiErrorCodes.ValidationFailed,
            result.ErrorMessage ?? "Token request is invalid.",
            []));
}).RequireAuthorization(GatewayPolicies.Admin);

app.MapDelete("/api/v1/auth/tokens/{id:guid}", async (
    Guid id,
    HttpContext httpContext,
    TokenService tokenService,
    CancellationToken cancellationToken) =>
{
    var result = await tokenService.RevokeTokenAsync(
        ResolveActor(httpContext),
        id,
        cancellationToken);

    return result.Status switch
    {
        TokenOperationStatus.Success => Results.NoContent(),
        TokenOperationStatus.NotFound => Results.NotFound(new ApiErrorResponse(
            AuthApiErrorCodes.TokenNotFound,
            result.ErrorMessage ?? "Token was not found.",
            [])),
        _ => Results.BadRequest(new ApiErrorResponse(
            AuthApiErrorCodes.ValidationFailed,
            result.ErrorMessage ?? "Token request is invalid.",
            [])),
    };
}).RequireAuthorization(GatewayPolicies.Admin);

app.MapGet("/api/v1/storage/status", async (
    IStorageVolumeStore volumeStore,
    IStorageProtectionEventQueryStore eventStore,
    SpoolLayout layout,
    StorageOptions options,
    CancellationToken cancellationToken) =>
{
    var snapshot = await volumeStore.GetSnapshotByPathAsync(layout.SpoolPath, cancellationToken);
    if (snapshot is null)
    {
        return Results.NotFound(new ApiErrorResponse(
            StorageApiErrorCodes.VolumeNotFound,
            "Storage volume status is not available yet.",
            []));
    }

    var latestRejection = await eventStore.GetLatestRejectionAsync(cancellationToken);
    return Results.Ok(StorageApiMapper.ToStatusResponse(snapshot, options, latestRejection));
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapGet("/api/v1/storage/events", async (
    DateTimeOffset? from,
    DateTimeOffset? to,
    string? eventType,
    int? limit,
    IStorageProtectionEventQueryStore eventStore,
    CancellationToken cancellationToken) =>
{
    if (!StorageApiMapper.TryParseEventQuery(from, to, eventType, limit, out var query, out var errors))
    {
        return Results.BadRequest(new ApiErrorResponse(
            StorageApiErrorCodes.ValidationFailed,
            "Storage event query parameters are invalid.",
            errors));
    }

    var events = await eventStore.QueryAsync(query, cancellationToken);
    return Results.Ok(events.Select(StorageApiMapper.ToEventResponse).ToArray());
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapGet("/api/v1/storage/policies", async (
    IStoragePolicyStore policyStore,
    CancellationToken cancellationToken) =>
{
    var policy = await policyStore.GetOrCreateAsync(cancellationToken);
    return Results.Ok(StorageApiMapper.ToPolicyResponse(policy));
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapPut("/api/v1/storage/policies", async (
    StoragePolicyWriteRequest request,
    IStoragePolicyStore policyStore,
    CancellationToken cancellationToken) =>
{
    var candidate = StorageApiMapper.ToPolicySnapshot(request);
    var result = await policyStore.UpdateAsync(candidate, request.ConfirmHighRisk, cancellationToken);
    return result.Status switch
    {
        StoragePolicyUpdateStatus.Success => Results.Ok(StorageApiMapper.ToPolicyResponse(result.Policy!)),
        StoragePolicyUpdateStatus.HighRiskConfirmationRequired => Results.BadRequest(new ApiErrorResponse(
            StorageApiErrorCodes.HighRiskConfirmationRequired,
            result.ErrorMessage ?? "High-risk policy changes require confirmation.",
            [])),
        _ => Results.BadRequest(new ApiErrorResponse(
            StorageApiErrorCodes.ValidationFailed,
            result.ErrorMessage ?? "Storage policy is invalid.",
            [])),
    };
}).RequireAuthorization(GatewayPolicies.Operator);

app.MapGet("/api/v1/cleanup/jobs", async (
    int? limit,
    ICleanupJobRepository jobRepository,
    CancellationToken cancellationToken) =>
{
    if (!CleanupApiMapper.TryParseJobsLimit(limit, out var parsedLimit, out var errors))
    {
        return Results.BadRequest(new ApiErrorResponse(
            CleanupApiErrorCodes.ValidationFailed,
            "Cleanup jobs query parameters are invalid.",
            errors));
    }

    var jobs = await jobRepository.ListRecentAsync(parsedLimit, cancellationToken);
    return Results.Ok(jobs.Select(CleanupApiMapper.ToJobResponse).ToArray());
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapPost("/api/v1/cleanup/dry-run", async (
    CleanupDryRunService service,
    CancellationToken cancellationToken) =>
{
    var result = await service.RunAsync(cancellationToken);
    return Results.Ok(CleanupApiMapper.ToDryRunResponse(result));
}).RequireAuthorization(GatewayPolicies.Operator);

app.MapGet("/api/v1/nodes", async (INodeRegistry registry, CancellationToken cancellationToken) =>
{
    var nodes = await registry.ListAsync(cancellationToken);
    return Results.Ok(nodes.Select(NodeApiMapper.ToResponse).ToArray());
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapGet("/api/v1/nodes/{id:guid}", async (Guid id, INodeRegistry registry, CancellationToken cancellationToken) =>
{
    var node = await registry.GetAsync(id, cancellationToken);
    return node is null
        ? Results.NotFound(new ApiErrorResponse(NodeApiErrorCodes.NodeNotFound, "The DICOM node was not found.", []))
        : Results.Ok(NodeApiMapper.ToResponse(node));
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapPost("/api/v1/nodes", async (
    NodeWriteRequest request,
    INodeRegistry registry,
    CancellationToken cancellationToken) =>
{
    if (!NodeApiMapper.TryMapCreate(request, out var registration, out var mapErrors))
    {
        return Results.BadRequest(new ApiErrorResponse(NodeApiErrorCodes.ValidationFailed, "Node configuration is invalid.", mapErrors));
    }

    var result = await registry.CreateAsync(registration!, cancellationToken);
    return result.Status switch
    {
        NodeOperationStatus.Success => Results.Created($"/api/v1/nodes/{result.Node!.Id}", NodeApiMapper.ToResponse(result.Node)),
        NodeOperationStatus.ValidationFailed => Results.BadRequest(NodeApiMapper.ToError(result)),
        NodeOperationStatus.Conflict => Results.Conflict(NodeApiMapper.ToError(result)),
        _ => Results.BadRequest(NodeApiMapper.ToError(result)),
    };
}).RequireAuthorization(GatewayPolicies.Operator);

app.MapPatch("/api/v1/nodes/{id:guid}", async (
    Guid id,
    NodeWriteRequest request,
    INodeRegistry registry,
    CancellationToken cancellationToken) =>
{
    if (!NodeApiMapper.TryMapUpdate(request, out var update, out var mapErrors))
    {
        return Results.BadRequest(new ApiErrorResponse(NodeApiErrorCodes.ValidationFailed, "Node configuration is invalid.", mapErrors));
    }

    var result = await registry.UpdateAsync(id, update!, cancellationToken);
    return result.Status switch
    {
        NodeOperationStatus.Success => Results.Ok(NodeApiMapper.ToResponse(result.Node!)),
        NodeOperationStatus.NotFound => Results.NotFound(NodeApiMapper.ToError(result)),
        NodeOperationStatus.ValidationFailed => Results.BadRequest(NodeApiMapper.ToError(result)),
        NodeOperationStatus.Conflict => Results.Conflict(NodeApiMapper.ToError(result)),
        _ => Results.BadRequest(NodeApiMapper.ToError(result)),
    };
}).RequireAuthorization(GatewayPolicies.Operator);

app.MapDelete("/api/v1/nodes/{id:guid}", async (Guid id, INodeRegistry registry, CancellationToken cancellationToken) =>
{
    var deleted = await registry.DeleteAsync(id, cancellationToken);
    return deleted
        ? Results.NoContent()
        : Results.NotFound(new ApiErrorResponse(NodeApiErrorCodes.NodeNotFound, "The DICOM node was not found.", []));
}).RequireAuthorization(GatewayPolicies.Operator);

app.MapPost("/api/v1/nodes/{id:guid}/echo", async (
    Guid id,
    INodeRegistry registry,
    IDicomEchoScu echoScu,
    DicomOptions options,
    CancellationToken cancellationToken) =>
{
    var node = await registry.GetAsync(id, cancellationToken);
    if (node is null)
    {
        return Results.NotFound(new ApiErrorResponse(NodeApiErrorCodes.NodeNotFound, "The DICOM node was not found.", []));
    }

    if (!NodeApiMapper.TryCreateEchoRequest(node, options.AeTitle, out var echoRequest, out var mapErrors))
    {
        return Results.BadRequest(new ApiErrorResponse(NodeApiErrorCodes.ValidationFailed, "The node cannot be used for C-ECHO.", mapErrors));
    }

    var result = await echoScu.SendAsync(echoRequest!, cancellationToken);
    return result.Success
        ? Results.Ok(NodeApiMapper.ToEchoResponse(node, result))
        : Results.Json(
            new ApiErrorResponse(
                result.ErrorCode ?? NodeApiErrorCodes.EchoFailed,
                result.ErrorMessage ?? "The C-ECHO request failed.",
                []),
            statusCode: StatusCodes.Status502BadGateway);
}).RequireAuthorization(GatewayPolicies.Operator);

app.MapGet("/api/v1/routes", async (IRouteRuleService routeService, CancellationToken cancellationToken) =>
{
    var rules = await routeService.ListAsync(cancellationToken);
    return Results.Ok(rules.Select(RouteApiMapper.ToResponse).ToArray());
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapGet("/api/v1/routes/{id:guid}", async (
    Guid id,
    IRouteRuleService routeService,
    CancellationToken cancellationToken) =>
{
    var rule = await routeService.GetAsync(id, cancellationToken);
    return rule is null
        ? Results.NotFound(new ApiErrorResponse(RouteApiErrorCodes.RouteNotFound, "The route rule was not found.", []))
        : Results.Ok(RouteApiMapper.ToResponse(rule));
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapPost("/api/v1/routes", async (
    RouteWriteRequest request,
    IRouteRuleService routeService,
    CancellationToken cancellationToken) =>
{
    if (!RouteApiMapper.TryMapCreate(request, out var registration, out var mapErrors))
    {
        return Results.BadRequest(new ApiErrorResponse(
            RouteApiErrorCodes.ValidationFailed,
            "Route rule configuration is invalid.",
            mapErrors));
    }

    var result = await routeService.CreateAsync(registration!, cancellationToken);
    return result.Status switch
    {
        RouteRuleOperationStatus.Success => Results.Created(
            $"/api/v1/routes/{result.Rule!.Id}",
            RouteApiMapper.ToResponse(result.Rule)),
        RouteRuleOperationStatus.Conflict => Results.Conflict(RouteApiMapper.ToError(result)),
        _ => Results.BadRequest(RouteApiMapper.ToError(result)),
    };
}).RequireAuthorization(GatewayPolicies.Operator);

app.MapPatch("/api/v1/routes/{id:guid}", async (
    Guid id,
    RouteWriteRequest request,
    IRouteRuleService routeService,
    CancellationToken cancellationToken) =>
{
    if (!RouteApiMapper.TryMapUpdate(request, out var update, out var mapErrors))
    {
        return Results.BadRequest(new ApiErrorResponse(
            RouteApiErrorCodes.ValidationFailed,
            "Route rule configuration is invalid.",
            mapErrors));
    }

    var result = await routeService.UpdateAsync(id, update!, cancellationToken);
    return result.Status switch
    {
        RouteRuleOperationStatus.Success => Results.Ok(RouteApiMapper.ToResponse(result.Rule!)),
        RouteRuleOperationStatus.NotFound => Results.NotFound(RouteApiMapper.ToError(result)),
        RouteRuleOperationStatus.Conflict => Results.Conflict(RouteApiMapper.ToError(result)),
        _ => Results.BadRequest(RouteApiMapper.ToError(result)),
    };
}).RequireAuthorization(GatewayPolicies.Operator);

app.MapDelete("/api/v1/routes/{id:guid}", async (
    Guid id,
    IRouteRuleService routeService,
    CancellationToken cancellationToken) =>
{
    var deleted = await routeService.DeleteAsync(id, cancellationToken);
    return deleted
        ? Results.NoContent()
        : Results.NotFound(new ApiErrorResponse(RouteApiErrorCodes.RouteNotFound, "The route rule was not found.", []));
}).RequireAuthorization(GatewayPolicies.Operator);

app.MapGet("/api/v1/objects", async (
    string? routingStatus,
    string? limit,
    string? offset,
    IDicomObjectQueryService queryService,
    CancellationToken cancellationToken) =>
{
    if (!ObjectApiMapper.TryParseListQuery(routingStatus, limit, offset, out var query, out var errors))
    {
        return Results.BadRequest(new ApiErrorResponse(
            ObjectApiErrorCodes.InvalidQuery,
            "Object query parameters are invalid.",
            errors));
    }

    var result = await queryService.QueryAsync(query!, cancellationToken);
    return Results.Ok(ObjectApiMapper.ToListResponse(result, query!.Limit, query.Offset));
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapGet("/api/v1/objects/{id:guid}", async (
    Guid id,
    IDicomObjectQueryService queryService,
    CancellationToken cancellationToken) =>
{
    var summary = await queryService.GetAsync(id, cancellationToken);
    return summary is null
        ? Results.NotFound(new ApiErrorResponse(
            ObjectApiErrorCodes.ObjectNotFound,
            $"DICOM object '{id:D}' was not found.",
            []))
        : Results.Ok(ObjectApiMapper.ToSummaryResponse(summary));
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapGet("/api/v1/jobs", async (
    string? status,
    string? destinationId,
    string? objectId,
    string? limit,
    string? offset,
    ITransferJobQueryService queryService,
    CancellationToken cancellationToken) =>
{
    if (!JobApiMapper.TryParseListQuery(status, destinationId, objectId, limit, offset, out var query, out var errors))
    {
        return Results.BadRequest(new ApiErrorResponse(
            TransferJobOperationErrorCodes.InvalidQuery,
            "Transfer job query parameters are invalid.",
            errors));
    }

    var result = await queryService.ListAsync(query!, cancellationToken);
    return Results.Ok(JobApiMapper.ToListResponse(result, query!.Limit, query.Offset));
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapGet("/api/v1/jobs/{id:guid}", async (
    Guid id,
    ITransferJobQueryService queryService,
    CancellationToken cancellationToken) =>
{
    var details = await queryService.GetAsync(id, cancellationToken);
    return details is null
        ? Results.NotFound(new ApiErrorResponse(
            TransferJobOperationErrorCodes.NotFound,
            $"Transfer job '{id:D}' was not found.",
            []))
        : Results.Ok(JobApiMapper.ToDetailsResponse(details));
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapPost("/api/v1/jobs/{id:guid}/retry", async (
    Guid id,
    HttpContext httpContext,
    ITransferJobOperations operations,
    CancellationToken cancellationToken) =>
    ToJobOperationHttpResult(await operations.RetryAsync(
        id,
        JobApiMapper.ResolveActor(httpContext.User),
        cancellationToken))).RequireAuthorization(GatewayPolicies.Operator);

app.MapPost("/api/v1/jobs/{id:guid}/cancel", async (
    Guid id,
    HttpContext httpContext,
    ITransferJobOperations operations,
    CancellationToken cancellationToken) =>
    ToJobOperationHttpResult(await operations.CancelAsync(
        id,
        JobApiMapper.ResolveActor(httpContext.User),
        cancellationToken))).RequireAuthorization(GatewayPolicies.Operator);

app.MapPost("/api/v1/jobs/{id:guid}/pause", async (
    Guid id,
    HttpContext httpContext,
    ITransferJobOperations operations,
    CancellationToken cancellationToken) =>
    ToJobOperationHttpResult(await operations.PauseAsync(
        id,
        JobApiMapper.ResolveActor(httpContext.User),
        cancellationToken))).RequireAuthorization(GatewayPolicies.Operator);

app.MapPost("/api/v1/jobs/{id:guid}/resume", async (
    Guid id,
    HttpContext httpContext,
    ITransferJobOperations operations,
    CancellationToken cancellationToken) =>
    ToJobOperationHttpResult(await operations.ResumeAsync(
        id,
        JobApiMapper.ResolveActor(httpContext.User),
        cancellationToken))).RequireAuthorization(GatewayPolicies.Operator);

app.Run();

static IResult ToJobOperationHttpResult(TransferJobOperationResult result) => result.Outcome switch
{
    TransferJobOperationOutcome.Success or TransferJobOperationOutcome.Idempotent =>
        Results.Ok(JobApiMapper.ToOperationResponse(result)),
    TransferJobOperationOutcome.NotFound => Results.NotFound(JobApiMapper.ToError(result)),
    TransferJobOperationOutcome.InvalidState or TransferJobOperationOutcome.Conflict => Results.Json(
        JobApiMapper.ToError(result),
        statusCode: StatusCodes.Status409Conflict),
    _ => Results.BadRequest(JobApiMapper.ToError(result)),
};

static AuthUserResponse ToUserResponse(AppUserRecord user) => new(
    user.Id,
    user.UserName,
    user.Role,
    user.Enabled,
    user.MustChangePassword,
    user.FailedLoginAttempts,
    user.LockedUntil,
    user.LastLoginAt,
    user.CreatedAt);

static AuthTokenResponse ToTokenResponse(ApiTokenRecord token) => new(
    token.Id,
    token.Name,
    token.Prefix,
    token.Role,
    token.ExpiresAt,
    token.CreatedAt,
    token.LastUsedAt,
    token.IsRevoked,
    token.RevokedAt);

static IResult ToUserError(UserOperationResult result) => result.Status switch
{
    UserOperationStatus.Conflict => Results.Conflict(new ApiErrorResponse(
        AuthApiErrorCodes.UserExists,
        result.ErrorMessage ?? "User already exists.",
        [])),
    UserOperationStatus.NotFound => Results.NotFound(new ApiErrorResponse(
        AuthApiErrorCodes.UserNotFound,
        result.ErrorMessage ?? "User was not found.",
        [])),
    _ => Results.BadRequest(new ApiErrorResponse(
        AuthApiErrorCodes.ValidationFailed,
        result.ErrorMessage ?? "User request is invalid.",
        [])),
};

static string ResolveActor(HttpContext httpContext)
{
    return httpContext.User.Identity?.Name ?? "anonymous";
}
