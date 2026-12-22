using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Api;

/// <summary>
/// 任务列表响应。
/// </summary>
public sealed record JobListResponse(
    IReadOnlyList<JobListItemResponse> Items,
    int Total,
    int Limit,
    int Offset);

/// <summary>
/// 任务列表项响应。
/// </summary>
public sealed record JobListItemResponse(
    Guid Id,
    Guid ObjectId,
    Guid DestinationId,
    string Status,
    int Attempts,
    DateTimeOffset? NextRetryAt,
    string? LastErrorCode,
    string? LastErrorMessage,
    bool Paused,
    DateTimeOffset StatusChangedAt,
    DateTimeOffset CreatedAt);

/// <summary>
/// 任务关联对象响应。
/// </summary>
public sealed record JobObjectResponse(
    Guid Id,
    string SopInstanceUid,
    string SopClassUid,
    string StudyUid,
    string SeriesUid,
    string? Modality,
    long Size,
    string Checksum);

/// <summary>
/// 任务目标节点响应。
/// </summary>
public sealed record JobDestinationResponse(
    Guid Id,
    string Name,
    string AeTitle,
    string? Host,
    int Port,
    bool Enabled);

/// <summary>
/// 任务路由决策响应。
/// </summary>
public sealed record JobRoutingResponse(
    Guid? RouteRuleId,
    string? RouteSnapshotHash);

/// <summary>
/// 任务投递尝试响应。
/// </summary>
public sealed record JobAttemptResponse(
    Guid Id,
    string Result,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt);

/// <summary>
/// 任务详情响应。
/// </summary>
public sealed record JobDetailsResponse(
    Guid Id,
    Guid ObjectId,
    Guid DestinationId,
    string Status,
    int Attempts,
    DateTimeOffset? NextRetryAt,
    string? LastErrorCode,
    string? LastErrorMessage,
    bool Paused,
    DateTimeOffset StatusChangedAt,
    DateTimeOffset CreatedAt,
    JobObjectResponse? DicomObject,
    JobDestinationResponse? Destination,
    JobRoutingResponse Routing,
    IReadOnlyList<JobAttemptResponse> AttemptHistory);

/// <summary>
/// 任务人工操作响应，返回操作结果与最新任务详情。
/// </summary>
public sealed record JobOperationResponse(
    string Outcome,
    JobDetailsResponse Job);

/// <summary>
/// 解析后的任务列表查询参数。
/// </summary>
public sealed record JobListQueryInput(
    TransferJobQuery Query,
    IReadOnlyList<string> Errors);
