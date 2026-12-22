namespace ImagingFlow.Gateway.Api;

public static class StorageApiErrorCodes
{
    public const string VolumeNotFound = "STORAGE_VOLUME_NOT_FOUND";
    public const string ValidationFailed = "STORAGE_VALIDATION_FAILED";
    public const string HighRiskConfirmationRequired = "HIGH_RISK_CONFIRMATION_REQUIRED";
}

public sealed record StorageThresholdsResponse(
    double WarningFreePercent,
    double CriticalFreePercent,
    long MinimumFreeSpaceBytes,
    long EmergencyReserveBytes,
    double RecoveryHysteresisPercent,
    long RecoveryBufferBytes,
    long InitialReservationBytes,
    long ReservationIncrementBytes,
    long ReceiveGuardChunkBytes);

public sealed record StorageRejectionSummaryResponse(
    string EventType,
    string? ReasonCode,
    string? ReasonMessage,
    DateTimeOffset OccurredAt,
    string? SopInstanceUid);

public sealed record StorageStatusResponse(
    Guid VolumeId,
    string Path,
    string Status,
    bool ReceptionAllowed,
    long CapacityBytes,
    long FreeBytes,
    double FreePercent,
    long SpoolUsedBytes,
    long ReservedBytes,
    DateTimeOffset? LastCheckedAt,
    DateTimeOffset? StateChangedAt,
    StorageThresholdsResponse Thresholds,
    StorageRejectionSummaryResponse? LastRejection);

public sealed record StorageProtectionEventResponse(
    Guid? Id,
    Guid? VolumeId,
    string EventType,
    string? FromStatus,
    string? ToStatus,
    string? ReasonCode,
    string? ReasonMessage,
    long CapacityBytes,
    long FreeBytes,
    long ReservedBytes,
    double? ThresholdPercent,
    long? ThresholdBytes,
    string? SopInstanceUid,
    DateTimeOffset OccurredAt);

public sealed record StoragePolicyResponse(
    int RetentionDays,
    TimeOnly? SyncWindowStart,
    TimeOnly? SyncWindowEnd,
    bool CleanupEnabled,
    bool AllowCleanupWithoutArchive);

public sealed record StoragePolicyWriteRequest(
    int RetentionDays,
    TimeOnly? SyncWindowStart,
    TimeOnly? SyncWindowEnd,
    bool CleanupEnabled,
    bool AllowCleanupWithoutArchive,
    bool ConfirmHighRisk);
