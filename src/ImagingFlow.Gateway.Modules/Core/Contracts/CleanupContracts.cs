using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

public sealed record CleanupObjectFacts(
    Guid ObjectId,
    string? SopInstanceUid,
    long SizeBytes,
    LocalStorageStatus LocalStorageStatus,
    DateTimeOffset? LocalCreatedAt,
    IReadOnlyList<TransferJobStatus> TransferStatuses,
    bool HasVerifiedArchive);

public interface ICleanupFactProvider
{
    Task<IReadOnlyList<CleanupObjectFacts>> GetFactsAsync(CancellationToken cancellationToken);
}

public sealed record CleanupJobRecord(
    Guid Id,
    CleanupJobMode Mode,
    CleanupJobStatus Status,
    int CandidateCount,
    long CandidateBytes,
    int DeletedCount,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    long TotalBytes = 0,
    int FailedCount = 0);

public static class CleanupJobQueryLimits
{
    public const int DefaultListLimit = 50;
    public const int MaxListLimit = 200;
}

public enum CleanupJobSortField
{
    StartedAt,
    Id,
    Status,
}

public sealed record CleanupJobQuery(
    int Limit,
    int Offset,
    CleanupJobSortField SortField = CleanupJobSortField.StartedAt,
    bool SortDescending = true);

public sealed record CleanupJobQueryResult(
    IReadOnlyList<CleanupJobRecord> Items,
    int Total);

public interface ICleanupJobRepository
{
    Task<CleanupJobRecord> CreateDryRunAsync(
        int candidateCount,
        long candidateBytes,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<CleanupJobRecord>> ListRecentAsync(int limit, CancellationToken cancellationToken);

    Task<CleanupJobQueryResult> QueryAsync(CleanupJobQuery query, CancellationToken cancellationToken);
}

public enum RetentionDecisionKind
{
    Retain,
    Candidate,
    HighRiskCandidate,
}

public static class RetentionReasonCodes
{
    public const string LocalNotPersisted = "LOCAL_NOT_PERSISTED";
    public const string TransferIncomplete = "TRANSFER_INCOMPLETE";
    public const string TransferFailed = "TRANSFER_FAILED";
    public const string RetentionNotReached = "RETENTION_NOT_REACHED";
    public const string NoVerifiedArchive = "NO_VERIFIED_ARCHIVE";
    public const string HighRiskNoArchive = "HIGH_RISK_NO_ARCHIVE";
    public const string Candidate = "CANDIDATE";
}

public sealed record RetentionDecision(
    RetentionDecisionKind Kind,
    string ReasonCode,
    string ReasonMessage)
{
    public bool IsCandidate => Kind is RetentionDecisionKind.Candidate or RetentionDecisionKind.HighRiskCandidate;

    public bool IsHighRiskCandidate => Kind == RetentionDecisionKind.HighRiskCandidate;
}

public sealed record CleanupCandidateEvaluation(
    Guid ObjectId,
    string? SopInstanceUid,
    long SizeBytes,
    RetentionDecision Decision);

public sealed record CleanupDryRunResult(
    CleanupJobRecord Job,
    IReadOnlyList<CleanupCandidateEvaluation> Candidates,
    IReadOnlyList<CleanupCandidateEvaluation> Retained);
