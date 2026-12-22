using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class StorageVolume
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Path { get; set; } = string.Empty;

    public StorageVolumeKind Kind { get; set; } = StorageVolumeKind.Local;

    public string? Protocol { get; set; }

    public long Capacity { get; set; }

    public long FreeBytes { get; set; }

    public StorageVolumeStatus Status { get; set; } = StorageVolumeStatus.Normal;

    public DateTimeOffset? LastCheckedAt { get; set; }

    public long SpoolUsedBytes { get; set; }

    public long ReservedBytes { get; set; }

    public DateTimeOffset? StateChangedAt { get; set; }
}
