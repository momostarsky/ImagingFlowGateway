using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.WorkerHost;

/// <summary>
/// DICOM 监听心跳上报契约，供 SCP 宿主服务报告监听启动与停止。
/// </summary>
public interface IDicomListenerHeartbeat
{
    Task ReportListeningAsync(CancellationToken cancellationToken);

    Task ReportStoppedAsync(CancellationToken cancellationToken);
}

/// <summary>
/// 将 worker.dicom_listener 状态写入 system_setting，并在监听期间周期刷新 updatedAt。
/// </summary>
public sealed partial class DicomListenerHeartbeatService : BackgroundService, IDicomListenerHeartbeat
{
    private readonly ISystemSettingStore _settingStore;
    private readonly DicomOptions _dicomOptions;
    private readonly ObservabilityOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DicomListenerHeartbeatService> _logger;
    private readonly object _gate = new();
    private string _status = DicomListenerHeartbeat.StatusStopped;

    public DicomListenerHeartbeatService(
        ISystemSettingStore settingStore,
        DicomOptions dicomOptions,
        ObservabilityOptions options,
        ILogger<DicomListenerHeartbeatService> logger,
        TimeProvider? timeProvider = null)
    {
        _settingStore = settingStore ?? throw new ArgumentNullException(nameof(settingStore));
        _dicomOptions = dicomOptions ?? throw new ArgumentNullException(nameof(dicomOptions));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task ReportListeningAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _status = DicomListenerHeartbeat.StatusListening;
        }

        return PersistAsync(cancellationToken);
    }

    public Task ReportStoppedAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _status = DicomListenerHeartbeat.StatusStopped;
        }

        return PersistAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.DicomListenerHeartbeatIntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            await PersistAsync(stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task PersistAsync(CancellationToken cancellationToken)
    {
        string status;
        lock (_gate)
        {
            status = _status;
        }

        var snapshot = new DicomListenerHeartbeatSnapshot(
            status,
            _dicomOptions.ListenIpAddress,
            _dicomOptions.ListenPort,
            _dicomOptions.AeTitle,
            _timeProvider.GetUtcNow());
        var payload = DicomListenerHeartbeat.Serialize(snapshot);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await _settingStore
                .SetAsync(DicomListenerHeartbeat.SettingKey, payload, snapshot.UpdatedAt, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogHeartbeatWriteFailed(_logger, DicomListenerHeartbeat.SettingKey, "timeout");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 宿主停止期间不再重试。
        }
        catch (Exception exception)
        {
            LogHeartbeatWriteException(_logger, DicomListenerHeartbeat.SettingKey, exception);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to persist DICOM listener heartbeat {SettingKey}: {Reason}")]
    private static partial void LogHeartbeatWriteFailed(ILogger logger, string settingKey, string reason);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to persist DICOM listener heartbeat {SettingKey}.")]
    private static partial void LogHeartbeatWriteException(ILogger logger, string settingKey, Exception exception);
}
