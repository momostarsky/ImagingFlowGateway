using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.ApiHost;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Hosting;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.Infrastructure.Hosting;
using ImagingFlow.Gateway.Nodes;
using ImagingFlow.Gateway.Persistence;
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
builder.Services.AddSingleton<INodeStore, DicomNodeStore>();
builder.Services.AddSingleton<INodeRegistry, NodeRegistry>();
builder.Services.AddSingleton<IDicomEchoScu, DicomEchoScu>();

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

app.Run();
