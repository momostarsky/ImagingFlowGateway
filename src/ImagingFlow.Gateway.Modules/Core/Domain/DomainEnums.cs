namespace ImagingFlow.Gateway.Core.Domain;

public enum DicomNodeRole
{
    Local,
    Remote,
}

public enum TransferJobStatus
{
    Pending,
    InProgress,
    Delivered,
    RetryWait,
    Failed,
    Unknown,
    Cancelled,
    DeadLetter,
}

public enum TransferAttemptResult
{
    Success,
    Failure,
    Unknown,
}

public enum AuditOutcome
{
    Success,
    Failure,
    Denied,
}

public enum StorageVolumeKind
{
    Local,
    Remote,
}

public enum StorageVolumeStatus
{
    Normal,
    Warning,
    Critical,
    Recovery,
    Offline,
}

public enum LocalStorageStatus
{
    Pending,
    Persisted,
    Quarantined,
    Deleted,
    Missing,
}

public enum RoutingStatus
{
    Pending,
    Routed,
    NoRoute,
}

public enum ArchiveStatus
{
    NotArchived,
    Pending,
    Archived,
    Verified,
    Failed,
    Restored,
}

public enum ArchiveJobStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Cancelled,
}

public enum ArchiveAttemptResult
{
    Success,
    Failure,
}

public enum ArchiveCopyStatus
{
    Pending,
    Copied,
    Verified,
    Failed,
}

public enum CleanupJobStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Cancelled,
}

public enum CleanupJobMode
{
    DryRun,
    VerifiedCleanup,
    HighRiskNoArchive,
}

public enum CleanupRecordOutcome
{
    Pending,
    Deleted,
    Failed,
    Skipped,
}

public enum ArchiveRestoreJobRoutingMode
{
    None,
    CurrentRules,
    OriginalDestinations,
}

public enum StorageProtectionEventType
{
    StateChanged,
    CapacityRejected,
    ReceiveAborted,
    StartupConsistency,
    CleanupDryRun,
}

public enum ExportJobStatus
{
    Created,
    Queued,
    Running,
    Completed,
    PartialFailed,
    Failed,
    Cancelled,
    PausedByStorageProtection,
    Rejected,
}

public enum ExportItemStatus
{
    Pending,
    Exported,
    Failed,
    Blocked,
}

public enum DeidentificationProfileType
{
    StrictSafeHarbor,
    LongitudinalShift,
    Custom,
}

public enum DeidentEntityType
{
    Patient,
    Study,
    Series,
    Sop,
    OtherUid,
}
