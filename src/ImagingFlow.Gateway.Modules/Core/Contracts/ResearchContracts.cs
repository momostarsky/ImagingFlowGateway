using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>科研筛选条件（服务端校验后序列化保存）。</summary>
public sealed class ResearchFilter
{
    public DateOnly? StudyDateFrom { get; set; }

    public DateOnly? StudyDateTo { get; set; }

    public DateOnly? SeriesDateFrom { get; set; }

    public DateOnly? SeriesDateTo { get; set; }

    public List<string> Modalities { get; set; } = [];

    public List<string> SopClassUids { get; set; } = [];

    public List<string> BodyPartsExamined { get; set; } = [];

    public List<string> SourceAeTitles { get; set; } = [];

    public DateTimeOffset? ReceivedFrom { get; set; }

    public DateTimeOffset? ReceivedTo { get; set; }

    public List<RoutingStatus> RoutingStatuses { get; set; } = [];

    public List<LocalStorageStatus> LocalStorageStatuses { get; set; } = [];

    public List<ArchiveStatus> ArchiveStatuses { get; set; } = [];

    public List<string> StudyUids { get; set; } = [];

    public List<string> SeriesUids { get; set; } = [];

    public List<string> SopInstanceUids { get; set; } = [];
}

/// <summary>对象目录事实（用于筛选评估，不含患者直接标识）。</summary>
public sealed record ResearchObjectFact(
    Guid ObjectId,
    string SopInstanceUid,
    string SopClassUid,
    string StudyUid,
    string SeriesUid,
    string? Modality,
    string? BodyPartExamined,
    DateOnly? StudyDate,
    DateOnly? SeriesDate,
    string? SourceAeTitle,
    DateTimeOffset ReceivedAt,
    RoutingStatus RoutingStatus,
    LocalStorageStatus? LocalStorageStatus,
    ArchiveStatus? ArchiveStatus,
    long SizeBytes,
    string Checksum,
    bool FileExists,
    string FilePath);

public enum ResearchExclusionReason
{
    Quarantined,
    Missing,
    NonPersisted,
    FileMissing,
}

public sealed record ResearchExclusionCounts(
    int Quarantined,
    int Missing,
    int NonPersisted,
    int FileMissing)
{
    public int Total => Quarantined + Missing + NonPersisted + FileMissing;
}

public sealed record ResearchPreviewResult(
    bool Success,
    string? ErrorCode,
    string? ErrorMessage,
    int StudyCount,
    int SeriesCount,
    int ObjectCount,
    long EstimatedBytes,
    ResearchExclusionCounts Exclusions,
    IReadOnlyList<string> Warnings)
{
    public static ResearchPreviewResult Failed(string errorCode, string errorMessage)
        => new(false, errorCode, errorMessage, 0, 0, 0, 0, new ResearchExclusionCounts(0, 0, 0, 0), []);

    public static ResearchPreviewResult Succeeded(
        int studyCount,
        int seriesCount,
        int objectCount,
        long estimatedBytes,
        ResearchExclusionCounts exclusions,
        IReadOnlyList<string> warnings)
        => new(true, null, null, studyCount, seriesCount, objectCount, estimatedBytes, exclusions, warnings);
}

/// <summary>已冻结的科研查询快照。</summary>
public sealed record ResearchQuerySnapshot(
    Guid Id,
    string Name,
    string FilterExpression,
    string FilterSnapshot,
    IReadOnlyList<Guid> MatchedObjectIds,
    string ExcludedReasons,
    int MatchedStudyCount,
    int MatchedSeriesCount,
    int MatchedObjectCount,
    long EstimatedBytes,
    string CreatedBy,
    DateTimeOffset CreatedAt);

public sealed record ResearchFreezeResult(
    bool Success,
    string? ErrorCode,
    string? ErrorMessage,
    ResearchQuerySnapshot? Snapshot)
{
    public static ResearchFreezeResult Failed(string errorCode, string errorMessage)
        => new(false, errorCode, errorMessage, null);
}

public static class ResearchErrorCodes
{
    public const string FilterInvalid = "RESEARCH_FILTER_INVALID";
    public const string QueryNotFound = "RESEARCH_QUERY_NOT_FOUND";
    public const string LimitObjectsExceeded = "RESEARCH_QUERY_LIMIT_OBJECTS";
    public const string LimitBytesExceeded = "RESEARCH_QUERY_LIMIT_BYTES";
    public const string QueryEmpty = "RESEARCH_QUERY_EMPTY";
}

public interface IResearchObjectCatalog
{
    Task<IReadOnlyList<ResearchObjectFact>> LoadAllAsync(CancellationToken cancellationToken);
}

public interface IResearchQueryStore
{
    Task SaveAsync(ResearchQuerySnapshot snapshot, CancellationToken cancellationToken);

    Task<ResearchQuerySnapshot?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<ResearchQuerySnapshot>> ListAsync(CancellationToken cancellationToken);
}

public interface IResearchQueryService
{
    Task<ResearchPreviewResult> PreviewAsync(ResearchFilter filter, CancellationToken cancellationToken);

    Task<ResearchFreezeResult> FreezeAsync(
        ResearchFilter filter,
        string name,
        string actor,
        CancellationToken cancellationToken);
}
