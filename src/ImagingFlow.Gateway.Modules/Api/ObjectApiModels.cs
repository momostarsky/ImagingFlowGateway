namespace ImagingFlow.Gateway.Api;

/// <summary>
/// Error codes returned by the received object query API.
/// </summary>
public static class ObjectApiErrorCodes
{
    public const string ObjectNotFound = "OBJECT_NOT_FOUND";
    public const string InvalidQuery = "OBJECT_QUERY_INVALID";
    public const string ValidationFailed = "VALIDATION_FAILED";
}

/// <summary>
/// JSON representation of a stored DICOM object including storage and routing status.
/// </summary>
public sealed record ObjectSummaryResponse(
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
    string RoutingStatus,
    Guid? RouteRuleId,
    string? LocalStorageStatus,
    string? ArchiveStatus,
    int JobCount);

/// <summary>
/// Paginated received object list response.
/// </summary>
public sealed record ObjectListResponse(
    IReadOnlyList<ObjectSummaryResponse> Items,
    int Total,
    int Limit,
    int Offset);
