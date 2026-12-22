using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.ApiHost;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Hosting;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.Infrastructure.Hosting;
using ImagingFlow.Gateway.Jobs;
using ImagingFlow.Gateway.Lifecycle;
using ImagingFlow.Gateway.Nodes;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Routing;
using ImagingFlow.Gateway.Storage;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var descriptor = GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Api, builder.Configuration);
var databaseOptions = GatewayHostConfiguration.BindDatabaseOptions(builder.Configuration);
var storageOptions = GatewayHostConfiguration.BindStorageOptions(builder.Configuration);
var dicomOptions = GatewayHostConfiguration.BindDicomOptions(builder.Configuration);
if (descriptor.ListenUrl is not null)
{
    builder.WebHost.UseUrls(descriptor.ListenUrl.ToString());
}

builder.Services.AddSingleton(descriptor);
builder.Services.AddSingleton(descriptor.Options);
builder.Services.AddSingleton(databaseOptions);
builder.Services.AddSingleton(dicomOptions);
builder.Services.AddSingleton(storageOptions);

builder.Services.AddDbContextFactory<GatewayDbContext>(
    options => options.UseGatewayPostgres(databaseOptions.ConnectionString));
builder.Services.AddSingleton(services => new SpoolLayout(services.GetRequiredService<GatewayOptions>().DataRootPath));
builder.Services.AddSingleton<StorageVolumeStore>();
builder.Services.AddSingleton<IStorageVolumeStore>(services => services.GetRequiredService<StorageVolumeStore>());
builder.Services.AddSingleton<IStorageProtectionEventQueryStore, StorageProtectionEventStore>();
builder.Services.AddSingleton<IStorageProtectionEventWriter, StorageProtectionEventWriter>();
builder.Services.AddSingleton<IAuditEventWriter, AuditEventWriter>();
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

var app = builder.Build();

var listenUrl = descriptor.ListenUrl?.ToString() ?? string.Empty;
ApiHostLog.Starting(
    app.Logger,
    descriptor.ServiceName,
    descriptor.Options.InstanceName,
    listenUrl);

app.MapGet("/", () => Results.Ok(new
{
    service = descriptor.ServiceName,
    instance = descriptor.Options.InstanceName,
    environment = descriptor.Options.EnvironmentName,
}));
app.MapGet("/health/live", () => Results.Ok(new { status = "ok", service = descriptor.ServiceName }));
app.MapGet("/health/ready", () => Results.Ok(new { status = "ready", service = descriptor.ServiceName }));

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
});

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
});

app.MapGet("/api/v1/storage/policies", async (
    IStoragePolicyStore policyStore,
    CancellationToken cancellationToken) =>
{
    var policy = await policyStore.GetOrCreateAsync(cancellationToken);
    return Results.Ok(StorageApiMapper.ToPolicyResponse(policy));
});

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
});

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
});

app.MapPost("/api/v1/cleanup/dry-run", async (
    CleanupDryRunService service,
    CancellationToken cancellationToken) =>
{
    var result = await service.RunAsync(cancellationToken);
    return Results.Ok(CleanupApiMapper.ToDryRunResponse(result));
});

app.MapGet("/api/v1/nodes", async (INodeRegistry registry, CancellationToken cancellationToken) =>
{
    var nodes = await registry.ListAsync(cancellationToken);
    return Results.Ok(nodes.Select(NodeApiMapper.ToResponse).ToArray());
});

app.MapGet("/api/v1/nodes/{id:guid}", async (Guid id, INodeRegistry registry, CancellationToken cancellationToken) =>
{
    var node = await registry.GetAsync(id, cancellationToken);
    return node is null
        ? Results.NotFound(new ApiErrorResponse(NodeApiErrorCodes.NodeNotFound, "The DICOM node was not found.", []))
        : Results.Ok(NodeApiMapper.ToResponse(node));
});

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
});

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
});

app.MapDelete("/api/v1/nodes/{id:guid}", async (Guid id, INodeRegistry registry, CancellationToken cancellationToken) =>
{
    var deleted = await registry.DeleteAsync(id, cancellationToken);
    return deleted
        ? Results.NoContent()
        : Results.NotFound(new ApiErrorResponse(NodeApiErrorCodes.NodeNotFound, "The DICOM node was not found.", []));
});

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
});

app.MapGet("/api/v1/routes", async (IRouteRuleService routeService, CancellationToken cancellationToken) =>
{
    var rules = await routeService.ListAsync(cancellationToken);
    return Results.Ok(rules.Select(RouteApiMapper.ToResponse).ToArray());
});

app.MapGet("/api/v1/routes/{id:guid}", async (
    Guid id,
    IRouteRuleService routeService,
    CancellationToken cancellationToken) =>
{
    var rule = await routeService.GetAsync(id, cancellationToken);
    return rule is null
        ? Results.NotFound(new ApiErrorResponse(RouteApiErrorCodes.RouteNotFound, "The route rule was not found.", []))
        : Results.Ok(RouteApiMapper.ToResponse(rule));
});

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
});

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
});

app.MapDelete("/api/v1/routes/{id:guid}", async (
    Guid id,
    IRouteRuleService routeService,
    CancellationToken cancellationToken) =>
{
    var deleted = await routeService.DeleteAsync(id, cancellationToken);
    return deleted
        ? Results.NoContent()
        : Results.NotFound(new ApiErrorResponse(RouteApiErrorCodes.RouteNotFound, "The route rule was not found.", []));
});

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
});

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
});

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
});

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
});

app.MapPost("/api/v1/jobs/{id:guid}/retry", async (
    Guid id,
    HttpContext httpContext,
    ITransferJobOperations operations,
    CancellationToken cancellationToken) =>
    ToJobOperationHttpResult(await operations.RetryAsync(
        id,
        JobApiMapper.ResolveActor(httpContext.User),
        cancellationToken)));

app.MapPost("/api/v1/jobs/{id:guid}/cancel", async (
    Guid id,
    HttpContext httpContext,
    ITransferJobOperations operations,
    CancellationToken cancellationToken) =>
    ToJobOperationHttpResult(await operations.CancelAsync(
        id,
        JobApiMapper.ResolveActor(httpContext.User),
        cancellationToken)));

app.MapPost("/api/v1/jobs/{id:guid}/pause", async (
    Guid id,
    HttpContext httpContext,
    ITransferJobOperations operations,
    CancellationToken cancellationToken) =>
    ToJobOperationHttpResult(await operations.PauseAsync(
        id,
        JobApiMapper.ResolveActor(httpContext.User),
        cancellationToken)));

app.MapPost("/api/v1/jobs/{id:guid}/resume", async (
    Guid id,
    HttpContext httpContext,
    ITransferJobOperations operations,
    CancellationToken cancellationToken) =>
    ToJobOperationHttpResult(await operations.ResumeAsync(
        id,
        JobApiMapper.ResolveActor(httpContext.User),
        cancellationToken)));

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
