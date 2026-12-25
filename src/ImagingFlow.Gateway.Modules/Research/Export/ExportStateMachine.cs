using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Research.Export;

/// <summary>导出任务状态机：拒绝非法迁移，终态不再接受运行迁移。</summary>
public static class ExportStateMachine
{
    public static bool IsTerminal(ExportJobStatus status)
        => status is ExportJobStatus.Completed
            or ExportJobStatus.PartialFailed
            or ExportJobStatus.Failed
            or ExportJobStatus.Cancelled
            or ExportJobStatus.Rejected;

    public static bool CanTransition(ExportJobStatus from, ExportJobStatus to)
    {
        if (from == to)
        {
            return false;
        }

        return from switch
        {
            ExportJobStatus.Created or ExportJobStatus.Queued => to is ExportJobStatus.Running
                or ExportJobStatus.Cancelled
                or ExportJobStatus.Rejected
                or ExportJobStatus.Failed,
            ExportJobStatus.Running => to is ExportJobStatus.Completed
                or ExportJobStatus.PartialFailed
                or ExportJobStatus.Failed
                or ExportJobStatus.PausedByStorageProtection
                or ExportJobStatus.Cancelled,
            ExportJobStatus.PausedByStorageProtection => to is ExportJobStatus.Running
                or ExportJobStatus.Cancelled,
            _ => false,
        };
    }

    public static bool CanResumeOrRetry(ExportJobStatus status)
        => status is ExportJobStatus.Created
            or ExportJobStatus.Queued
            or ExportJobStatus.Running
            or ExportJobStatus.PausedByStorageProtection
            or ExportJobStatus.Failed
            or ExportJobStatus.PartialFailed;
}
