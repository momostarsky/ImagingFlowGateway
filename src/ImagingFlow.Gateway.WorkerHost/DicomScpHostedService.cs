using System.Text;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Tls;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.Ingestion;
using ImagingFlow.Gateway.Security.Tls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ImagingFlow.Gateway.WorkerHost;

/// <summary>
/// Hosts the gateway C-STORE SCP that receives DICOM objects from remote SCUs.
/// </summary>
public sealed partial class DicomScpHostedService : BackgroundService
{
    private readonly ILogger<DicomScpHostedService> _logger;
    private readonly DicomOptions _options;
    private readonly ICStoreIngestionService _ingestionService;
    private readonly ISpoolStorage _spoolStorage;
    private readonly IAuditEventWriter _auditEventWriter;
    private readonly IIngestionValidator _ingestionValidator;
    private readonly IStorageAdmissionControl? _admissionControl;
    private readonly Func<INetworkStream, INetworkStream>? _networkStreamWrapper;
    private readonly IStorageProtectionEventWriter? _storageEventWriter;
    private readonly IDicomListenerHeartbeat? _heartbeat;
    private readonly ITlsAcceptor? _tlsAcceptor;

    public DicomScpHostedService(
        ILogger<DicomScpHostedService> logger,
        DicomOptions options,
        ICStoreIngestionService ingestionService,
        ISpoolStorage spoolStorage,
        IAuditEventWriter auditEventWriter,
        IIngestionValidator ingestionValidator,
        IStorageAdmissionControl? admissionControl = null,
        Func<INetworkStream, INetworkStream>? networkStreamWrapper = null,
        IStorageProtectionEventWriter? storageEventWriter = null,
        IDicomListenerHeartbeat? heartbeat = null,
        ITlsAcceptor? tlsAcceptor = null,
        TlsOptions? tlsOptions = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _ingestionService = ingestionService ?? throw new ArgumentNullException(nameof(ingestionService));
        _spoolStorage = spoolStorage ?? throw new ArgumentNullException(nameof(spoolStorage));
        _auditEventWriter = auditEventWriter ?? throw new ArgumentNullException(nameof(auditEventWriter));
        _ingestionValidator = ingestionValidator ?? throw new ArgumentNullException(nameof(ingestionValidator));
        _admissionControl = admissionControl;
        _networkStreamWrapper = networkStreamWrapper;
        _storageEventWriter = storageEventWriter;
        _heartbeat = heartbeat;
        _tlsAcceptor = tlsOptions?.Enabled == true ? tlsAcceptor : null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DicomRuntime.EnsureInitialized();

        var provider = DicomRuntime.ServiceProvider;
        var dependencies = provider.GetRequiredService<DicomServerDependencies>();
        var scope = provider.CreateScope();

        var server = new GatewayCStoreScpServer(
            dependencies,
            _ingestionService,
            _spoolStorage,
            _options,
            auditEventWriter: _auditEventWriter,
            ingestionValidator: _ingestionValidator,
            admissionControl: _admissionControl,
            networkStreamWrapper: _networkStreamWrapper,
            storageEventWriter: _storageEventWriter)
        {
            ServiceScope = scope,
        };

        Task? listenTask = null;
        try
        {
            listenTask = server.StartAsync(
                _options.ListenIpAddress,
                _options.ListenPort,
                _tlsAcceptor,
                Encoding.ASCII,
                DicomScpOptionsFactory.CreateServiceOptions(_options),
                null,
                DicomScpOptionsFactory.CreateServerOptions(_options));

            await WaitUntilListeningAsync(server, listenTask, stoppingToken).ConfigureAwait(false);
            LogListening(_logger, _options.ListenIpAddress, _options.ListenPort, _options.AeTitle);
            if (_heartbeat is not null)
            {
                await _heartbeat.ReportListeningAsync(CancellationToken.None).ConfigureAwait(false);
            }

            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Expected during graceful host shutdown.
            }
        }
        finally
        {
            server.Stop();
            if (listenTask is not null)
            {
                try
                {
                    await listenTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected during shutdown.
                }
                catch (Exception exception)
                {
                    LogListenerStoppedWithError(_logger, exception);
                }
            }

            server.Dispose();
            scope.Dispose();
            if (_heartbeat is not null)
            {
                await _heartbeat.ReportStoppedAsync(CancellationToken.None).ConfigureAwait(false);
            }

            LogStopped(_logger);
        }
    }

    private static async Task WaitUntilListeningAsync(
        GatewayCStoreScpServer server,
        Task listenTask,
        CancellationToken cancellationToken)
    {
        while (!server.IsListening)
        {
            if (listenTask.IsFaulted)
            {
                await listenTask.ConfigureAwait(false);
            }

            if (listenTask.IsCompleted)
            {
                throw new InvalidOperationException(
                    "The DICOM SCP listener stopped before it started listening.",
                    server.Exception);
            }

            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromMilliseconds(25), cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "DICOM SCP listening on {IpAddress}:{Port} with AE Title {AeTitle}")]
    private static partial void LogListening(ILogger logger, string ipAddress, int port, string aeTitle);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "DICOM SCP listener stopped with an error.")]
    private static partial void LogListenerStoppedWithError(ILogger logger, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "DICOM SCP stopped.")]
    private static partial void LogStopped(ILogger logger);
}
