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

    public string? LeaseOwner { get; set; }

    public DateTimeOffset? LeaseExpiresAt { get; set; }

    public string? LastErrorCode { get; set; }

    public string? LastErrorMessage { get; set; }

    public DateTimeOffset StatusChangedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Guid? RouteRuleId { get; set; }

    public string? RouteSnapshotHash { get; set; }
}
