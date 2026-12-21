using ImagingFlow.Gateway.ApiHost;
using ImagingFlow.Gateway.Core.Hosting;
using ImagingFlow.Gateway.Infrastructure.Hosting;

var builder = WebApplication.CreateBuilder(args);

var descriptor = GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Api, builder.Configuration);
var databaseOptions = GatewayHostConfiguration.BindDatabaseOptions(builder.Configuration);
if (descriptor.ListenUrl is not null)
{
    builder.WebHost.UseUrls(descriptor.ListenUrl.ToString());
}

builder.Services.AddSingleton(descriptor);
builder.Services.AddSingleton(descriptor.Options);
builder.Services.AddSingleton(databaseOptions);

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

app.Run();
