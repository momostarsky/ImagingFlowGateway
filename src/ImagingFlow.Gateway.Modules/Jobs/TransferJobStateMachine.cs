using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Jobs;

/// <summary>
/// Pure transfer job state transition matrix. All status changes must be validated against this matrix.
/// </summary>
public static class TransferJobStateMachine
{
    private static readonly Dictionary<TransferJobStatus, TransferJobStatus[]> AllowedTransitions =
        new()
        {
            [TransferJobStatus.Pending] =
            [
                TransferJobStatus.InProgress,
                TransferJobStatus.Cancelled,
            ],
            [TransferJobStatus.InProgress] =
            [
                TransferJobStatus.Delivered,
                TransferJobStatus.RetryWait,
                TransferJobStatus.Failed,
                TransferJobStatus.Unknown,
                TransferJobStatus.DeadLetter,
                TransferJobStatus.Pending,
            ],
            [TransferJobStatus.RetryWait] =
            [
                TransferJobStatus.InProgress,
                TransferJobStatus.Cancelled,
                TransferJobStatus.DeadLetter,
            ],
            [TransferJobStatus.Unknown] =
            [
                TransferJobStatus.RetryWait,
                TransferJobStatus.Delivered,
                TransferJobStatus.Failed,
            ],
            [TransferJobStatus.Failed] =
            [
                TransferJobStatus.Pending,
            ],
            [TransferJobStatus.DeadLetter] =
            [
                TransferJobStatus.Pending,
            ],
            [TransferJobStatus.Delivered] = [],
            [TransferJobStatus.Cancelled] = [],
        };

    public static bool CanTransition(TransferJobStatus fromStatus, TransferJobStatus toStatus)
    {
        if (fromStatus == toStatus)
        {
            return false;
        }

        return AllowedTransitions.TryGetValue(fromStatus, out var targets)
            && Array.IndexOf(targets, toStatus) >= 0;
    }

    public static bool IsTerminal(TransferJobStatus status)
        => status is TransferJobStatus.Delivered or TransferJobStatus.Cancelled;

    public static IReadOnlyList<TransferJobStatus> GetAllowedTargets(TransferJobStatus status)
        => AllowedTransitions.TryGetValue(status, out var targets) ? targets : [];
}
