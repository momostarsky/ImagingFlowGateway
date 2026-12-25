using System.Globalization;
using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.ApiHost;
using ImagingFlow.Gateway.ApiHost.Pages;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Backup;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Hosting;
using ImagingFlow.Gateway.Diagnostics;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.Infrastructure.Hosting;
using ImagingFlow.Gateway.Jobs;
using ImagingFlow.Gateway.Licensing;
using ImagingFlow.Gateway.Lifecycle;
using ImagingFlow.Gateway.Nodes;
using ImagingFlow.Gateway.Observability;
using ImagingFlow.Gateway.Observability.HealthChecks;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Routing;
using ImagingFlow.Gateway.Security.Https;
using ImagingFlow.Gateway.Security.Tls;
using ImagingFlow.Gateway.Storage;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

if (Array.IndexOf(args, "--migrate") >= 0)
{
    var migrationBuilder = WebApplication.CreateBuilder(args);
    var migrationDatabaseOptions =
        GatewayHostConfiguration.BindDatabaseOptions(migrationBuilder.Configuration);
    var migrationDbContextOptions = new DbContextOptionsBuilder<GatewayDbContext>()
        .UseGatewayPostgres(migrationDatabaseOptions.ConnectionString)
        .Options;
    await using var migrationContext = new GatewayDbContext(migrationDbContextOptions);
    await migrationContext.Database.MigrateAsync();
    return;
}

var builder = WebApplication.CreateBuilder(args);

var descriptor = GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Api, builder.Configuration);
var databaseOptions = GatewayHostConfiguration.BindDatabaseOptions(builder.Configuration);
var storageOptions = GatewayHostConfiguration.BindStorageOptions(builder.Configuration);
var dicomOptions = GatewayHostConfiguration.BindDicomOptions(builder.Configuration);
var authOptions = GatewayHostConfiguration.BindAuthOptions(builder.Configuration);
var observabilityOptions = GatewayHostConfiguration.BindObservabilityOptions(builder.Configuration);
var backupOptions = GatewayHostConfiguration.BindBackupOptions(builder.Configuration);
var licensingOptions = GatewayHostConfiguration.BindLicensingOptions(builder.Configuration);
var httpsConfiguration = HttpsConfiguration.Resolve(builder.Configuration, descriptor.ListenUrl);
if (httpsConfiguration.IsHttps)
{
    builder.WebHost.ConfigureKestrel(options =>
        HttpsConfiguration.ConfigureKestrel(options, descriptor.ListenUrl!, httpsConfiguration));
}
else if (descriptor.ListenUrl is not null)
{
    builder.WebHost.UseUrls(descriptor.ListenUrl.ToString());
}

builder.Services.AddSingleton(descriptor);
builder.Services.AddSingleton(httpsConfiguration);
builder.Services.AddSingleton(descriptor.Options);
builder.Services.AddSingleton(databaseOptions);
builder.Services.AddSingleton(dicomOptions);
builder.Services.AddSingleton(storageOptions);
builder.Services.AddSingleton(authOptions);
builder.Services.AddSingleton(observabilityOptions);
builder.Services.AddSingleton(backupOptions);
builder.Services.AddGatewayLicensing(licensingOptions);
builder.Services.AddSecurityTls(builder.Configuration, includeRotationService: false);

builder.Services.AddDbContextFactory<GatewayDbContext>(
    options => options.UseGatewayPostgres(databaseOptions.ConnectionString));
builder.Services.AddSingleton(services => new SpoolLayout(services.GetRequiredService<GatewayOptions>().DataRootPath));
builder.Services.AddSingleton<StorageVolumeStore>();
builder.Services.AddSingleton<IStorageVolumeStore>(services => services.GetRequiredService<StorageVolumeStore>());
builder.Services.AddSingleton<StorageProtectionEventStore>();
builder.Services.AddSingleton<IStorageProtectionEventQueryStore>(services => services.GetRequiredService<StorageProtectionEventStore>());
builder.Services.AddSingleton<IStorageCriticalStateReader>(services => services.GetRequiredService<StorageProtectionEventStore>());
builder.Services.AddSingleton<IStorageProtectionEventWriter, StorageProtectionEventWriter>();
builder.Services.AddSingleton<IAuditEventWriter, AuditEventWriter>();
builder.Services.AddResearchServices(builder.Configuration);
builder.Services.AddSingleton<ISystemSettingStore, SystemSettingStore>();
builder.Services.AddSingleton<IAlertEventStore, AlertStore>();
builder.Services.AddSingleton<ConfigExportService>();
builder.Services.AddSingleton<IBackupProcessRunner, BackupProcessRunner>();
builder.Services.AddSingleton<IBackupDatabaseProbe, BackupDatabaseProbe>();
builder.Services.AddSingleton<BackupService>();
builder.Services.AddSingleton<RestoreService>();
builder.Services.AddSingleton<IDatabaseHealthProbe, DatabaseHealthProbe>();
builder.Services.AddSingleton<ObservabilityMetricsStore>();
builder.Services.AddSingleton<IObservabilityMetricsDataSource>(services => services.GetRequiredService<ObservabilityMetricsStore>());
builder.Services.AddSingleton<ITransferJobAlertSignalSource>(services => services.GetRequiredService<ObservabilityMetricsStore>());
builder.Services.AddSingleton<ICleanupCandidateMetricsProvider, CleanupCandidateMetricsProvider>();
builder.Services.AddSingleton(services => new MetricsCollector(
    services.GetRequiredService<IObservabilityMetricsDataSource>(),
    services.GetRequiredService<IStorageVolumeStore>(),
    services.GetRequiredService<ICleanupCandidateMetricsProvider>(),
    services.GetRequiredService<SpoolLayout>().SpoolPath,
    services.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<IMetricsCollector>(services => services.GetRequiredService<MetricsCollector>());
builder.Services.AddSingleton<AlertEvaluator>();
builder.Services.AddSingleton(services => new SpoolHealthCheck(
    services.GetRequiredService<SpoolLayout>().SpoolPath,
    services.GetRequiredService<ObservabilityOptions>()));
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database")
    .AddCheck<SpoolHealthCheck>("spool")
    .AddCheck<DicomListenerHealthCheck>("dicom_listener");
builder.Services.AddHostedService<MetricsCollectionService>();
builder.Services.AddHostedService<AlertEvaluationService>();
builder.Services.AddSingleton<IAuthStore, AuthStore>();
builder.Services.AddSingleton<AuditAuthWriter>();
builder.Services.AddSingleton<UserService>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<IStoragePolicyStore, StoragePolicyStore>();
builder.Services.AddSingleton<ICleanupFactProvider, CleanupFactStore>();
builder.Services.AddSingleton<CleanupJobStore>();
builder.Services.AddSingleton<ICleanupJobRepository>(services => services.GetRequiredService<CleanupJobStore>());
builder.Services.AddSingleton<CleanupExecutionStore>();
builder.Services.AddSingleton<ICleanupExecutionStore>(services => services.GetRequiredService<CleanupExecutionStore>());
builder.Services.AddSingleton<ICleanupRecordQueryStore>(services => services.GetRequiredService<CleanupExecutionStore>());
builder.Services.AddSingleton<CleanupCandidateCalculator>();
builder.Services.AddSingleton<CleanupDryRunService>();
builder.Services.AddSingleton<IRoutingEngine, RoutingEngine>();
builder.Services.AddSingleton<RemoteStorageVolumeStore>();
builder.Services.AddSingleton<IRemoteStorageVolumeStore>(services => services.GetRequiredService<RemoteStorageVolumeStore>());
builder.Services.AddSingleton<IArchiveCandidateSource, ArchiveCandidateSource>();
builder.Services.AddSingleton<ArchiveJobStore>();
builder.Services.AddSingleton<IArchiveJobRepository>(services => services.GetRequiredService<ArchiveJobStore>());
builder.Services.AddSingleton<IArchiveJobQueryService>(services => services.GetRequiredService<ArchiveJobStore>());
builder.Services.AddSingleton<ArchiveJobService>();
builder.Services.AddSingleton<ArchiveCompletionService>();
builder.Services.AddSingleton<IRestoreCandidateSource, RestoreCandidateSource>();
builder.Services.AddSingleton<IRestoreCommitStore, RestoreCommitStore>();
builder.Services.AddSingleton(services => new RestorePathResolver(services.GetRequiredService<GatewayOptions>()));
builder.Services.AddSingleton<IRemoteStorageAdapter>(
    _ => new MountedFileSystemRemoteAdapter(
        storageOptions.Archive.RemoteRootPath,
        TimeSpan.FromSeconds(storageOptions.Archive.OperationTimeoutSeconds)));
builder.Services.AddSingleton<ArchiveRestoreService>();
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
builder.Services.AddSingleton<IRouteRuleStore>(services => services.GetRequiredService<RouteRuleStore>());
builder.Services.AddSingleton<IRouteRuleRepository>(services => services.GetRequiredService<RouteRuleStore>());
builder.Services.AddSingleton<IRouteRuleService, RouteRuleService>();
builder.Services.AddSingleton<IDicomObjectQueryService, DicomObjectQueryStore>();
builder.Services.AddSingleton<IAuditEventQueryStore, AuditEventQueryStore>();
builder.Services.AddOpenApi();
builder.Services.AddLocalization();
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    CultureInfo[] supportedCultures =
    [
        CultureInfo.GetCultureInfo("zh-CN"),
        CultureInfo.GetCultureInfo("en"),
        CultureInfo.GetCultureInfo("es"),
    ];
    options.DefaultRequestCulture = new RequestCulture("zh-CN");
    options.SupportedCultures = supportedCultures;
    options.SupportedUICultures = supportedCultures;
    options.FallBackToParentCultures = false;
    options.FallBackToParentUICultures = false;
    options.RequestCultureProviders =
    [
        new CookieRequestCultureProvider { CookieName = LanguageModel.CultureCookieName },
        new AcceptLanguageHeaderRequestCultureProvider(),
    ];
});
builder.Services.AddRazorPages(options =>
{
    options.Conventions.ConfigureFilter(new AutoValidateAntiforgeryTokenAttribute());
});
builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
builder.Services.AddScoped<IAdminUiService, AdminUiService>();
builder.Services.AddGatewayDiagnostics();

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

if (httpsConfiguration.IsHttps)
{
    app.UseMiddleware<HttpsEnforcementMiddleware>();
}
app.UseRequestLocalization();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.MapOpenApi();
app.MapRazorPages();

app.MapGet("/health/live", () => Results.Ok(new { status = "ok", service = descriptor.ServiceName }));
app.MapGet("/health/ready", async (HealthCheckService healthCheckService, CancellationToken cancellationToken) =>
{
    var report = await healthCheckService.CheckHealthAsync(cancellationToken);
    var checks = report.Entries.ToDictionary(
        entry => entry.Key,
        entry => entry.Value.Status.ToString().ToLowerInvariant(),
        StringComparer.Ordinal);
    var status = report.Status switch
    {
        HealthStatus.Unhealthy => "unhealthy",
        HealthStatus.Degraded => "degraded",
        _ => "ready",
    };
    var payload = new { status, service = descriptor.ServiceName, checks };
    return report.Status == HealthStatus.Unhealthy
        ? Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable)
        : Results.Ok(payload);
});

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

app.MapGet("/api/v1/license", (ILicenseService licenseService, IFeatureGate featureGate) =>
    Results.Ok(LicenseApiMapper.ToResponse(licenseService.GetSnapshot(), featureGate)))
    .RequireAuthorization(GatewayPolicies.Reader);

app.MapGet("/api/v1/auth/users", async (
    string? page,
    string? pageSize,
    string? sort,
    UserService userService,
    CancellationToken cancellationToken) =>
{
    var errors = new List<string>();
    var valid = Pagination.TryParse(page, pageSize, errors, out var parsedPage, out var parsedPageSize);
    if (!Pagination.TryParseSort(
        sort,
        AuthUserSortField.UserName,
        defaultDescending: false,
        out var sortField,
        out var sortDescending,
        out var sortError))
    {
        errors.Add(sortError!);
    }

    if (!valid || errors.Count > 0)
    {
        return Results.BadRequest(ApiResults.Error(
            AuthApiErrorCodes.ValidationFailed,
            "User query parameters are invalid.",
            errors));
    }

    var users = await userService.ListUsersAsync(cancellationToken);
    var ordered = users.ToArray();
    Array.Sort(ordered, CreateUserComparison(sortField, sortDescending));
    return Results.Ok(Pagination.Slice(ordered, parsedPage, parsedPageSize, ToUserResponse));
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
    string? page,
    string? pageSize,
    string? sort,
    TokenService tokenService,
    CancellationToken cancellationToken) =>
{
    var errors = new List<string>();
    var valid = Pagination.TryParse(page, pageSize, errors, out var parsedPage, out var parsedPageSize);
    if (!Pagination.TryParseSort(
        sort,
        AuthTokenSortField.CreatedAt,
        defaultDescending: true,
        out var sortField,
        out var sortDescending,
        out var sortError))
    {
        errors.Add(sortError!);
    }

    if (!valid || errors.Count > 0)
    {
        return Results.BadRequest(ApiResults.Error(
            AuthApiErrorCodes.ValidationFailed,
            "Token query parameters are invalid.",
            errors));
    }

    var tokens = await tokenService.ListTokensAsync(cancellationToken);
    var ordered = tokens.ToArray();
    Array.Sort(ordered, CreateTokenComparison(sortField, sortDescending));
    return Results.Ok(Pagination.Slice(ordered, parsedPage, parsedPageSize, ToTokenResponse));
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
    string? from,
    string? to,
    string? eventType,
    string? page,
    string? pageSize,
    string? sort,
    IStorageProtectionEventQueryStore eventStore,
    CancellationToken cancellationToken) =>
{
    if (!StorageApiMapper.TryParseEventQuery(from, to, eventType, page, pageSize, sort, out var query, out var errors))
    {
        return Results.BadRequest(ApiResults.Error(
            StorageApiErrorCodes.ValidationFailed,
            "Storage event query parameters are invalid.",
            errors));
    }

    var result = await eventStore.QueryAsync(query!, cancellationToken);
    return Results.Ok(StorageApiMapper.ToPagedResponse(result, query!));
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
    string? page,
    string? pageSize,
    string? sort,
    ICleanupJobRepository jobRepository,
    CancellationToken cancellationToken) =>
{
    if (!CleanupApiMapper.TryParseJobsQuery(page, pageSize, sort, out var query, out var errors))
    {
        return Results.BadRequest(ApiResults.Error(
            CleanupApiErrorCodes.ValidationFailed,
            "Cleanup jobs query parameters are invalid.",
            errors));
    }

    var result = await jobRepository.QueryAsync(query!, cancellationToken);
    return Results.Ok(CleanupApiMapper.ToPagedResponse(result, query!));
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapPost("/api/v1/cleanup/dry-run", async (
    CleanupDryRunService service,
    CancellationToken cancellationToken) =>
{
    var result = await service.RunAsync(cancellationToken);
    return Results.Ok(CleanupApiMapper.ToDryRunResponse(result));
}).RequireAuthorization(GatewayPolicies.Operator);

app.MapGet("/api/v1/cleanup/jobs/{id:guid}/records", async (
    Guid id,
    ICleanupRecordQueryStore recordQueryStore,
    CancellationToken cancellationToken) =>
{
    var records = await recordQueryStore.ListByJobAsync(id, cancellationToken);
    return Results.Ok(CleanupApiMapper.ToRecordsResponse(id, records));
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapGet("/api/v1/archive/jobs", async (
    string? status,
    string? page,
    string? pageSize,
    string? sort,
    IArchiveJobQueryService queryService,
    CancellationToken cancellationToken) =>
{
    if (!ArchiveApiMapper.TryParseJobsQuery(status, page, pageSize, sort, out var query, out var errors))
    {
        return Results.BadRequest(ApiResults.Error(
            ArchiveApiErrorCodes.InvalidQuery,
            "Archive jobs query parameters are invalid.",
            errors));
    }

    var result = await queryService.QueryJobsAsync(query!, cancellationToken);
    return Results.Ok(ArchiveApiMapper.ToPagedResponse(result, query!));
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapGet("/api/v1/archive/jobs/{id:guid}", async (
    Guid id,
    IArchiveJobQueryService queryService,
    CancellationToken cancellationToken) =>
{
    var details = await queryService.GetJobAsync(id, cancellationToken);
    return details is null
        ? Results.NotFound(ApiResults.Error(
            ArchiveApiErrorCodes.JobNotFound,
            $"Archive job '{id:D}' was not found."))
        : Results.Ok(ArchiveApiMapper.ToDetailsResponse(details));
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapPost("/api/v1/archive/jobs/{id:guid}/retry", async (
    Guid id,
    HttpContext httpContext,
    ArchiveJobService jobService,
    CancellationToken cancellationToken) =>
{
    var result = await jobService.RetryAsync(
        id,
        ArchiveApiMapper.ResolveActor(httpContext.User),
        cancellationToken);
    return ToArchiveOperationHttpResult(result);
}).RequireAuthorization(GatewayPolicies.Operator);

app.MapGet("/api/v1/archive/copies/{sopInstanceUid}", async (
    string sopInstanceUid,
    IArchiveJobQueryService queryService,
    CancellationToken cancellationToken) =>
{
    var normalized = sopInstanceUid?.Trim() ?? string.Empty;
    if (normalized.Length is 0 or > 64 || normalized.Contains('/', StringComparison.Ordinal))
    {
        return Results.BadRequest(ApiResults.Error(
            ArchiveApiErrorCodes.ValidationFailed,
            "sopInstanceUid is invalid."));
    }

    var copy = await queryService.GetCopyBySopInstanceUidAsync(normalized, cancellationToken);
    return copy is null
        ? Results.NotFound(ApiResults.Error(
            ArchiveApiErrorCodes.CopyNotFound,
            $"Archive copy for SOP Instance UID '{normalized}' was not found."))
        : Results.Ok(ArchiveApiMapper.ToCopyResponse(copy));
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapPost("/api/v1/archive/restore", async (
    ArchiveRestoreRequest request,
    HttpContext httpContext,
    ArchiveRestoreService restoreService,
    CancellationToken cancellationToken) =>
{
    var hasStudy = !string.IsNullOrWhiteSpace(request.StudyInstanceUid);
    var hasSeries = !string.IsNullOrWhiteSpace(request.SeriesInstanceUid);
    if (!hasStudy && !hasSeries)
    {
        return Results.BadRequest(ApiResults.Error(
            ArchiveApiErrorCodes.RestoreRequestInvalid,
            "At least one of studyInstanceUid or seriesInstanceUid is required."));
    }

    var result = await restoreService.RestoreAsync(
        request.StudyInstanceUid,
        request.SeriesInstanceUid,
        ArchiveApiMapper.ResolveActor(httpContext.User),
        cancellationToken);
    if (!result.Success && result.ErrorCode == ArchiveErrorCodes.InvalidRequest)
    {
        return Results.BadRequest(ApiResults.Error(
            ArchiveApiErrorCodes.RestoreRequestInvalid,
            result.ErrorMessage ?? "Restore request is invalid."));
    }

    if (!result.Success && result.ErrorCode == ArchiveErrorCodes.RestoreNotFound)
    {
        return Results.NotFound(ApiResults.Error(
            ArchiveApiErrorCodes.CopyNotFound,
            result.ErrorMessage ?? "No verified archive copies matched the restore selection."));
    }

    if (!result.Success && result.ErrorCode == ArchiveErrorCodes.RemoteNotConfigured)
    {
        return Results.Json(
            ApiResults.Error(
                ArchiveApiErrorCodes.ValidationFailed,
                result.ErrorMessage ?? "Remote storage is not configured."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Ok(ArchiveApiMapper.ToRestoreResponse(result));
}).RequireAuthorization(GatewayPolicies.Operator);

app.MapGet("/api/v1/nodes", async (
    string? page,
    string? pageSize,
    string? sort,
    INodeRegistry registry,
    CancellationToken cancellationToken) =>
{
    if (!NodeApiMapper.TryParseListQuery(
        page,
        pageSize,
        sort,
        out var request,
        out var sortField,
        out var sortDescending,
        out var errors))
    {
        return Results.BadRequest(ApiResults.Error(
            ApiErrorCodes.InvalidQuery,
            "Node query parameters are invalid.",
            errors));
    }

    var nodes = await registry.ListAsync(cancellationToken);
    return Results.Ok(NodeApiMapper.ToPagedResponse(nodes, request!, sortField, sortDescending));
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

app.MapGet("/api/v1/routes", async (
    string? page,
    string? pageSize,
    string? sort,
    IRouteRuleService routeService,
    CancellationToken cancellationToken) =>
{
    if (!RouteApiMapper.TryParseListQuery(
        page,
        pageSize,
        sort,
        out var request,
        out var sortField,
        out var sortDescending,
        out var errors))
    {
        return Results.BadRequest(ApiResults.Error(
            ApiErrorCodes.InvalidQuery,
            "Route query parameters are invalid.",
            errors));
    }

    var rules = await routeService.ListAsync(cancellationToken);
    return Results.Ok(RouteApiMapper.ToPagedResponse(rules, request!, sortField, sortDescending));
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
    string? page,
    string? pageSize,
    string? sort,
    IDicomObjectQueryService queryService,
    CancellationToken cancellationToken) =>
{
    if (!ObjectApiMapper.TryParseListQuery(
        routingStatus,
        page,
        pageSize,
        sort,
        out var query,
        out var errors))
    {
        return Results.BadRequest(ApiResults.Error(
            ObjectApiErrorCodes.InvalidQuery,
            "Object query parameters are invalid.",
            errors));
    }

    var result = await queryService.QueryAsync(query!, cancellationToken);
    return Results.Ok(ObjectApiMapper.ToPagedResponse(result, query!));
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
    string? page,
    string? pageSize,
    string? sort,
    ITransferJobQueryService queryService,
    CancellationToken cancellationToken) =>
{
    if (!JobApiMapper.TryParseListQuery(
        status,
        destinationId,
        objectId,
        page,
        pageSize,
        sort,
        out var query,
        out var errors))
    {
        return Results.BadRequest(ApiResults.Error(
            TransferJobOperationErrorCodes.InvalidQuery,
            "Transfer job query parameters are invalid.",
            errors));
    }

    var result = await queryService.ListAsync(query!, cancellationToken);
    return Results.Ok(JobApiMapper.ToPagedResponse(result, query!));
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

app.MapGet("/api/v1/audit-events", async (
    string? from,
    string? to,
    string? actor,
    string? action,
    string? resource,
    string? outcome,
    string? page,
    string? pageSize,
    string? sort,
    IAuditEventQueryStore eventStore,
    CancellationToken cancellationToken) =>
{
    if (!AuditApiMapper.TryParseListQuery(
        from,
        to,
        actor,
        action,
        resource,
        outcome,
        page,
        pageSize,
        sort,
        out var query,
        out var errors))
    {
        return Results.BadRequest(ApiResults.Error(
            AuditApiErrorCodes.InvalidQuery,
            "Audit event query parameters are invalid.",
            errors));
    }

    var result = await eventStore.QueryAsync(query!, cancellationToken);
    return Results.Ok(AuditApiMapper.ToPagedResponse(result, query!));
}).RequireAuthorization(GatewayPolicies.Auditor);

if (observabilityOptions.MetricsEndpointEnabled)
{
    app.MapGet(MetricsApiContract.Path, async (
        string? format,
        IMetricsCollector collector,
        CancellationToken cancellationToken) =>
    {
        if (!string.IsNullOrWhiteSpace(format)
            && !string.Equals(format.Trim(), "prometheus", StringComparison.OrdinalIgnoreCase))
        {
            return Results.BadRequest(ApiResults.Error(
                ApiErrorCodes.InvalidQuery,
                "Metrics query parameters are invalid.",
                ["format must be 'prometheus'."]));
        }

        try
        {
            var snapshot = await collector.CollectAsync(cancellationToken);
            return Results.Text(GatewayMetrics.Render(snapshot), MetricsApiContract.PrometheusContentType);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            ApiHostLog.MetricsCollectionFailed(app.Logger, exception);
            return Results.Json(
                ApiResults.Error(MetricsApiErrorCodes.Unavailable, "Metrics collection is unavailable."),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }).RequireAuthorization(GatewayPolicies.Reader);
}

app.MapGet(AlertApiContract.Path, async (
    string? page,
    string? pageSize,
    string? sort,
    IAlertEventStore alertStore,
    IStorageCriticalStateReader criticalStateReader,
    CancellationToken cancellationToken) =>
{
    var errors = new List<string>();
    var pageValid = Pagination.TryParse(page, pageSize, errors, out var parsedPage, out var parsedPageSize);
    var sortValid = Pagination.TryParseSort(
        sort,
        AlertEventSortField.TriggeredAt,
        defaultDescending: true,
        out var sortField,
        out var descending,
        out var sortError);
    if (sortError is not null)
    {
        errors.Add(sortError);
    }

    if (!pageValid || !sortValid)
    {
        return Results.BadRequest(ApiResults.Error(
            AlertApiErrorCodes.InvalidQuery,
            "Alert query parameters are invalid.",
            errors));
    }

    var result = await alertStore.QueryAsync(
        new AlertEventQuery(parsedPage, parsedPageSize, sortField, descending),
        cancellationToken);
    var latestStateChanged = await criticalStateReader.GetLatestStateChangedAsync(cancellationToken);
    var response = new AlertsResponse(
        result.Items.Select(AlertApiMapper.ToEvent).ToArray(),
        parsedPage,
        parsedPageSize,
        result.Total,
        AlertApiMapper.ToStorageCritical(latestStateChanged));
    return Results.Ok(response);
}).RequireAuthorization(GatewayPolicies.Reader);

app.MapPost(BackupApiContract.BackupPath, async (
    BackupService backupService,
    CancellationToken cancellationToken) =>
{
    var result = await backupService.CreateBackupAsync(cancellationToken);
    if (!result.IsSuccess || result.Backup is null)
    {
        return ToBackupFailureResult(result.ErrorCode, result.ErrorMessage);
    }

    var backup = result.Backup;
    var response = new BackupApiResponse(
        backup.BackupId,
        backup.BackupPath,
        backup.Manifest.CreatedAt,
        backup.Manifest.ApplicationVersion,
        backup.Manifest.MigrationVersion,
        backup.Manifest.Files
            .Select(file => new BackupFileApiResponse(file.FileName, file.Sha256, file.SizeBytes))
            .ToArray(),
        backup.Manifest.ExcludedItems.ToArray());
    return Results.Ok(response);
}).RequireAuthorization(GatewayPolicies.Admin);

app.MapPost(BackupApiContract.RestorePath, async (
    RestoreApiRequest request,
    RestoreService restoreService,
    CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.BackupPath))
    {
        return Results.BadRequest(ApiResults.Error(
            BackupApiErrorCodes.ValidationFailed,
            "Restore request is invalid.",
            ["backupPath must not be empty."]));
    }

    var result = await restoreService.RestoreAsync(
        new RestoreRequest(request.BackupPath, request.Force),
        cancellationToken);
    if (!result.IsSuccess || result.Report is null)
    {
        return ToRestoreFailureResult(result.ErrorCode, result.ErrorMessage);
    }

    var report = result.Report;
    return Results.Ok(new RestoreApiResponse(
        report.BackupPath,
        report.BackupId,
        report.BackupMigrationVersion,
        report.TargetMigrationBefore,
        report.Force,
        report.MissingFiles,
        report.ExtraFiles,
        report.ChecksumMismatches));
}).RequireAuthorization(GatewayPolicies.Admin);

app.MapGet(BackupApiContract.ConfigExportPath, (
    ConfigExportService exportService) =>
    Results.Ok(exportService.Export())).RequireAuthorization(GatewayPolicies.Admin);

app.MapPost(BackupApiContract.ConfigImportPath, async (
    HttpRequest request,
    CancellationToken cancellationToken) =>
{
    using var reader = new StreamReader(request.Body);
    var json = await reader.ReadToEndAsync(cancellationToken);
    var validation = ConfigImportService.Validate(json);
    if (!validation.IsValid)
    {
        return Results.BadRequest(ApiResults.Error(
            BackupApiErrorCodes.ConfigInvalid,
            "Configuration import payload is invalid.",
            validation.Errors));
    }

    return Results.Ok(new ConfigImportApiResponse(true, [], validation.Snapshot));
}).RequireAuthorization(GatewayPolicies.Admin);

app.MapGet(DiagnosticsApiContract.Path, async (
    HttpContext httpContext,
    BundleBuilder bundleBuilder,
    CancellationToken cancellationToken) =>
{
    try
    {
        var result = await bundleBuilder.BuildAsync(
            JobApiMapper.ResolveActor(httpContext.User),
            cancellationToken);
        if (result.Blocked)
        {
            return Results.Json(
                DiagnosticsApiMapper.ToBlockedResponse(result.Findings),
                statusCode: StatusCodes.Status409Conflict);
        }

        var archive = result.Archive!;
        httpContext.Response.RegisterForDispose(archive);
        return Results.Stream(
            archive.OpenRead(),
            DiagnosticsApiContract.ContentType,
            archive.FileName);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (Exception exception)
    {
        ApiHostLog.DiagnosticsBundleFailed(app.Logger, exception.GetType().Name);
        return Results.Json(
            ApiResults.Error(
                DiagnosticsApiErrorCodes.Unavailable,
                "Diagnostics bundle export is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).RequireAuthorization(GatewayPolicies.Admin);

app.MapResearchEndpoints();

app.Run();

static IResult ToBackupFailureResult(string? errorCode, string? errorMessage)
{
    var code = errorCode ?? BackupErrorCodes.BackupFailed;
    var message = errorMessage ?? "Backup operation failed.";
    return code == BackupErrorCodes.BackupTimeout
        ? Results.Json(ApiResults.Error(code, message), statusCode: StatusCodes.Status504GatewayTimeout)
        : Results.Json(ApiResults.Error(code, message), statusCode: StatusCodes.Status500InternalServerError);
}

static IResult ToRestoreFailureResult(string? errorCode, string? errorMessage)
{
    var code = errorCode ?? BackupErrorCodes.RestoreFailed;
    var message = errorMessage ?? "Restore operation failed.";
    var body = ApiResults.Error(code, message);
    return code switch
    {
        BackupErrorCodes.RestoreBackupNotFound => Results.NotFound(body),
        BackupErrorCodes.RestoreManifestInvalid or BackupErrorCodes.RestoreIntegrityFailed =>
            Results.BadRequest(body),
        BackupErrorCodes.RestoreTargetNotEmpty
            or BackupErrorCodes.RestoreMigrationIncompatible
            or BackupErrorCodes.RestoreSpoolNotWritable => Results.Conflict(body),
        BackupErrorCodes.RestoreTimeout => Results.Json(
            body,
            statusCode: StatusCodes.Status504GatewayTimeout),
        _ => Results.Json(body, statusCode: StatusCodes.Status500InternalServerError),
    };
}

static IResult ToArchiveOperationHttpResult(ArchiveJobOperationResult result) => result.Outcome switch
{
    ArchiveJobOperationOutcome.Success => Results.Ok(ArchiveApiMapper.ToOperationResponse(result)),
    ArchiveJobOperationOutcome.JobNotFound => Results.NotFound(ApiResults.Error(
        ArchiveApiErrorCodes.JobNotFound,
        result.ErrorMessage ?? "Archive job was not found.")),
    ArchiveJobOperationOutcome.SyncDisabled or ArchiveJobOperationOutcome.OutsideWindow =>
        Results.Json(
            ApiResults.Error(
                result.ErrorCode ?? ArchiveErrorCodes.OutsideWindow,
                result.ErrorMessage ?? "Archive retry is not available."),
            statusCode: StatusCodes.Status409Conflict),
    ArchiveJobOperationOutcome.Conflict => Results.Conflict(ApiResults.Error(
        result.ErrorCode ?? ArchiveErrorCodes.JobConflict,
        result.ErrorMessage ?? "Archive job state conflicts with the retry request.")),
    ArchiveJobOperationOutcome.NoCandidates => Results.Conflict(ApiResults.Error(
        result.ErrorCode ?? ArchiveErrorCodes.NoCandidates,
        result.ErrorMessage ?? "No archive candidates are ready.")),
    _ => Results.BadRequest(ApiResults.Error(
        result.ErrorCode ?? ArchiveErrorCodes.InvalidRequest,
        result.ErrorMessage ?? "Archive retry failed.")),
};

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

static Comparison<AppUserRecord> CreateUserComparison(AuthUserSortField field, bool descending)
{
    return (left, right) =>
    {
        var primary = field switch
        {
            AuthUserSortField.Role => string.CompareOrdinal(left.Role, right.Role),
            AuthUserSortField.CreatedAt => left.CreatedAt.CompareTo(right.CreatedAt),
            _ => string.CompareOrdinal(left.UserName, right.UserName),
        };
        var result = primary != 0 ? primary : left.Id.CompareTo(right.Id);
        return descending ? -result : result;
    };
}

static Comparison<ApiTokenRecord> CreateTokenComparison(AuthTokenSortField field, bool descending)
{
    return (left, right) =>
    {
        var primary = field switch
        {
            AuthTokenSortField.Name => string.CompareOrdinal(left.Name, right.Name),
            AuthTokenSortField.ExpiresAt => Nullable.Compare(left.ExpiresAt, right.ExpiresAt),
            _ => left.CreatedAt.CompareTo(right.CreatedAt),
        };
        var result = primary != 0 ? primary : left.Id.CompareTo(right.Id);
        return descending ? -result : result;
    };
}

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
