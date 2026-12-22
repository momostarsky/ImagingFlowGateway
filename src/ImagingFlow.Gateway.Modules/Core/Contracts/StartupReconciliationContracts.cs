namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>
/// 提供 M2 启动扫描最近一次生成的 spool 报告，避免启动 reconciliation 重复扫描或重复隔离。
/// </summary>
public interface ISpoolScanReportProvider
{
    /// <summary>获取最近一次启动扫描报告；尚未扫描时返回 null。</summary>
    SpoolScanReport? GetLatest();
}

/// <summary>
/// 记录 M2 启动扫描报告，供启动 reconciliation 汇总输出。
/// </summary>
public interface ISpoolScanReportStore : ISpoolScanReportProvider
{
    /// <summary>保存最近一次启动扫描报告。</summary>
    void SetLatest(SpoolScanReport report);
}

/// <summary>
/// 启动 reconciliation 输出报告。
/// </summary>
public sealed record StartupReconciliationReport(
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    IReadOnlyList<Guid> ReclaimedJobIds,
    SpoolScanReport? SpoolScan)
{
    /// <summary>回收的过期租约任务数。</summary>
    public int ReclaimedJobCount => ReclaimedJobIds.Count;

    /// <summary>M2 启动扫描隔离文件数（临时残留、incoming 残留与孤儿文件）。</summary>
    public int QuarantinedFileCount => SpoolScan?.QuarantinedFiles.Count ?? 0;

    /// <summary>M2 启动扫描缺失对象文件数。</summary>
    public int MissingObjectFileCount => SpoolScan?.MissingObjectFiles.Count ?? 0;

    /// <summary>M2 启动扫描非法对象路径数。</summary>
    public int InvalidObjectPathCount => SpoolScan?.InvalidObjectPaths.Count ?? 0;

    /// <summary>是否存在任何 spool 扫描发现项。</summary>
    public bool HasSpoolFindings =>
        QuarantinedFileCount > 0 || MissingObjectFileCount > 0 || InvalidObjectPathCount > 0;
}

/// <summary>
/// 启动 reconciliation 服务：回收过期租约任务并汇总启动扫描报告。
/// </summary>
public interface IStartupReconciliationService
{
    /// <summary>执行一次启动 reconciliation，不重复触发 spool 扫描。</summary>
    Task<StartupReconciliationReport> ReconcileAsync(CancellationToken cancellationToken);
}
