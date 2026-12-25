using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

public sealed record CStoreMetadata(
    string SopInstanceUid,
    string SopClassUid,
    string StudyInstanceUid,
    string SeriesInstanceUid,
    string? Modality,
    string? StudyDescription,
    string TransferSyntaxUid,
    string? SourceAeTitle,
    DateOnly? StudyDate = null,
    DateOnly? SeriesDate = null,
    string? BodyPartExamined = null);

public sealed record CStoreIngestionRequest(
    string TempFilePath,
    CStoreMetadata Metadata,
    long SizeBytes,
    string Sha256,
    IStorageReservationLease? ReservationLease = null);

public enum CStoreFailureKind
{
    None,
    Validation,
    Capacity,
    Storage,
    Routing,
    Persistence,
}

public sealed record CStoreIngestionResult(
    bool Success,
    CStoreFailureKind FailureKind,
    string? ErrorCode,
    string? ErrorMessage,
    Guid? ObjectId,
    int JobCount)
{
    public static CStoreIngestionResult Succeeded(Guid objectId, int jobCount)
        => new(true, CStoreFailureKind.None, null, null, objectId, jobCount);

    public static CStoreIngestionResult Failed(CStoreFailureKind kind, string errorCode, string errorMessage)
        => new(false, kind, errorCode, errorMessage, null, 0);
}

public interface ICStoreIngestionService
{
    Task<CStoreIngestionResult> IngestAsync(CStoreIngestionRequest request, CancellationToken cancellationToken);
}

public sealed record SpoolWriteResult(
    Guid ObjectId,
    string RelativePath,
    string FullPath,
    long SizeBytes,
    string Sha256);

public interface ISpoolStorage
{
    Task<SpoolWriteResult> WriteAsync(string sourcePath, Guid objectId, string sopInstanceUid, CancellationToken cancellationToken);

    Task<SpoolWriteResult> WriteAsync(
        string sourcePath,
        Guid objectId,
        string sopInstanceUid,
        IStorageReservationLease? reservationLease,
        CancellationToken cancellationToken)
        => WriteAsync(sourcePath, objectId, sopInstanceUid, cancellationToken);

    Task QuarantineAsync(string sourcePath, string reason, CancellationToken cancellationToken);

    Task<string?> QuarantineWithResultAsync(string sourcePath, string reason, CancellationToken cancellationToken)
        => QuarantineAsync(sourcePath, reason, cancellationToken).ContinueWith(
            _ => (string?)null,
            cancellationToken,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    string ResolvePath(string relativePath);
}

public sealed record RouteRuleData(
    Guid Id,
    int Priority,
    string Conditions,
    Guid[] DestinationIds,
    bool Enabled);

public sealed record DicomNodeData(
    Guid Id,
    string Name,
    string AeTitle,
    string? Host,
    int Port,
    bool Enabled,
    bool UseTls = false);

public static class CStoreErrorCodes
{
    public const string NoRoute = "NO_ROUTE";
    public const string NoRouteRules = "NO_ROUTE_RULES";
    public const string NoMatchingRule = "NO_MATCHING_RULE";
}

public sealed record RoutingDecision(
    bool Matched,
    Guid[] DestinationIds,
    Guid? RuleId,
    string? Reason,
    string? RouteSnapshotHash = null)
{
    public static RoutingDecision NoRoute(string reason)
        => new(false, [], null, reason);
}

public interface IRoutingEngine
{
    Task<RoutingDecision> RouteAsync(CStoreMetadata metadata, CancellationToken cancellationToken);
}

public interface IRouteRuleStore
{
    Task<IReadOnlyList<RouteRuleData>> GetEnabledRulesAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<DicomNodeData>> GetEnabledNodesAsync(CancellationToken cancellationToken);
}

public sealed record PersistedObjectData(
    Guid ObjectId,
    CStoreMetadata Metadata,
    string RelativePath,
    long SizeBytes,
    string Sha256,
    Guid[] DestinationIds,
    Guid? RuleId,
    string? RouteSnapshotHash = null);

public sealed record PersistedObjectResult(
    bool Success,
    Guid? ObjectId,
    int JobCount,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static PersistedObjectResult Succeeded(Guid objectId, int jobCount)
        => new(true, objectId, jobCount, null, null);

    public static PersistedObjectResult Failed(string errorCode, string errorMessage)
        => new(false, null, 0, errorCode, errorMessage);
}

public interface ICStorePersistence
{
    Task<PersistedObjectResult> PersistAsync(PersistedObjectData data, CancellationToken cancellationToken);
}

public sealed record TransferJobClaim(
    Guid JobId,
    Guid ObjectId,
    Guid DestinationId,
    int Attempts,
    string SopInstanceUid,
    string FilePath,
    string Checksum,
    long SizeBytes);

public sealed record DicomObjectData(
    Guid Id,
    string SopInstanceUid,
    string FilePath,
    string Checksum,
    long SizeBytes);

public sealed record TransferJobCompletion(
    TransferJobStatus Status,
    TransferAttemptResult Result,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset? NextRetryAt);

public interface ITransferJobStore
{
    Task<TransferJobClaim?> ClaimNextAsync(DateTimeOffset now, CancellationToken cancellationToken);

    Task CompleteAsync(Guid jobId, TransferJobCompletion completion, CancellationToken cancellationToken);

    Task<DicomNodeData?> GetNodeAsync(Guid nodeId, CancellationToken cancellationToken);

    Task<DicomObjectData?> GetObjectAsync(Guid objectId, CancellationToken cancellationToken);
}

public sealed record DicomStoreSendRequest(
    string Host,
    int Port,
    string CallingAe,
    string CalledAe,
    string FilePath,
    string SopInstanceUid,
    bool UseTls = false);

public sealed record DicomStoreSendResult(
    bool Success,
    bool Retryable,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static DicomStoreSendResult Succeeded()
        => new(true, false, null, null);

    public static DicomStoreSendResult Failed(bool retryable, string errorCode, string errorMessage)
        => new(false, retryable, errorCode, errorMessage);
}

public interface IDicomStoreScu
{
    Task<DicomStoreSendResult> SendAsync(DicomStoreSendRequest request, CancellationToken cancellationToken);
}
