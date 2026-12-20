using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class TransferAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid JobId { get; set; }

    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? EndedAt { get; set; }

    public TransferAttemptResult Result { get; set; } = TransferAttemptResult.Unknown;

    public string? ErrorCode { get; set; }

    public string? ErrorMessage { get; set; }
}
