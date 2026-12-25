namespace ImagingFlow.Gateway.Core.Configuration;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    public int MonitorIntervalSeconds { get; set; } = 10;

    public double WarningFreePercent { get; set; } = 20;

    public double CriticalFreePercent { get; set; } = 10;

    public long MinimumFreeSpaceBytes { get; set; }

    public long EmergencyReserveBytes { get; set; } = 268_435_456;

    public double RecoveryHysteresisPercent { get; set; } = 5;

    public long RecoveryBufferBytes { get; set; }

    public long InitialReservationBytes { get; set; } = 16_777_216;

    public long ReservationIncrementBytes { get; set; } = 16_777_216;

    public long ReceiveGuardChunkBytes { get; set; } = 4_194_304;

    public int RetentionDays { get; set; } = 90;

    public bool CleanupEnabled { get; set; }

    public bool AllowCleanupWithoutArchive { get; set; }

    public StorageArchiveOptions Archive { get; set; } = new();

    public int CleanupPollIntervalSeconds { get; set; } = 60;

    public int CleanupMaxObjectsPerBatch { get; set; } = 1000;

    public long CleanupMaxBytesPerBatch { get; set; } = 10L * 1024 * 1024 * 1024;
}
