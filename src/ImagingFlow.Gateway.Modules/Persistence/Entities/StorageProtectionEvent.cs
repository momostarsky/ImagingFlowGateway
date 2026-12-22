using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class StorageProtectionEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid? VolumeId { get; set; }

    public StorageProtectionEventType EventType { get; set; }

    public StorageVolumeStatus? FromStatus { get; set; }

    public StorageVolumeStatus? ToStatus { get; set; }

    public string? ReasonCode { get; set; }

    public string? ReasonMessage { get; set; }

    public long CapacityBytes { get; set; }

    public long FreeBytes { get; set; }

    public long ReservedBytes { get; set; }

    public double? ThresholdPercent { get; set; }

    public long? ThresholdBytes { get; set; }

    public string? SopInstanceUid { get; set; }

    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}
