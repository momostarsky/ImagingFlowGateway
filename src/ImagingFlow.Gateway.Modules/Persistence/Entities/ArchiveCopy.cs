using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class ArchiveCopy
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ObjectId { get; set; }

    public Guid VolumeId { get; set; }

    public string RemotePath { get; set; } = string.Empty;

    public long Size { get; set; }

    public string Checksum { get; set; } = string.Empty;

    public ArchiveCopyStatus Status { get; set; } = ArchiveCopyStatus.Pending;

    public DateTimeOffset? VerifiedAt { get; set; }

    public long? VerifiedSize { get; set; }

    public int AttemptCount { get; set; }
}
