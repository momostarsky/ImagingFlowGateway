namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class StoragePolicy
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public int RetentionDays { get; set; }

    public TimeOnly? SyncWindowStart { get; set; }

    public TimeOnly? SyncWindowEnd { get; set; }

    public bool CleanupEnabled { get; set; }

    public bool AllowCleanupWithoutArchive { get; set; }
}
