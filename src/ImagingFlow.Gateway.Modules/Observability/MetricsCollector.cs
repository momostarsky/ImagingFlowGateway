using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Observability;

public interface IMetricsCollector
{
    GatewayMetricsSnapshot? Latest { get; }

    Task<GatewayMetricsSnapshot> CollectAsync(CancellationToken cancellationToken);
}

/// <summary>
/// 聚合数据库、Spool 存储卷与清理候选数，生成指标快照。
/// 每次采集都读取最新状态，采集失败向上抛出由 API 映射为 METRICS_UNAVAILABLE。
/// </summary>
public sealed class MetricsCollector : IMetricsCollector
{
    private readonly IObservabilityMetricsDataSource _metricsDataSource;
    private readonly IStorageVolumeStore _volumeStore;
    private readonly ICleanupCandidateMetricsProvider _cleanupCandidateProvider;
    private readonly TimeProvider _timeProvider;
    private readonly string _spoolPath;
    private volatile GatewayMetricsSnapshot? _latest;

    public MetricsCollector(
        IObservabilityMetricsDataSource metricsDataSource,
        IStorageVolumeStore volumeStore,
        ICleanupCandidateMetricsProvider cleanupCandidateProvider,
        string spoolPath,
        TimeProvider? timeProvider = null)
    {
        _metricsDataSource = metricsDataSource ?? throw new ArgumentNullException(nameof(metricsDataSource));
        _volumeStore = volumeStore ?? throw new ArgumentNullException(nameof(volumeStore));
        _cleanupCandidateProvider = cleanupCandidateProvider ?? throw new ArgumentNullException(nameof(cleanupCandidateProvider));
        if (string.IsNullOrWhiteSpace(spoolPath))
        {
            throw new ArgumentException("Spool path must not be empty.", nameof(spoolPath));
        }

        _spoolPath = spoolPath;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public GatewayMetricsSnapshot? Latest => _latest;

    public async Task<GatewayMetricsSnapshot> CollectAsync(CancellationToken cancellationToken)
    {
        var data = await _metricsDataSource.GetMetricsDataAsync(cancellationToken).ConfigureAwait(false);
        var volume = await _volumeStore.GetSnapshotByPathAsync(_spoolPath, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Spool storage volume snapshot is unavailable.");
        var cleanupCandidates = await _cleanupCandidateProvider
            .GetCleanupCandidateCountAsync(_timeProvider.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);

        var snapshot = new GatewayMetricsSnapshot(
            data.JobsByStatus.ToDictionary(pair => pair.Key, pair => pair.Value),
            data.DeliveryAttemptsTotal,
            data.DeliveryAttemptsFailed,
            GatewayMetrics.CalculateSuccessRate(data.DeliveryAttemptsTotal, data.DeliveryAttemptsFailed),
            data.DeliveryDurationsSeconds.ToArray(),
            volume.FreeBytes,
            volume.SpoolUsedBytes,
            volume.ReservedBytes,
            data.ReceptionRejectedByReason.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            Math.Max(0, cleanupCandidates));
        _latest = snapshot;
        return snapshot;
    }
}

/// <summary>
/// 周期刷新指标快照，确保数据库聚合结果按配置周期更新。
/// </summary>
public sealed partial class MetricsCollectionService : BackgroundService
{
    private readonly IMetricsCollector _collector;
    private readonly ObservabilityOptions _options;
    private readonly ILogger<MetricsCollectionService> _logger;

    public MetricsCollectionService(
        IMetricsCollector collector,
        ObservabilityOptions options,
        ILogger<MetricsCollectionService> logger)
    {
        _collector = collector ?? throw new ArgumentNullException(nameof(collector));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.MetricsRefreshIntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await _collector.CollectAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogMetricsRefreshFailed(_logger, exception);
            }
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Periodic metrics refresh failed; the next scrape still reads live state.")]
    private static partial void LogMetricsRefreshFailed(ILogger logger, Exception exception);
}
