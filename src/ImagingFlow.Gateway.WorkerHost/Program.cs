using FellowOakDicom.Network;
using FellowOakDicom.Network.Tls;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Hosting;
using ImagingFlow.Gateway.Delivery;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.Infrastructure.Hosting;
using ImagingFlow.Gateway.Ingestion;
using ImagingFlow.Gateway.Jobs;
using ImagingFlow.Gateway.Licensing;
using ImagingFlow.Gateway.Lifecycle;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Routing;
using ImagingFlow.Gateway.Security.Tls;
using ImagingFlow.Gateway.Storage;
using ImagingFlow.Gateway.WorkerHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);

var descriptor = GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Worker, builder.Configuration);
var databaseOptions = GatewayHostConfiguration.BindDatabaseOptions(builder.Configuration);
var dicomOptions = GatewayHostConfiguration.BindDicomOptions(builder.Configuration);
var storageOptions = GatewayHostConfiguration.BindStorageOptions(builder.Configuration);
var deliveryOptions = GatewayHostConfiguration.BindDeliveryOptions(builder.Configuration);
var observabilityOptions = GatewayHostConfiguration.BindObservabilityOptions(builder.Configuration);
var licensingOptions = GatewayHostConfiguration.BindLicensingOptions(builder.Configuration);

builder.Services.AddSingleton(descriptor);
builder.Services.AddSingleton(descriptor.Options);
builder.Services.AddSingleton(databaseOptions);
builder.Services.AddSingleton(dicomOptions);
builder.Services.AddSingleton(storageOptions);
builder.Services.AddSingleton(deliveryOptions);
builder.Services.AddSingleton(observabilityOptions);
builder.Services.AddGatewayLicensing(licensingOptions);
builder.Services.AddSingleton<ISystemSettingStore, SystemSettingStore>();
builder.Services.AddSingleton<DicomListenerHeartbeatService>();
builder.Services.AddSingleton<IDicomListenerHeartbeat>(services => services.GetRequiredService<DicomListenerHeartbeatService>());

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
builder.Services.AddSingleton<IStorageVolumeStore>(services => services.GetRequiredService<StorageVolumeStore>());
builder.Services.AddSingleton<IDiskCapacityProbe, FileSystemDiskCapacityProbe>();
builder.Services.AddSingleton<ISpoolCapacityState, SpoolCapacityState>();
builder.Services.AddSingleton<SpoolVolumeLockState>();
builder.Services.AddSingleton<IVolumeCapacityProvider, SpoolVolumeCapacityProvider>();
builder.Services.AddSingleton<IStorageAdmissionControl, StorageReservationManager>();
builder.Services.AddSingleton<IReceiveCapacityGuard, ReceiveCapacityGuard>();
builder.Services.AddSingleton<Func<INetworkStream, INetworkStream>>(
    services =>
    {
        var guard = services.GetRequiredService<IReceiveCapacityGuard>();
        var chunkBytes = services.GetRequiredService<StorageOptions>().ReceiveGuardChunkBytes;
        Func<INetworkStream, INetworkStream> wrapper = stream => new CapacityGuardNetworkStream(stream, guard, chunkBytes);
        return wrapper;
    });
builder.Services.AddSingleton<Func<string, string>>(
    services =>
    {
        var layout = services.GetRequiredService<SpoolLayout>();
        Func<string, string> resolver = relativePath => layout.ResolvePath(relativePath);
        return resolver;
    });
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<CleanupJobStore>();
builder.Services.AddSingleton<IStoragePolicyStore, StoragePolicyStore>();
builder.Services.AddSingleton<CleanupExecutionStore>();
builder.Services.AddSingleton<ICleanupExecutionStore>(services => services.GetRequiredService<CleanupExecutionStore>());
builder.Services.AddSingleton<ICleanupRecordQueryStore>(services => services.GetRequiredService<CleanupExecutionStore>());
builder.Services.AddSingleton<ICleanupFileDeleter, FileSystemCleanupFileDeleter>();
builder.Services.AddSingleton<RemoteStorageVolumeStore>();
builder.Services.AddSingleton<IRemoteStorageVolumeStore>(services => services.GetRequiredService<RemoteStorageVolumeStore>());
builder.Services.AddSingleton<IArchiveCandidateSource, ArchiveCandidateSource>();
builder.Services.AddSingleton<ArchiveJobStore>();
builder.Services.AddSingleton<IArchiveJobRepository>(services => services.GetRequiredService<ArchiveJobStore>());
builder.Services.AddSingleton<IArchiveJobQueryService>(services => services.GetRequiredService<ArchiveJobStore>());
builder.Services.AddSingleton<ArchiveJobService>();
builder.Services.AddSingleton<ArchiveCompletionService>();
builder.Services.AddSingleton<IRemoteStorageAdapter>(
    _ => new MountedFileSystemRemoteAdapter(
        storageOptions.Archive.RemoteRootPath,
        TimeSpan.FromSeconds(storageOptions.Archive.OperationTimeoutSeconds)));
builder.Services.AddSingleton<ProtectedCleanupService>();
builder.Services.AddSingleton<ISpoolStartupScanner, SpoolStartupScanner>();
builder.Services.AddSingleton<SpoolScanReportStore>();
builder.Services.AddSingleton<ISpoolScanReportStore>(services => services.GetRequiredService<SpoolScanReportStore>());
builder.Services.AddSingleton<ISpoolScanReportProvider>(services => services.GetRequiredService<SpoolScanReportStore>());
builder.Services.AddSingleton<IRouteRuleStore, RouteRuleStore>();
builder.Services.AddSingleton<ICStorePersistence, CStorePersistence>();
builder.Services.AddSingleton<IAuditEventWriter, AuditEventWriter>();
builder.Services.AddSingleton<IAlertEventStore, AlertStore>();
builder.Services.AddSecurityTls(builder.Configuration);
builder.Services.AddSingleton<ITlsAcceptor, DicomTlsAcceptor>();
builder.Services.AddSingleton<ITlsInitiator, DicomTlsInitiator>();
builder.Services.AddSingleton<ITransferJobTransitionStore, TransferJobTransitionStore>();
builder.Services.AddSingleton<ITransferJobTransitionService, TransferJobTransitionService>();
builder.Services.AddSingleton<ITransferJobStore, TransferJobStore>();
builder.Services.AddSingleton<IJobLeaseStore, JobLeaseStore>();
builder.Services.AddSingleton<ITransferJobPauseStore, JobPauseStore>();
builder.Services.AddSingleton<ITransferJobQueryService, TransferJobQueryStore>();
builder.Services.AddSingleton<IStartupReconciliationService, StartupReconciliationService>();
builder.Services.AddSingleton(
    services =>
    {
        var delivery = services.GetRequiredService<DeliveryOptions>();
        var dicom = services.GetRequiredService<DicomOptions>();
        return new QueueSchedulerOptions
        {
            WorkerCount = delivery.WorkerCount,
            LeaseDuration = TimeSpan.FromSeconds(delivery.LeaseDurationSeconds),
            LeaseRenewInterval = TimeSpan.FromSeconds(delivery.LeaseRenewSeconds),
            PollInterval = TimeSpan.FromSeconds(dicom.DeliveryPollIntervalSeconds),
        };
    });
builder.Services.AddSingleton<QueueScheduler>();
builder.Services.AddSingleton<IRoutingEngine, RoutingEngine>();
builder.Services.AddSingleton<IIngestionValidator, DicomIngestionValidator>();
builder.Services.AddSingleton<ICStoreIngestionService, CStoreIngestionService>();
builder.Services.AddSingleton<IDicomStoreScu, DicomStoreScu>();
builder.Services.AddSingleton(
    services =>
    {
        var options = services.GetRequiredService<DicomOptions>();
        var delivery = services.GetRequiredService<DeliveryOptions>();
        return new TransferDeliveryOptions
        {
            MaxAttempts = options.DeliveryMaxAttempts,
            PollInterval = TimeSpan.FromSeconds(options.DeliveryPollIntervalSeconds),
            RequestTimeout = TimeSpan.FromSeconds(options.DeliveryRequestTimeoutSeconds),
            BaseRetryDelay = TimeSpan.FromSeconds(delivery.BaseRetryDelaySeconds),
            MaxRetryDelay = TimeSpan.FromSeconds(delivery.MaxRetryDelaySeconds),
            JitterRatio = delivery.RetryJitterRatio,
        };
    });
builder.Services.AddSingleton(
    services => new RetryPolicy(services.GetRequiredService<TransferDeliveryOptions>()));
builder.Services.AddSingleton<TransferDeliveryProcessor>();

builder.Services.AddHostedService<GatewayWorkerService>();
builder.Services.AddHostedService<SpoolStartupHostedService>();
builder.Services.AddHostedService<StartupReconciliationHostedService>();
builder.Services.AddHostedService<StorageMonitorService>();
builder.Services.AddHostedService<DicomListenerHeartbeatService>();
builder.Services.AddHostedService<DicomScpHostedService>();
builder.Services.AddHostedService<QueueSchedulerHostedService>();
builder.Services.AddHostedService<StorageSyncWorker>();
builder.Services.AddHostedService<CleanupWorker>();

var host = builder.Build();
host.Run();
