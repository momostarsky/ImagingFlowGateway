namespace ImagingFlow.Gateway.Api;

public static class CleanupApiErrorCodes
{
    public const string ValidationFailed = "STORAGE_VALIDATION_FAILED";
}

public static class CleanupApiLimits
{
    public const int DefaultLimit = Pagination.DefaultPageSize;
    public const int MaxLimit = Pagination.MaxPageSize;
}

public sealed record CleanupJobResponse(
    Guid Id,
    string Mode,
    string Status,
    int CandidateCount,
    long CandidateBytes,
    int DeletedCount,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    long TotalBytes = 0,
    int FailedCount = 0);

public sealed record CleanupRecordResponse(
    Guid Id,
    Guid CleanupJobId,
    Guid ObjectId,
    string? SopInstanceUid,
    string LocalPath,
    long SizeBytes,
    Guid? VerifiedCopyId,
    string Reason,
    string Outcome,
    DateTimeOffset? DeletedAt,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record CleanupRecordsResponse(
    Guid CleanupJobId,
    IReadOnlyList<CleanupRecordResponse> Records);

public sealed record CleanupDryRunCandidateResponse(
    Guid ObjectId,
    string? SopInstanceUid,
    long SizeBytes,
    string Decision,
    string ReasonCode);

public sealed record CleanupDryRunResponse(
    Guid Id,
    string Mode,
    string Status,
    int CandidateCount,
    long CandidateBytes,
    int DeletedCount,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    int HighRiskCandidateCount,
    IReadOnlyList<CleanupDryRunCandidateResponse> Candidates);
