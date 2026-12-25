using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

public static class ArchiveErrorCodes
{
    public const string JobNotFound = "ARCHIVE_JOB_NOT_FOUND";
    public const string CopyNotFound = "ARCHIVE_COPY_NOT_FOUND";
    public const string SyncDisabled = "ARCHIVE_SYNC_DISABLED";
    public const string OutsideWindow = "ARCHIVE_OUTSIDE_WINDOW";
    public const string JobConflict = "ARCHIVE_JOB_CONFLICT";
    public const string NoCandidates = "ARCHIVE_NO_CANDIDATES";
    public const string InvalidQuery = "ARCHIVE_INVALID_QUERY";
    public const string InvalidRequest = "ARCHIVE_INVALID_REQUEST";
    public const string RestoreNotFound = "ARCHIVE_RESTORE_NOT_FOUND";
    public const string RestoreObjectMissing = "ARCHIVE_RESTORE_OBJECT_MISSING";
    public const string RestoreIntegrityFailed = "ARCHIVE_RESTORE_INTEGRITY_FAILED";
    public const string RestoreSizeMismatch = "ARCHIVE_RESTORE_SIZE_MISMATCH";
    public const string RestoreChecksumMismatch = "ARCHIVE_RESTORE_CHECKSUM_MISMATCH";
    public const string RestoreFileMissing = "ARCHIVE_RESTORE_FILE_MISSING";
    public const string RestoreRemoteFailed = "ARCHIVE_RESTORE_REMOTE_FAILED";
    public const string RestoreLocalFailed = "ARCHIVE_RESTORE_LOCAL_FAILED";
    public const string RestoreCommitFailed = "ARCHIVE_RESTORE_COMMIT_FAILED";
    public const string RestoreFailed = "ARCHIVE_RESTORE_FAILED";
    public const string RemoteNotConfigured = "ARCHIVE_REMOTE_NOT_CONFIGURED";
}

public static class ArchiveAttemptErrorCodes
{
    public const string WindowEnded = "ARCHIVE_WINDOW_ENDED";
    public const string Shutdown = "ARCHIVE_SHUTDOWN";
    public const string LocalFileMissing = "ARCHIVE_LOCAL_FILE_MISSING";
    public const string LocalFileSizeMismatch = "ARCHIVE_LOCAL_SIZE_MISMATCH";
    public const string ResumeOffsetInvalid = "ARCHIVE_RESUME_OFFSET_INVALID";
    public const string RemoteProbeFailed = "ARCHIVE_REMOTE_PROBE_FAILED";
    public const string StateConflict = "ARCHIVE_STATE_CONFLICT";
    public const string SizeMismatch = "ARCHIVE_SIZE_MISMATCH";
    public const string ChecksumMismatch = "ARCHIVE_CHECKSUM_MISMATCH";
    public const string RemoteReadFailed = "ARCHIVE_REMOTE_READ_FAILED";
}

public static class ArchiveAlertTypes
{
    public const string SyncFailed = "archive_sync_failed";
    public const string SyncInterrupted = "archive_sync_interrupted";
    public const string RestoreFailed = "archive_restore_failed";
}

public static class ArchiveAuditActions
{
    public const string Verified = "ARCHIVE_VERIFIED";
    public const string Failed = "ARCHIVE_FAILED";
    public const string Restored = "ARCHIVE_RESTORED";
    public const string RestoreFailed = "ARCHIVE_RESTORE_FAILED";
    public const string Retried = "ARCHIVE_JOB_RETRIED";
    public const string CleanupDeleted = "LOCAL_OBJECT_DELETED";
    public const string CleanupFailed = "CLEANUP_DELETE_FAILED";
    public const string CleanupSkipped = "CLEANUP_SKIPPED";
}

/// <summary>
/// 归档候选事实（来自 storage_object、dicom_object、transfer_job、archive_copy 与未完成尝试）。
/// </summary>
public sealed record ArchiveCandidateFacts(
    Guid ObjectId,
    string SopInstanceUid,
    string LocalPath,
    long SizeBytes,
    string Checksum,
    LocalStorageStatus LocalStorageStatus,
    DateTimeOffset LocalCreatedAt,
    IReadOnlyList<TransferJobStatus> TransferStatuses,
    bool HasVerifiedCopy,
    int FailedCopyAttempts = 0,
    DateTimeOffset? LastAttemptAt = null,
    bool HasActiveAttempt = false);

public sealed record ArchiveCandidate(
    Guid ObjectId,
    string SopInstanceUid,
    string LocalPath,
    long SizeBytes,
    string Checksum,
    DateTimeOffset LocalCreatedAt);

public interface IArchiveCandidateSource
{
    Task<IReadOnlyList<ArchiveCandidateFacts>> GetCandidateFactsAsync(CancellationToken cancellationToken);
}

public sealed record ArchiveJobRecord(
    Guid Id,
    ArchiveJobStatus Status,
    string? Window,
    DateTimeOffset? WindowStart,
    DateTimeOffset? WindowEnd,
    int TotalObjects,
    int CompletedObjects,
    int FailedObjects,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? CancelledAt);

public sealed record ArchiveJobCreate(
    DateTimeOffset? WindowStart,
    DateTimeOffset? WindowEnd,
    string? Window,
    int TotalObjects);

public sealed record ArchiveJobProgress(
    Guid JobId,
    int CompletedObjects,
    int FailedObjects);

public sealed record ArchiveAttemptRecord(
    Guid Id,
    Guid ArchiveJobId,
    Guid ObjectId,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    ArchiveAttemptResult Result,
    string? ErrorCode,
    string? ErrorMessage,
    long BytesTransferred,
    long ResumeOffset,
    string? ChecksumRemote);

public sealed record ArchiveAttemptFinish(
    ArchiveAttemptResult Result,
    DateTimeOffset EndedAt,
    long BytesTransferred,
    long ResumeOffset,
    string? ChecksumRemote,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record ArchiveResumeState(
    long ResumeOffset,
    int AttemptCount,
    bool HasVerifiedCopy);

public sealed record ArchiveCopyFailure(
    Guid ObjectId,
    Guid VolumeId,
    string RemotePath,
    long SizeBytes,
    string Checksum,
    int AttemptCount);

public sealed record ArchiveVerifiedCopy(
    Guid ObjectId,
    Guid VolumeId,
    string RemotePath,
    long SizeBytes,
    string Checksum,
    long VerifiedSize,
    DateTimeOffset VerifiedAt,
    int AttemptCount);

public enum ArchiveCommitOutcome
{
    Committed,
    AlreadyVerified,
    NotFound,
    StateConflict,
}

public sealed record ArchiveCommitResult(
    ArchiveCommitOutcome Outcome,
    Guid? CopyId,
    string? ErrorCode,
    string? ErrorMessage);

public interface IArchiveJobRepository
{
    Task<ArchiveJobRecord> CreateJobAsync(ArchiveJobCreate create, CancellationToken cancellationToken);

    Task<ArchiveJobRecord?> GetJobAsync(Guid id, CancellationToken cancellationToken);

    Task<ArchiveJobRecord?> GetActiveJobAsync(CancellationToken cancellationToken);

    Task<bool> TryTransitionJobAsync(
        Guid id,
        ArchiveJobStatus expectedStatus,
        ArchiveJobStatus newStatus,
        int completedObjects,
        int failedObjects,
        DateTimeOffset? startedAt,
        DateTimeOffset? finishedAt,
        DateTimeOffset? cancelledAt,
        CancellationToken cancellationToken);

    Task UpdateJobProgressAsync(Guid id, int completedObjects, int failedObjects, CancellationToken cancellationToken);

    Task<ArchiveResumeState> GetResumeStateAsync(Guid objectId, Guid volumeId, CancellationToken cancellationToken);

    Task<ArchiveAttemptRecord> StartAttemptAsync(
        Guid jobId,
        Guid objectId,
        long resumeOffset,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken);

    Task<ArchiveAttemptRecord> FinishAttemptAsync(
        Guid attemptId,
        ArchiveAttemptFinish finish,
        CancellationToken cancellationToken);

    Task RecordCopyFailureAsync(ArchiveCopyFailure failure, CancellationToken cancellationToken);

    Task<ArchiveCommitResult> CommitVerifiedCopyAsync(ArchiveVerifiedCopy commit, CancellationToken cancellationToken);
}

public sealed record ArchiveJobQuery(
    ArchiveJobStatus? Status,
    int Limit,
    int Offset,
    ArchiveJobSortField SortField = ArchiveJobSortField.StartedAt,
    bool SortDescending = true);

public enum ArchiveJobSortField
{
    StartedAt,
    Id,
    Status,
}

public static class ArchiveJobQueryLimits
{
    public const int DefaultListLimit = 50;
    public const int MaxListLimit = 200;
}

public sealed record ArchiveJobListItem(
    Guid Id,
    ArchiveJobStatus Status,
    string? Window,
    DateTimeOffset? WindowStart,
    DateTimeOffset? WindowEnd,
    int TotalObjects,
    int CompletedObjects,
    int FailedObjects,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? CancelledAt);

public sealed record ArchiveJobAttemptDetails(
    Guid Id,
    Guid ObjectId,
    string? SopInstanceUid,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    ArchiveAttemptResult Result,
    string? ErrorCode,
    string? ErrorMessage,
    long BytesTransferred,
    long ResumeOffset,
    string? ChecksumRemote);

public sealed record ArchiveJobDetails(
    Guid Id,
    ArchiveJobStatus Status,
    string? Window,
    DateTimeOffset? WindowStart,
    DateTimeOffset? WindowEnd,
    int TotalObjects,
    int CompletedObjects,
    int FailedObjects,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? CancelledAt,
    IReadOnlyList<ArchiveJobAttemptDetails> Attempts);

public sealed record ArchiveJobQueryResult(
    IReadOnlyList<ArchiveJobListItem> Items,
    int Total);

public sealed record ArchiveCopyDetails(
    Guid Id,
    Guid ObjectId,
    string SopInstanceUid,
    string StudyUid,
    string SeriesUid,
    Guid VolumeId,
    string RemotePath,
    long Size,
    string Checksum,
    ArchiveCopyStatus Status,
    DateTimeOffset? VerifiedAt,
    long? VerifiedSize,
    int AttemptCount);

public interface IArchiveJobQueryService
{
    Task<ArchiveJobQueryResult> QueryJobsAsync(ArchiveJobQuery query, CancellationToken cancellationToken);

    Task<ArchiveJobDetails?> GetJobAsync(Guid id, CancellationToken cancellationToken);

    Task<ArchiveCopyDetails?> GetCopyBySopInstanceUidAsync(string sopInstanceUid, CancellationToken cancellationToken);
}

public interface IRemoteStorageVolumeStore
{
    Task<Guid> EnsureRemoteVolumeAsync(string path, CancellationToken cancellationToken);
}

public enum ArchiveJobOperationOutcome
{
    Success,
    JobNotFound,
    SyncDisabled,
    OutsideWindow,
    Conflict,
    NoCandidates,
}

public sealed record ArchiveJobOperationResult(
    ArchiveJobOperationOutcome Outcome,
    ArchiveJobListItem? Job,
    string? ErrorCode,
    string? ErrorMessage)
{
    public bool Success => Outcome == ArchiveJobOperationOutcome.Success;
}
