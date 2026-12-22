namespace ImagingFlow.Gateway.WorkerHost;

/// <summary>
/// 线程安全保存最近一次启动 spool 扫描报告，供启动 reconciliation 汇总输出。
/// </summary>
public sealed class SpoolScanReportStore : ImagingFlow.Gateway.Core.Contracts.ISpoolScanReportStore
{
    private ImagingFlow.Gateway.Core.Contracts.SpoolScanReport? _latest;

    public ImagingFlow.Gateway.Core.Contracts.SpoolScanReport? GetLatest() => Volatile.Read(ref _latest);

    public void SetLatest(ImagingFlow.Gateway.Core.Contracts.SpoolScanReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        Volatile.Write(ref _latest, report);
    }
}
