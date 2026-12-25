using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Diagnostics;
using ImagingFlow.Gateway.Infrastructure.Hosting;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Research.Deidentification;
using ImagingFlow.Gateway.Research.Export;
using ImagingFlow.Gateway.Research.Filter;
using ImagingFlow.Gateway.Research.OverridePolicy;
using ImagingFlow.Gateway.Storage;

namespace ImagingFlow.Gateway.ApiHost;

/// <summary>M6 科研筛选与匿名化导出 API 端点的 DI 装配与路由注册。</summary>
public static class ResearchEndpoints
{
    public static IServiceCollection AddResearchServices(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var researchOptions = GatewayHostConfiguration.BindResearchOptions(configuration);
        services.AddSingleton(researchOptions);
        services.AddSingleton<RuleTableRegistry>();
        services.AddSingleton<IDeidentificationProfileStore, DeidentificationProfileStore>();
        services.AddSingleton<IDeidentificationProfileService, DeidentificationProfileService>();
        services.AddSingleton<IResearchObjectCatalog, ResearchObjectCatalog>();
        services.AddSingleton<IResearchQueryStore, ResearchQueryStore>();
        services.AddSingleton<IResearchQueryService, ResearchQueryService>();
        services.AddSingleton<IMappingKeyProvider, MappingKeyProvider>();
        services.AddSingleton<IMappingStore, MappingStore>();
        services.AddSingleton<IExportJobStore, ExportJobStore>();
        services.AddSingleton<IDiskCapacityProbe, FileSystemDiskCapacityProbe>();
        services.AddSingleton<IExportAreaCapacityProvider, DiskExportAreaCapacityProvider>();
        services.AddSingleton<IExportReservationCoordinator, InMemoryExportReservationCoordinator>();
        services.AddSingleton<IExportDownloadTracker, ExportDownloadTracker>();
        services.AddSingleton<IPhiContentScanner, DiagnosticsPhiContentScanner>();
        services.AddSingleton<DeidentificationPipeline>();
        services.AddSingleton<DeidentificationValidator>();
        services.AddSingleton<BurnedInAnnotationOverrideService>();
        services.AddSingleton<IExportJobService, ExportJobService>();
        services.AddSingleton<IExportCleanupService, ExportCleanupService>();
        services.AddSingleton<MappingAccessService>();
        return services;
    }

    public static void MapResearchEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapPost("/api/v1/research/query", async (
            ResearchPreviewRequest request,
            IResearchQueryService queryService,
            CancellationToken cancellationToken) =>
        {
            var errors = new List<string>();
            if (!ResearchApiMapper.TryToFilter(request.Filter, out var filter, errors))
            {
                return Results.BadRequest(ApiResults.Error(
                    ResearchErrorCodes.FilterInvalid,
                    "Research filter is invalid.",
                    errors));
            }

            var result = await queryService.PreviewAsync(filter, cancellationToken);
            if (!result.Success)
            {
                return Results.BadRequest(ApiResults.Error(
                    result.ErrorCode ?? ResearchErrorCodes.FilterInvalid,
                    result.ErrorMessage ?? "Research filter is invalid.",
                    result.Warnings));
            }

            return Results.Ok(ResearchApiMapper.ToPreviewResponse(result));
        }).RequireAuthorization(GatewayPolicies.ResearchExporter);

        app.MapGet("/api/v1/deidentification/profiles", async (
            IDeidentificationProfileService profileService,
            CancellationToken cancellationToken) =>
        {
            await profileService.EnsureDefaultProfileAsync(cancellationToken);
            var profiles = await profileService.ListAsync(cancellationToken);
            return Results.Ok(new ProfileListResponse(
                profiles.Select(ResearchApiMapper.ToProfileResponse).ToArray()));
        }).RequireAuthorization(GatewayPolicies.ResearchExporter);

        app.MapPost("/api/v1/deidentification/profiles", async (
            CreateProfileRequest request,
            IDeidentificationProfileService profileService,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name)
                || !Enum.TryParse<DeidentificationProfileType>(request.ProfileType, ignoreCase: true, out var profileType)
                || !Enum.IsDefined(profileType))
            {
                return Results.BadRequest(ApiResults.Error(
                    ProfileErrorCodes.ValidationFailed,
                    "Profile name and a valid profileType are required."));
            }

            var options = request.Options is null
                ? null
                : new DeidentificationOptionFlags
                {
                    RetainSafePrivate = request.Options.RetainSafePrivate,
                    RetainUiDs = request.Options.RetainUiDs,
                    RetainDeviceIdentity = request.Options.RetainDeviceIdentity,
                    RetainInstitutionIdentity = request.Options.RetainInstitutionIdentity,
                    RetainPatientCharacteristics = request.Options.RetainPatientCharacteristics,
                    RetainLongitudinalTemporalInformation = request.Options.RetainLongitudinalTemporalInformation,
                    CleanDescriptors = request.Options.CleanDescriptors,
                    CleanStructuredContent = request.Options.CleanStructuredContent,
                };
            var result = await profileService.CreateAsync(
                new DeidentificationProfileInput(
                    request.Name,
                    profileType,
                    options,
                    request.DateShiftDays,
                    request.RuleTableVersion,
                    request.BasicProfile),
                cancellationToken);
            return result.Success && result.Profile is not null
                ? Results.Created(
                    $"/api/v1/deidentification/profiles/{result.Profile.Id}",
                    ResearchApiMapper.ToProfileResponse(result.Profile))
                : Results.BadRequest(ApiResults.Error(
                    result.ErrorCode ?? ProfileErrorCodes.ValidationFailed,
                    result.ErrorMessage ?? "Profile is invalid."));
        }).RequireAuthorization(GatewayPolicies.Admin);

        app.MapPost("/api/v1/research/exports", async (
            CreateExportRequest request,
            HttpContext httpContext,
            IExportJobService exportService,
            CancellationToken cancellationToken) =>
        {
            var errors = new List<string>();
            if (!ResearchApiMapper.TryToFilter(request.Filter, out var filter, errors))
            {
                return Results.BadRequest(ApiResults.Error(
                    ResearchErrorCodes.FilterInvalid,
                    "Research filter is invalid.",
                    errors));
            }

            var result = await exportService.CreateAsync(
                new ExportCreateRequest(filter, request.ProfileId, request.ProfileName, request.QueryName),
                ResearchApiMapper.ResolveActor(httpContext.User),
                cancellationToken);
            if (result.Success && result.Job is not null)
            {
                return Results.Created(
                    $"/api/v1/research/exports/{result.Job.Id:D}",
                    ResearchApiMapper.ToJobResponse(result.Job));
            }

            return result.ErrorCode switch
            {
                ExportErrorCodes.ProfileNotFound or ExportErrorCodes.QueryNotFound => Results.NotFound(
                    ApiResults.Error(result.ErrorCode, result.ErrorMessage ?? "Export resource was not found.")),
                ExportErrorCodes.StorageCritical or ExportErrorCodes.CapacityInsufficient => Results.Conflict(
                    ApiResults.Error(result.ErrorCode, result.ErrorMessage ?? "Export area capacity is insufficient.")),
                _ => Results.BadRequest(ApiResults.Error(
                    result.ErrorCode ?? ExportErrorCodes.InvalidState,
                    result.ErrorMessage ?? "Export request is invalid.")),
            };
        }).RequireAuthorization(GatewayPolicies.ResearchExporter);

        app.MapGet("/api/v1/research/exports", async (
            IExportJobService exportService,
            CancellationToken cancellationToken) =>
        {
            var jobs = await exportService.ListAsync(cancellationToken);
            return Results.Ok(new ExportJobListResponse(jobs.Select(ResearchApiMapper.ToJobResponse).ToArray()));
        }).RequireAuthorization(GatewayPolicies.ResearchExporter);

        app.MapGet("/api/v1/research/exports/{id:guid}", async (
            Guid id,
            IExportJobService exportService,
            CancellationToken cancellationToken) =>
        {
            var job = await exportService.GetAsync(id, cancellationToken);
            if (job is null)
            {
                return Results.NotFound(ApiResults.Error(
                    ExportErrorCodes.JobNotFound,
                    $"Export job '{id:D}' was not found."));
            }

            var items = await exportService.ListItemsAsync(id, cancellationToken);
            return Results.Ok(new ExportJobDetailsResponse(
                ResearchApiMapper.ToJobResponse(job),
                items.Select(ResearchApiMapper.ToItemResponse).ToArray()));
        }).RequireAuthorization(GatewayPolicies.ResearchExporter);

        app.MapPost("/api/v1/research/exports/{id:guid}/cancel", async (
            Guid id,
            HttpContext httpContext,
            IExportJobService exportService,
            CancellationToken cancellationToken) =>
        {
            var result = await exportService.CancelAsync(
                id,
                ResearchApiMapper.ResolveActor(httpContext.User),
                cancellationToken);
            return ToOperationResult(result);
        }).RequireAuthorization(GatewayPolicies.ResearchExporter);

        app.MapPost("/api/v1/research/exports/{id:guid}/retry", async (
            Guid id,
            ExportRetryRequest? request,
            HttpContext httpContext,
            IExportJobService exportService,
            CancellationToken cancellationToken) =>
        {
            var result = await exportService.RetryAsync(
                id,
                ResearchApiMapper.ResolveActor(httpContext.User),
                request?.IncludeFailed ?? true,
                cancellationToken);
            return ToOperationResult(result);
        }).RequireAuthorization(GatewayPolicies.ResearchExporter);

        app.MapGet("/api/v1/research/exports/{id:guid}/manifest", (
            Guid id,
            HttpContext httpContext,
            IExportJobService exportService,
            IExportDownloadTracker downloadTracker,
            IAuditEventWriter auditWriter,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) => DownloadAsync(
                id,
                ExportDownloadKind.Manifest,
                ExportErrorCodes.ManifestNotReady,
                httpContext,
                exportService,
                downloadTracker,
                auditWriter,
                timeProvider,
                cancellationToken)).RequireAuthorization(GatewayPolicies.ResearchExporter);

        app.MapGet("/api/v1/research/exports/{id:guid}/report", (
            Guid id,
            HttpContext httpContext,
            IExportJobService exportService,
            IExportDownloadTracker downloadTracker,
            IAuditEventWriter auditWriter,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) => DownloadAsync(
                id,
                ExportDownloadKind.Report,
                ExportErrorCodes.ReportNotReady,
                httpContext,
                exportService,
                downloadTracker,
                auditWriter,
                timeProvider,
                cancellationToken)).RequireAuthorization(GatewayPolicies.ResearchExporter);

        app.MapGet("/api/v1/research/exports/{id:guid}/package", (
            Guid id,
            HttpContext httpContext,
            IExportJobService exportService,
            IExportDownloadTracker downloadTracker,
            IAuditEventWriter auditWriter,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) => DownloadAsync(
                id,
                ExportDownloadKind.Package,
                ExportErrorCodes.PackageNotReady,
                httpContext,
                exportService,
                downloadTracker,
                auditWriter,
                timeProvider,
                cancellationToken)).RequireAuthorization(GatewayPolicies.ResearchExporter);

        app.MapPost("/api/v1/research/exports/{id:guid}/burned-in/override", async (
            Guid id,
            BurnedInOverrideRequest request,
            HttpContext httpContext,
            IExportJobService exportService,
            CancellationToken cancellationToken) =>
        {
            var result = await exportService.ApproveBurnedInOverrideAsync(
                id,
                ResearchApiMapper.ResolveActor(httpContext.User),
                ResearchApiMapper.ResolvePrimaryRole(httpContext.User),
                request.Confirm,
                cancellationToken);
            if (result.Outcome == ExportOperationOutcome.Success && result.Job is not null)
            {
                return Results.Ok(ResearchApiMapper.ToJobResponse(result.Job));
            }

            return result.ErrorCode switch
            {
                ExportErrorCodes.JobNotFound => Results.NotFound(ApiResults.Error(
                    result.ErrorCode,
                    result.ErrorMessage ?? "Export job was not found.")),
                ExportErrorCodes.BurnedInOverrideNotAllowed => Results.Json(
                    ApiResults.Error(result.ErrorCode, result.ErrorMessage ?? "Burned-in override is not allowed."),
                    statusCode: StatusCodes.Status403Forbidden),
                _ => Results.Conflict(ApiResults.Error(
                    result.ErrorCode ?? ExportErrorCodes.InvalidState,
                    result.ErrorMessage ?? "Export job state does not allow this override.")),
            };
        }).RequireAuthorization();

        app.MapGet("/api/v1/deidentification/mappings", async (
            Guid exportJobId,
            string? entityType,
            HttpContext httpContext,
            MappingAccessService mappingAccessService,
            CancellationToken cancellationToken) =>
        {
            DeidentEntityType? parsedEntityType = null;
            if (!string.IsNullOrWhiteSpace(entityType))
            {
                if (!Enum.TryParse<DeidentEntityType>(entityType, ignoreCase: true, out var parsed))
                {
                    return Results.BadRequest(ApiResults.Error(
                        MappingErrorCodes.MappingAccessDenied,
                        "entityType is invalid."));
                }

                parsedEntityType = parsed;
            }

            var result = await mappingAccessService.ListAsync(
                exportJobId,
                parsedEntityType,
                ResearchApiMapper.ResolveActor(httpContext.User),
                ResearchApiMapper.ResolveRoles(httpContext.User),
                cancellationToken);
            if (!result.Success)
            {
                return result.Forbidden
                    ? Results.Json(
                        ApiResults.Error(result.ErrorCode ?? MappingErrorCodes.MappingAccessDenied, result.ErrorMessage ?? "Forbidden."),
                        statusCode: StatusCodes.Status403Forbidden)
                    : Results.BadRequest(ApiResults.Error(
                        result.ErrorCode ?? MappingErrorCodes.MappingAccessDenied,
                        result.ErrorMessage ?? "Mapping request failed."));
            }

            return Results.Ok(new MappingListResponse(
                exportJobId,
                result.Entries.Select(ResearchApiMapper.ToMappingResponse).ToArray()));
        }).RequireAuthorization();

        app.MapPost("/api/v1/deidentification/reidentify", async (
            ReidentifyRequest request,
            HttpContext httpContext,
            MappingAccessService mappingAccessService,
            CancellationToken cancellationToken) =>
        {
            if (request.ExportJobId == Guid.Empty
                || !Enum.TryParse<DeidentEntityType>(request.EntityType, ignoreCase: true, out var entityType)
                || !Enum.IsDefined(entityType)
                || string.IsNullOrWhiteSpace(request.TargetValue))
            {
                return Results.BadRequest(ApiResults.Error(
                    MappingErrorCodes.ReidentifyNotFound,
                    "exportJobId, a valid entityType and targetValue are required."));
            }

            var result = await mappingAccessService.ReidentifyAsync(
                request.ExportJobId,
                entityType,
                request.TargetValue,
                ResearchApiMapper.ResolveActor(httpContext.User),
                ResearchApiMapper.ResolveRoles(httpContext.User),
                cancellationToken);
            if (result.Success && result.SourceValue is not null)
            {
                return Results.Ok(new ReidentifyResponse(result.SourceValue));
            }

            return result.Forbidden
                ? Results.Json(
                    ApiResults.Error(result.ErrorCode ?? MappingErrorCodes.MappingAccessDenied, result.ErrorMessage ?? "Forbidden."),
                    statusCode: StatusCodes.Status403Forbidden)
                : Results.NotFound(ApiResults.Error(
                    result.ErrorCode ?? MappingErrorCodes.ReidentifyNotFound,
                    result.ErrorMessage ?? "Mapping was not found."));
        }).RequireAuthorization();
    }

    private enum ExportDownloadKind
    {
        Manifest,
        Report,
        Package,
    }

    private static async Task<IResult> DownloadAsync(
        Guid id,
        ExportDownloadKind kind,
        string notReadyCode,
        HttpContext httpContext,
        IExportJobService exportService,
        IExportDownloadTracker downloadTracker,
        IAuditEventWriter auditWriter,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var job = await exportService.GetAsync(id, cancellationToken);
        if (job is null)
        {
            return Results.NotFound(ApiResults.Error(
                ExportErrorCodes.JobNotFound,
                $"Export job '{id:D}' was not found."));
        }

        using var scope = downloadTracker.BeginDownload(id);
        var download = kind switch
        {
            ExportDownloadKind.Manifest => await exportService.GetManifestAsync(id, cancellationToken),
            ExportDownloadKind.Report => await exportService.GetReportAsync(id, cancellationToken),
            _ => await exportService.GetPackageAsync(id, cancellationToken),
        };
        if (download is null)
        {
            return Results.Conflict(ApiResults.Error(notReadyCode, "Export deliverable is not ready."));
        }

        var action = kind switch
        {
            ExportDownloadKind.Manifest => ExportAuditActions.ExportManifestDownloaded,
            ExportDownloadKind.Report => ExportAuditActions.ExportReportDownloaded,
            _ => ExportAuditActions.ExportPackageDownloaded,
        };
        await auditWriter.WriteAsync(
            new AuditEntry(
                ResearchApiMapper.ResolveActor(httpContext.User),
                action,
                $"export_job:{id:D}",
                timeProvider.GetUtcNow(),
                AuditOutcome.Success),
            cancellationToken);
        return Results.File(download.Content, download.ContentType, download.FileName);
    }

    private static IResult ToOperationResult(ExportOperationResult result)
    {
        if (result.Outcome == ExportOperationOutcome.Success && result.Job is not null)
        {
            return Results.Ok(ResearchApiMapper.ToJobResponse(result.Job));
        }

        return result.Outcome switch
        {
            ExportOperationOutcome.NotFound => Results.NotFound(ApiResults.Error(
                result.ErrorCode ?? ExportErrorCodes.JobNotFound,
                result.ErrorMessage ?? "Export job was not found.")),
            ExportOperationOutcome.InvalidState => Results.Conflict(ApiResults.Error(
                result.ErrorCode ?? ExportErrorCodes.InvalidState,
                result.ErrorMessage ?? "Export job state does not allow this operation.")),
            _ => Results.BadRequest(ApiResults.Error(
                result.ErrorCode ?? ExportErrorCodes.InvalidState,
                result.ErrorMessage ?? "Export operation failed.")),
        };
    }
}
