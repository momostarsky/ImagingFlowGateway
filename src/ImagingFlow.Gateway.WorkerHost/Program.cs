using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Hosting;
using ImagingFlow.Gateway.Delivery;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.Infrastructure.Hosting;
using ImagingFlow.Gateway.Ingestion;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Routing;
using ImagingFlow.Gateway.Storage;
using ImagingFlow.Gateway.WorkerHost;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);

var descriptor = GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Worker, builder.Configuration);
var databaseOptions = GatewayHostConfiguration.BindDatabaseOptions(builder.Configuration);
var dicomOptions = GatewayHostConfiguration.BindDicomOptions(builder.Configuration);
var storageOptions = GatewayHostConfiguration.BindStorageOptions(builder.Configuration);

builder.Services.AddSingleton(descriptor);
builder.Services.AddSingleton(descriptor.Options);
builder.Services.AddSingleton(databaseOptions);
builder.Services.AddSingleton(dicomOptions);
builder.Services.AddSingleton(storageOptions);

builder.Services.AddDbContextFactory<GatewayDbContext>(
    options => options.UseGatewayPostgres(databaseOptions.ConnectionString));

builder.Services.AddSingleton(
    services => new SpoolLayout(services.GetRequiredService<GatewayOptions>().DataRootPath));
builder.Services.AddSingleton<ISpoolStorage>(
    services => new SpoolStorage(services.GetRequiredService<GatewayOptions>()));
builder.Services.AddSingleton<SpoolObjectIndex>();
builder.Services.AddSingleton<ISpoolObjectIndex>(services => services.GetRequiredService<SpoolObjectIndex>());
builder.Services.AddSingleton<ISpoolConsistencyStore>(services => services.GetRequiredService<SpoolObjectIndex>());
builder.Services.AddSingleton<IStorageProtectionEventWriter, StorageProtectionEventWriter>();
builder.Services.AddSingleton<StorageVolumeStore>();
builder.Services.AddSingleton<CleanupJobStore>();
builder.Services.AddSingleton<ISpoolStartupScanner, SpoolStartupScanner>();
builder.Services.AddSingleton<IRouteRuleStore, RouteRuleStore>();
builder.Services.AddSingleton<ICStorePersistence, CStorePersistence>();
builder.Services.AddSingleton<IAuditEventWriter, AuditEventWriter>();
builder.Services.AddSingleton<ITransferJobStore, TransferJobStore>();
builder.Services.AddSingleton<IRoutingEngine, RoutingEngine>();
builder.Services.AddSingleton<IIngestionValidator, DicomIngestionValidator>();
builder.Services.AddSingleton<ICStoreIngestionService, CStoreIngestionService>();
builder.Services.AddSingleton<IDicomStoreScu, DicomStoreScu>();
builder.Services.AddSingleton(
    services =>
    {
        var options = services.GetRequiredService<DicomOptions>();
        return new TransferDeliveryOptions
        {
            MaxAttempts = options.DeliveryMaxAttempts,
            PollInterval = TimeSpan.FromSeconds(options.DeliveryPollIntervalSeconds),
            RequestTimeout = TimeSpan.FromSeconds(options.DeliveryRequestTimeoutSeconds),
        };
    });
builder.Services.AddSingleton<TransferDeliveryProcessor>();

builder.Services.AddHostedService<GatewayWorkerService>();
builder.Services.AddHostedService<SpoolStartupHostedService>();
builder.Services.AddHostedService<DicomScpHostedService>();
builder.Services.AddHostedService<TransferDeliveryHostedService>();

var host = builder.Build();
host.Run();
