using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>
/// 清理执行前的实时状态快照（用于删除前防御性复核）。
/// </summary>
public sealed record CleanupExecutionCandidate(
    Guid ObjectId,
    string? SopInstanceUid,
    string LocalPath,
    long SizeBytes,
    LocalStorageStatus LocalStorageStatus,
    DateTimeOffset? LocalCreatedAt,
    IReadOnlyList<TransferJobStatus> TransferStatuses,
    ArchiveStatus ArchiveStatus,
    DateTimeOffset? ArchiveVerifiedAt,
    Guid? VerifiedCopyId,
    ArchiveCopyStatus? CopyStatus,
    DateTimeOffset? CopyVerifiedAt,
    long? CopySize,
    string? CopyChecksum,
    long? VerifiedCopySize,
    long StorageSize,
    string StorageChecksum);

public sealed record CleanupPreparedRecord(
    Guid ObjectId,
    string? SopInstanceUid,
    string LocalPath,
    long SizeBytes,
    Guid? VerifiedCopyId,
    string Reason);

public sealed record CreatedCleanupRecord(Guid RecordId, Guid ObjectId);

public sealed record CleanupJobCreationResult(
    CleanupJobRecord Job,
    IReadOnlyList<CreatedCleanupRecord> Records);

public static class CleanupAlertTypes
{
    public const string DeleteFailed = "cleanup_delete_failed";
}

public interface ICleanupExecutionStore
{
    Task<IReadOnlyList<CleanupExecutionCandidate>> GetCandidatesAsync(CancellationToken cancellationToken);

    Task<CleanupJobCreationResult> CreateCleanupJobAsync(
        CleanupJobMode mode,
        IReadOnlyList<CleanupPreparedRecord> records,
        long totalBytes,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken);

    Task MarkRecordDeletedAsync(Guid recordId, DateTimeOffset deletedAt, CancellationToken cancellationToken);

    Task MarkRecordFailedAsync(
        Guid recordId,
        string errorCode,
        string errorMessage,
        DateTimeOffset failedAt,
        CancellationToken cancellationToken);

    Task MarkObjectDeletedAsync(Guid objectId, DateTimeOffset deletedAt, CancellationToken cancellationToken);

    Task FinalizeCleanupJobAsync(
        Guid jobId,
        CleanupJobStatus status,
        int deletedCount,
        int failedCount,
        DateTimeOffset finishedAt,
        CancellationToken cancellationToken);
}

public sealed record CleanupRecordDetails(
    Guid Id,
    Guid CleanupJobId,
    Guid ObjectId,
    string? SopInstanceUid,
    string LocalPath,
    long SizeBytes,
    Guid? VerifiedCopyId,
    string Reason,
    CleanupRecordOutcome Outcome,
    DateTimeOffset? DeletedAt,
    string? ErrorCode,
    string? ErrorMessage);

public interface ICleanupRecordQueryStore
{
    Task<IReadOnlyList<CleanupRecordDetails>> ListByJobAsync(Guid cleanupJobId, CancellationToken cancellationToken);
}

/// <summary>
/// 本地对象文件删除抽象，便于测试注入与删除顺序验证。
/// </summary>
public interface ICleanupFileDeleter
{
    Task DeleteAsync(string fullPath, CancellationToken cancellationToken);
}
