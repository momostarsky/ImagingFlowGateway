using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Domain;

/// <summary>
/// 归档任务状态机：Pending → Running → Completed/Failed/Cancelled。
/// </summary>
public static class ArchiveJobTransitions
{
    public static bool CanTransition(ArchiveJobStatus from, ArchiveJobStatus to)
    {
        if (from == to)
        {
            return false;
        }

        return from switch
        {
            ArchiveJobStatus.Pending => to is ArchiveJobStatus.Running or ArchiveJobStatus.Cancelled or ArchiveJobStatus.Failed,
            ArchiveJobStatus.Running => to is ArchiveJobStatus.Completed or ArchiveJobStatus.Failed or ArchiveJobStatus.Cancelled,
            _ => false,
        };
    }

    public static bool IsTerminal(ArchiveJobStatus status)
        => status is ArchiveJobStatus.Completed or ArchiveJobStatus.Failed or ArchiveJobStatus.Cancelled;

    public static bool IsActive(ArchiveJobStatus status)
        => status is ArchiveJobStatus.Pending or ArchiveJobStatus.Running;
}
