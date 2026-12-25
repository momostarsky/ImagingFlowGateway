using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

public sealed record RestoreSourceCandidate(
    Guid CopyId,
    Guid ObjectId,
    string SopInstanceUid,
    string StudyUid,
    string SeriesUid,
    string SopClassUid,
    string? Modality,
    string? SourceAeTitle,
    string RemotePath,
    long SizeBytes,
    string Checksum,
    string LocalRelativePath);

public interface IRestoreCandidateSource
{
    Task<IReadOnlyList<RestoreSourceCandidate>> GetVerifiedCandidatesAsync(
        string? studyInstanceUid,
        string? seriesInstanceUid,
        CancellationToken cancellationToken);
}

public enum RestoreCommitOutcome
{
    Committed,
    AlreadyRestored,
    ObjectMissing,
    StorageMissing,
    Failed,
}

public sealed record RestoreObjectState(
    Guid ObjectId,
    string SopInstanceUid,
    string LocalRelativePath,
    LocalStorageStatus LocalStorageStatus,
    ArchiveStatus ArchiveStatus,
    long LocalSize,
    string Checksum);

public sealed record RestoreCommitRequest(
    Guid ObjectId,
    Guid CopyId,
    string Actor,
    DateTimeOffset RestoredAt);

public sealed record RestoreCommitResult(
    RestoreCommitOutcome Outcome,
    int CreatedJobCount,
    string? ErrorCode,
    string? ErrorMessage);

public interface IRestoreCommitStore
{
    Task<RestoreObjectState?> GetObjectStateAsync(Guid objectId, CancellationToken cancellationToken);

    Task<RestoreCommitResult> CommitRestoreAsync(RestoreCommitRequest request, CancellationToken cancellationToken);

    Task WriteRestoreAuditAsync(
        Guid objectId,
        string actor,
        AuditOutcome outcome,
        DateTimeOffset occurredAt,
        string? errorCode,
        CancellationToken cancellationToken);

    Task WriteRestoreAlertAsync(
        Guid objectId,
        string sopInstanceUid,
        string errorCode,
        string message,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken);
}

public sealed record ArchiveRestoreItemResult(
    Guid ObjectId,
    string SopInstanceUid,
    bool Success,
    bool AlreadyRestored,
    int CreatedJobCount,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record ArchiveRestoreResult(
    bool Success,
    int Total,
    int RestoredCount,
    int FailedCount,
    IReadOnlyList<ArchiveRestoreItemResult> Items,
    string? ErrorCode,
    string? ErrorMessage);
