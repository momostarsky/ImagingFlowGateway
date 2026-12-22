using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

public sealed record SpoolQuarantinedFile(
    string OriginalPath,
    string QuarantinePath,
    string Reason,
    long SizeBytes);

public sealed record SpoolScanReport(
    DateTimeOffset ScannedAt,
    string SpoolRoot,
    IReadOnlyList<SpoolQuarantinedFile> QuarantinedFiles,
    IReadOnlyList<string> MissingObjectFiles,
    IReadOnlyList<string> InvalidObjectPaths)
{
    public int TempFilesQuarantined => QuarantinedFiles.Count(item => item.Reason == SpoolScanReasons.TempResidue);

    public int IncomingFilesQuarantined => QuarantinedFiles.Count(item => item.Reason == SpoolScanReasons.IncomingResidue);

    public int OrphanFilesQuarantined => QuarantinedFiles.Count(item => item.Reason == SpoolScanReasons.OrphanObject);
}

public static class SpoolScanReasons
{
    public const string TempResidue = "STARTUP_TEMP_RESIDUE";
    public const string IncomingResidue = "STARTUP_INCOMING_RESIDUE";
    public const string OrphanObject = "ORPHAN_OBJECT_FILE";
}

public interface ISpoolObjectIndex
{
    Task<IReadOnlyList<string>> GetKnownObjectPathsAsync(CancellationToken cancellationToken);
}

public interface ISpoolStartupScanner
{
    Task<SpoolScanReport> ScanAsync(CancellationToken cancellationToken);
}

public sealed record StorageProtectionEventEntry(
    Guid? VolumeId,
    StorageProtectionEventType EventType,
    StorageVolumeStatus? FromStatus,
    StorageVolumeStatus? ToStatus,
    string? ReasonCode,
    string? ReasonMessage,
    long CapacityBytes,
    long FreeBytes,
    long ReservedBytes,
    double? ThresholdPercent,
    long? ThresholdBytes,
    string? SopInstanceUid,
    DateTimeOffset OccurredAt,
    Guid? Id = null);

public interface IStorageProtectionEventWriter
{
    Task WriteAsync(StorageProtectionEventEntry entry, CancellationToken cancellationToken);
}

public static class StorageEventQueryLimits
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;
}

public enum StorageProtectionEventSortField
{
    OccurredAt,
    Id,
    EventType,
}

public sealed record StorageProtectionEventQuery(
    DateTimeOffset? From,
    DateTimeOffset? To,
    StorageProtectionEventType? EventType,
    int Limit,
    int Offset = 0,
    StorageProtectionEventSortField SortField = StorageProtectionEventSortField.OccurredAt,
    bool SortDescending = true);

public sealed record StorageProtectionEventQueryResult(
    IReadOnlyList<StorageProtectionEventEntry> Items,
    int Total);

public interface IStorageProtectionEventQueryStore
{
    Task<StorageProtectionEventQueryResult> QueryAsync(
        StorageProtectionEventQuery query,
        CancellationToken cancellationToken);

    Task<StorageProtectionEventEntry?> GetLatestRejectionAsync(CancellationToken cancellationToken);
}

public sealed record StoragePolicySnapshot(
    int RetentionDays,
    TimeOnly? SyncWindowStart,
    TimeOnly? SyncWindowEnd,
    bool CleanupEnabled,
    bool AllowCleanupWithoutArchive);

public enum StoragePolicyUpdateStatus
{
    Success,
    ValidationFailed,
    HighRiskConfirmationRequired,
}

public sealed record StoragePolicyUpdateResult(
    StoragePolicyUpdateStatus Status,
    StoragePolicySnapshot? Policy,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static StoragePolicyUpdateResult Succeeded(StoragePolicySnapshot policy)
        => new(StoragePolicyUpdateStatus.Success, policy ?? throw new ArgumentNullException(nameof(policy)), null, null);

    public static StoragePolicyUpdateResult Failed(
        StoragePolicyUpdateStatus status,
        string errorCode,
        string errorMessage)
        => new(status, null, errorCode, errorMessage);
}

public interface IStoragePolicyStore
{
    Task<StoragePolicySnapshot> GetOrCreateAsync(CancellationToken cancellationToken);

    Task<StoragePolicyUpdateResult> UpdateAsync(
        StoragePolicySnapshot policy,
        bool confirmHighRisk,
        CancellationToken cancellationToken);
}

public sealed record SpoolMissingObjectResult(Guid ObjectId, string? SopInstanceUid);

public sealed record StorageVolumeRef(Guid Id, string Path);

public sealed record StorageVolumeSnapshot(
    Guid VolumeId,
    string Path,
    StorageVolumeStatus Status,
    long CapacityBytes,
    long FreeBytes,
    long SpoolUsedBytes,
    long ReservedBytes,
    DateTimeOffset? LastCheckedAt,
    DateTimeOffset? StateChangedAt);

public interface IStorageVolumeStore
{
    Task<StorageVolumeRef> EnsureVolumeAsync(string path, CancellationToken cancellationToken);

    Task UpdateSnapshotAsync(
        Guid volumeId,
        long capacityBytes,
        long freeBytes,
        long spoolUsedBytes,
        long reservedBytes,
        StorageVolumeStatus status,
        DateTimeOffset checkedAt,
        DateTimeOffset? stateChangedAt,
        CancellationToken cancellationToken);

    Task<StorageVolumeSnapshot?> GetSnapshotByPathAsync(string path, CancellationToken cancellationToken);
}

public sealed record StorageCapacitySnapshot(
    Guid? VolumeId,
    bool Available,
    long CapacityBytes,
    long FreeBytes,
    double FreePercent,
    long SpoolUsedBytes,
    long ReservedBytes,
    StorageVolumeStatus Status,
    DateTimeOffset CheckedAt,
    DateTimeOffset? StateChangedAt,
    string? ErrorCode)
{
    public bool ReceptionAllowed => Available && Status is StorageVolumeStatus.Normal or StorageVolumeStatus.Warning;
}

public interface ISpoolCapacityState
{
    StorageCapacitySnapshot? Current { get; }

    long ReservedBytes { get; }

    void Publish(StorageCapacitySnapshot snapshot);

    void SetReservedBytes(long reservedBytes);
}

public interface IVolumeCapacityProvider
{
    string VolumeKey { get; }

    StorageCapacitySnapshot? Current { get; }
}

public enum StorageAdmissionRejectionReason
{
    StorageProtectionCritical,
    InsufficientCapacity,
    VolumeLockNotHeld,
    ProbeUnavailable,
}

public sealed record StorageAdmissionRejection(
    StorageAdmissionRejectionReason Reason,
    string ErrorCode,
    string Message);

public sealed record StorageAdmissionResult(
    bool Granted,
    IStorageReservationLease? Lease,
    StorageAdmissionRejection? Rejection)
{
    public static StorageAdmissionResult Allowed(IStorageReservationLease lease)
        => new(true, lease ?? throw new ArgumentNullException(nameof(lease)), null);

    public static StorageAdmissionResult Rejected(StorageAdmissionRejection rejection)
        => new(false, null, rejection ?? throw new ArgumentNullException(nameof(rejection)));
}

public interface IStorageReservationLease : IAsyncDisposable
{
    Guid LeaseId { get; }

    long ReservedBytes { get; }

    long WrittenBytes { get; }

    bool IsActive { get; }

    Task<bool> EnsureCapacityAsync(long totalWrittenBytes, CancellationToken cancellationToken);

    void Commit(long actualBytes);

    void Release();
}

public interface IStorageAdmissionControl
{
    long ReservedBytes { get; }

    bool IsEnabled { get; }

    Task<StorageAdmissionResult> TryBeginAsync(string? sopInstanceUid, CancellationToken cancellationToken);
}

public sealed class StorageCapacityException : Exception
{
    public StorageCapacityException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

public sealed record DiskCapacitySample(
    bool Available,
    long CapacityBytes,
    long FreeBytes,
    long SpoolUsedBytes,
    string? ErrorCode);

public interface IDiskCapacityProbe
{
    DiskCapacitySample Sample(string spoolPath);
}

public interface ISpoolConsistencyStore
{
    Task<IReadOnlyList<SpoolMissingObjectResult>> MarkMissingAsync(
        IReadOnlyList<string> relativePaths,
        DateTimeOffset detectedAt,
        CancellationToken cancellationToken);
}
