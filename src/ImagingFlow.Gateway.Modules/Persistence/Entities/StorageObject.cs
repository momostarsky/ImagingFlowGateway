using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class StorageObject
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ObjectId { get; set; }

    public string LocalPath { get; set; } = string.Empty;

    public long LocalSize { get; set; }

    public string ChecksumAlgorithm { get; set; } = "SHA-256";

    public string ChecksumValue { get; set; } = string.Empty;

    public LocalStorageStatus LocalStorageStatus { get; set; } = LocalStorageStatus.Pending;

    public ArchiveStatus ArchiveStatus { get; set; } = ArchiveStatus.NotArchived;

    public DateTimeOffset LocalCreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? ArchiveVerifiedAt { get; set; }

    public DateTimeOffset? LocalDeletedAt { get; set; }
}
