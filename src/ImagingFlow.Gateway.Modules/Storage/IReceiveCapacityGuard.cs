using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Storage;

public sealed record ReceiveCapacityCheck(
    bool Allowed,
    string? ErrorCode,
    string? ErrorMessage,
    long FreeBytes,
    long ThresholdBytes);

/// <summary>
/// Live receive-side capacity check sampled independently of the periodic monitor.
/// </summary>
public interface IReceiveCapacityGuard
{
    ReceiveCapacityCheck Check();

    Task ReportAbortAsync(ReceiveCapacityCheck check, CancellationToken cancellationToken);
}
