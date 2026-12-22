using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Jobs;

namespace ImagingFlow.Gateway.WorkerHost;

/// <summary>
/// 在启动扫描之后执行一次启动 reconciliation，并输出过期租约回收与 spool 扫描汇总报告。
/// </summary>
public sealed partial class StartupReconciliationHostedService : IHostedService
{
    private readonly ILogger<StartupReconciliationHostedService> _logger;
    private readonly IStartupReconciliationService _reconciliationService;

    public StartupReconciliationHostedService(
        ILogger<StartupReconciliationHostedService> logger,
        IStartupReconciliationService reconciliationService)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _reconciliationService = reconciliationService ?? throw new ArgumentNullException(nameof(reconciliationService));
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        StartupReconciliationReport report;
        try
        {
            report = await _reconciliationService.ReconcileAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogReconciliationFailed(_logger, exception);
            throw;
        }

        LogReconciliationCompleted(
            _logger,
            report.ReclaimedJobCount,
            report.QuarantinedFileCount,
            report.MissingObjectFileCount,
            report.InvalidObjectPathCount,
            report.HasSpoolFindings,
            report.SpoolScan?.SpoolRoot ?? string.Empty,
            report.SpoolScan?.ScannedAt);

        if (report.HasSpoolFindings)
        {
            LogSpoolFindingsDetected(
                _logger,
                report.QuarantinedFileCount,
                report.MissingObjectFileCount,
                report.InvalidObjectPathCount,
                report.SpoolScan?.SpoolRoot ?? string.Empty);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(
        EventId = 3401,
        Level = LogLevel.Information,
        Message = "Startup reconciliation completed. ReclaimedJobs={ReclaimedCount} QuarantinedFiles={QuarantinedCount} MissingObjectFiles={MissingObjectCount} InvalidObjectPaths={InvalidPathCount} HasSpoolFindings={HasSpoolFindings} SpoolRoot={SpoolRoot} SpoolScannedAt={SpoolScannedAt}")]
    private static partial void LogReconciliationCompleted(
        ILogger logger,
        int reclaimedCount,
        int quarantinedCount,
        int missingObjectCount,
        int invalidPathCount,
        bool hasSpoolFindings,
        string spoolRoot,
        DateTimeOffset? spoolScannedAt);

    [LoggerMessage(
        EventId = 3402,
        Level = LogLevel.Warning,
        Message = "Startup reconciliation detected spool findings. QuarantinedFiles={QuarantinedCount} MissingObjectFiles={MissingObjectCount} InvalidObjectPaths={InvalidPathCount} SpoolRoot={SpoolRoot}")]
    private static partial void LogSpoolFindingsDetected(
        ILogger logger,
        int quarantinedCount,
        int missingObjectCount,
        int invalidPathCount,
        string spoolRoot);

    [LoggerMessage(
        EventId = 3403,
        Level = LogLevel.Error,
        Message = "Startup reconciliation failed.")]
    private static partial void LogReconciliationFailed(ILogger logger, Exception exception);
}
