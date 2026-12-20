using ImagingFlow.Gateway.Core.Hosting;
using ImagingFlow.Gateway.Infrastructure.Hosting;
using ImagingFlow.Gateway.WorkerHost;

var builder = Host.CreateApplicationBuilder(args);

var descriptor = GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Worker, builder.Configuration);
builder.Services.AddSingleton(descriptor);
builder.Services.AddSingleton(descriptor.Options);
builder.Services.AddHostedService<GatewayWorkerService>();

var host = builder.Build();
host.Run();
