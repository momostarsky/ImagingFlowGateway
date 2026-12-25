using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

public sealed record ExportJobRecord(
    Guid Id,
    Guid QueryId,
    Guid ProfileId,
    string ProfileSnapshotHash,
    ExportJobStatus Status,
    string DestinationPath,
    int TotalObjects,
    int ExportedObjects,
    int FailedObjects,
    long ReservedBytes,
    string? ManifestSha256,
    string? PackageSha256,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? PausedAt,
    DateTimeOffset? CleanedAt,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    string? ErrorCode,
    string? ErrorMessage,
    string? BurnedInOverrideJson);

public sealed record ExportItemRecord(
    Guid Id,
    Guid ExportJobId,
    Guid ObjectId,
    string OutputPath,
    string OutputSopInstanceUid,
    ExportItemStatus Status,
    string? ErrorCode,
    string? ErrorMessage,
    string? ValidationResult,
    bool BurnedInRisk,
    string? Checksum);

public sealed record ExportCleanupRecordData(
    Guid Id,
    Guid ExportJobId,
    string Path,
    long DeletedBytes,
    string Reason,
    CleanupRecordOutcome Outcome,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeletedAt);

public sealed record ExportCreateRequest(
    ResearchFilter Filter,
    Guid? ProfileId,
    string? ProfileName,
    string? QueryName = null);

public sealed record ExportJobSummary(
    Guid Id,
    Guid QueryId,
    Guid ProfileId,
    string ProfileSnapshotHash,
    ExportJobStatus Status,
    string DestinationPath,
    int TotalObjects,
    int ExportedObjects,
    int FailedObjects,
    long ReservedBytes,
    string? ManifestSha256,
    string? PackageSha256,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? PausedAt,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    string? ErrorCode,
    string? ErrorMessage,
    bool BurnedInOverrideApproved);

public sealed record ExportItemSummary(
    Guid Id,
    Guid ExportJobId,
    Guid ObjectId,
    string OutputPath,
    string OutputSopInstanceUid,
    ExportItemStatus Status,
    string? ErrorCode,
    string? ErrorMessage,
    bool BurnedInRisk,
    string? Checksum);

public sealed record ExportCreateResult(
    bool Success,
    string? ErrorCode,
    string? ErrorMessage,
    ExportJobSummary? Job)
{
    public static ExportCreateResult Succeeded(ExportJobSummary job)
        => new(true, null, null, job);

    public static ExportCreateResult Failed(string errorCode, string errorMessage)
        => new(false, errorCode, errorMessage, null);
}

public enum ExportOperationOutcome
{
    Success,
    NotFound,
    InvalidState,
    Conflict,
    Error,
}

public sealed record ExportOperationResult(
    ExportOperationOutcome Outcome,
    string? ErrorCode,
    string? ErrorMessage,
    ExportJobSummary? Job = null)
{
    public static ExportOperationResult Succeeded(ExportJobSummary? job = null)
        => new(ExportOperationOutcome.Success, null, null, job);

    public static ExportOperationResult Failed(ExportOperationOutcome outcome, string errorCode, string errorMessage)
        => new(outcome, errorCode, errorMessage, null);
}

public sealed record ExportDownloadResult(string FileName, string ContentType, byte[] Content);

public enum ExportCapacityState
{
    Normal,
    Warning,
    Critical,
    Unavailable,
}

public sealed record ExportAreaCapacitySnapshot(
    ExportCapacityState State,
    long CapacityBytes,
    long FreeBytes,
    string? ErrorMessage = null)
{
    public double FreePercent => CapacityBytes <= 0 ? 0 : (double)FreeBytes / CapacityBytes * 100d;
}

public interface IExportAreaCapacityProvider
{
    ExportAreaCapacitySnapshot Sample();
}

public interface IExportReservationCoordinator
{
    bool TryReserve(Guid jobId, long bytes, ExportAreaCapacitySnapshot snapshot, out string? errorCode);

    void Release(Guid jobId);

    bool IsReserved(Guid jobId);

    long ReservedBytes { get; }
}

public interface IExportDownloadTracker
{
    IDisposable BeginDownload(Guid jobId);

    bool IsDownloadActive(Guid jobId);

    bool IsReferenced(Guid jobId);
}

public interface IExportJobStore
{
    Task CreateJobAsync(
        ExportJobRecord job,
        IReadOnlyList<ExportItemRecord> items,
        CancellationToken cancellationToken);

    Task<ExportJobRecord?> GetJobAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<ExportJobRecord>> ListJobsAsync(CancellationToken cancellationToken);

    Task UpdateJobAsync(ExportJobRecord job, CancellationToken cancellationToken);

    Task<IReadOnlyList<ExportItemRecord>> ListItemsAsync(Guid jobId, CancellationToken cancellationToken);

    Task UpdateItemAsync(ExportItemRecord item, CancellationToken cancellationToken);

    Task<IReadOnlyList<ExportJobRecord>> ListCleanupCandidatesAsync(
        DateTimeOffset finishedBefore,
        CancellationToken cancellationToken);

    Task AddCleanupRecordAsync(ExportCleanupRecordData record, CancellationToken cancellationToken);

    Task SaveCleanupOutcomeAsync(
        Guid recordId,
        CleanupRecordOutcome outcome,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken);

    Task MarkJobCleanedAsync(Guid jobId, DateTimeOffset cleanedAt, CancellationToken cancellationToken);
}

public sealed record ExportCleanupResult(
    int ScannedJobs,
    int CleanedJobs,
    int SkippedJobs,
    long DeletedBytes,
    IReadOnlyList<Guid> CleanedJobIds);

public interface IExportCleanupService
{
    Task<ExportCleanupResult> RunAsync(DateTimeOffset now, CancellationToken cancellationToken);
}

public interface IExportJobService
{
    Task<ExportCreateResult> CreateAsync(
        ExportCreateRequest request,
        string actor,
        CancellationToken cancellationToken);

    Task<ExportOperationResult> RunAsync(Guid jobId, string actor, CancellationToken cancellationToken);

    Task<ExportOperationResult> CancelAsync(Guid jobId, string actor, CancellationToken cancellationToken);

    Task<ExportOperationResult> RetryAsync(
        Guid jobId,
        string actor,
        bool includeFailed,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ExportJobSummary>> ListAsync(CancellationToken cancellationToken);

    Task<ExportJobSummary?> GetAsync(Guid jobId, CancellationToken cancellationToken);

    Task<IReadOnlyList<ExportItemSummary>> ListItemsAsync(Guid jobId, CancellationToken cancellationToken);

    Task<ExportDownloadResult?> GetManifestAsync(Guid jobId, CancellationToken cancellationToken);

    Task<ExportDownloadResult?> GetReportAsync(Guid jobId, CancellationToken cancellationToken);

    Task<ExportDownloadResult?> GetPackageAsync(Guid jobId, CancellationToken cancellationToken);

    Task<ExportOperationResult> ApproveBurnedInOverrideAsync(
        Guid jobId,
        string actor,
        string role,
        bool confirm,
        CancellationToken cancellationToken);
}

public static class ExportErrorCodes
{
    public const string StorageCritical = "EXPORT_STORAGE_CRITICAL";
    public const string CapacityInsufficient = "EXPORT_CAPACITY_INSUFFICIENT";
    public const string ProfileNotFound = "EXPORT_PROFILE_NOT_FOUND";
    public const string JobNotFound = "EXPORT_JOB_NOT_FOUND";
    public const string InvalidState = "EXPORT_INVALID_STATE";
    public const string ManifestNotReady = "EXPORT_MANIFEST_NOT_READY";
    public const string ReportNotReady = "EXPORT_REPORT_NOT_READY";
    public const string PackageNotReady = "EXPORT_PACKAGE_NOT_READY";
    public const string SourceObjectMissing = "EXPORT_SOURCE_OBJECT_MISSING";
    public const string SourceFileMissing = "EXPORT_SOURCE_FILE_MISSING";
    public const string PhiScanFailed = "EXPORT_PHI_SCAN_FAILED";
    public const string IoFailed = "EXPORT_IO_FAILED";
    public const string BurnedInOverrideRequired = "EXPORT_BURNED_IN_OVERRIDE_REQUIRED";
    public const string BurnedInOverrideNotAllowed = "EXPORT_BURNED_IN_OVERRIDE_NOT_ALLOWED";
    public const string BurnedInOverrideNotNeeded = "EXPORT_BURNED_IN_OVERRIDE_NOT_NEEDED";
    public const string PausedByStorageProtection = "EXPORT_PAUSED_BY_STORAGE_PROTECTION";
    public const string QueryNotFound = "EXPORT_QUERY_NOT_FOUND";
    public const string ProfileInvalid = "EXPORT_PROFILE_INVALID";
}

public static class ExportAuditActions
{
    public const string DeidentificationMappingAccess = "DEIDENT_MAPPING_ACCESS";
    public const string ReidentifyRequested = "REIDENTIFY_REQUESTED";
    public const string ExportCreated = "EXPORT_CREATED";
    public const string ExportCompleted = "EXPORT_COMPLETED";
    public const string ExportCancelled = "EXPORT_CANCELLED";
    public const string ExportManifestDownloaded = "EXPORT_MANIFEST_DOWNLOADED";
    public const string ExportReportDownloaded = "EXPORT_REPORT_DOWNLOADED";
    public const string ExportPackageDownloaded = "EXPORT_PACKAGE_DOWNLOADED";
    public const string BurnedInOverrideApproved = "DEID_BURNED_IN_OVERRIDE";
    public const string ExportCleanupExecuted = "EXPORT_CLEANUP_EXECUTED";
}
