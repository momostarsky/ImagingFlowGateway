using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class TransferJob
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ObjectId { get; set; }

    public Guid DestinationId { get; set; }

    public TransferJobStatus Status { get; set; } = TransferJobStatus.Pending;

    public int Attempts { get; set; }

    public DateTimeOffset? NextRetryAt { get; set; }
}
