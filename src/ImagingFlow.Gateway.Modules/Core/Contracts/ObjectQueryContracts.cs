using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

public static class DicomObjectQueryLimits
{
    public const int DefaultListLimit = 50;
    public const int MaxListLimit = 200;
}

public enum DicomObjectSortField
{
    ReceivedAt,
    Id,
    SizeBytes,
}

public sealed record DicomObjectQuery(
    RoutingStatus? RoutingStatus,
    int Limit,
    int Offset,
    DicomObjectSortField SortField = DicomObjectSortField.ReceivedAt,
    bool SortDescending = true);

public sealed record DicomObjectSummary(
    Guid Id,
    string SopInstanceUid,
    string SopClassUid,
    string StudyUid,
    string SeriesUid,
    string? Modality,
    long SizeBytes,
    string Sha256,
    string? SourceAeTitle,
    DateTimeOffset ReceivedAt,
    RoutingStatus RoutingStatus,
    Guid? RouteRuleId,
    LocalStorageStatus? LocalStorageStatus,
    ArchiveStatus? ArchiveStatus,
    int JobCount);

public sealed record DicomObjectQueryResult(
    IReadOnlyList<DicomObjectSummary> Items,
    int Total);

public interface IDicomObjectQueryService
{
    Task<DicomObjectQueryResult> QueryAsync(DicomObjectQuery query, CancellationToken cancellationToken);

    Task<DicomObjectSummary?> GetAsync(Guid id, CancellationToken cancellationToken);
}
