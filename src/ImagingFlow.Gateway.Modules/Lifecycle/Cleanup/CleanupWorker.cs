using ImagingFlow.Gateway.Core.Configuration;
using Microsoft.Extensions.Hosting;

namespace ImagingFlow.Gateway.Lifecycle;

/// <summary>
/// 受保护清理 Worker：仅在策略启用且卷锁有效时运行；异常不终止宿主轮询。
/// </summary>
public sealed class CleanupWorker : BackgroundService
{
    private readonly ProtectedCleanupService _cleanupService;
    private readonly StorageOptions _storageOptions;
    private readonly TimeProvider _timeProvider;

    public CleanupWorker(
        ProtectedCleanupService cleanupService,
        StorageOptions storageOptions,
        TimeProvider? timeProvider = null)
    {
        _cleanupService = cleanupService ?? throw new ArgumentNullException(nameof(cleanupService));
        _storageOptions = storageOptions ?? throw new ArgumentNullException(nameof(storageOptions));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _cleanupService.RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // 清理异常不得终止 Worker 宿主；下个周期重试。
            }

            try
            {
                var interval = TimeSpan.FromSeconds(Math.Max(1, _storageOptions.CleanupPollIntervalSeconds));
                await Task.Delay(interval, _timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
