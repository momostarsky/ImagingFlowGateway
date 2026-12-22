using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Jobs;

/// <summary>
/// 启动 reconciliation：回收过期租约任务，并汇总 M2 启动扫描已生成的报告，不重复扫描或重复标记。
/// </summary>
public sealed class StartupReconciliationService : IStartupReconciliationService
{
    private readonly QueueScheduler _scheduler;
    private readonly ISpoolScanReportProvider _scanReportProvider;
    private readonly TimeProvider _timeProvider;

    public StartupReconciliationService(
        QueueScheduler scheduler,
        ISpoolScanReportProvider scanReportProvider,
        TimeProvider timeProvider)
    {
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        _scanReportProvider = scanReportProvider ?? throw new ArgumentNullException(nameof(scanReportProvider));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<StartupReconciliationReport> ReconcileAsync(CancellationToken cancellationToken)
    {
        var startedAt = _timeProvider.GetUtcNow();
        var reclaimed = await _scheduler.ReclaimExpiredAsync(cancellationToken).ConfigureAwait(false);
        var spoolScan = _scanReportProvider.GetLatest();
        var completedAt = _timeProvider.GetUtcNow();

        return new StartupReconciliationReport(
            startedAt,
            completedAt,
            reclaimed,
            spoolScan);
    }
}
