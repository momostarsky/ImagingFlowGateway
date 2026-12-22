using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>
/// 任务人工操作与查询的边界限制。
/// </summary>
public static class TransferJobOperationLimits
{
    /// <summary>审计操作者最大长度。</summary>
    public const int MaxActorLength = 200;

    /// <summary>列表查询默认条数。</summary>
    public const int DefaultListLimit = 50;

    /// <summary>列表查询最大条数。</summary>
    public const int MaxListLimit = 200;
}

/// <summary>
/// 暂停任务在 system_setting 中的键约定，不新增任务状态。
/// </summary>
public static class TransferJobPauseKeys
{
    /// <summary>暂停任务键前缀。</summary>
    public const string Prefix = "transfer_job.paused:";

    /// <summary>暂停任务键存储值。</summary>
    public const string PausedValue = "true";

    /// <summary>构造指定任务的暂停键。</summary>
    public static string ForJob(Guid jobId) => $"{Prefix}{jobId:D}";

    /// <summary>从暂停键解析任务标识。</summary>
    public static bool TryParseJobId(string? key, out Guid jobId)
    {
        jobId = Guid.Empty;
        if (string.IsNullOrEmpty(key)
            || !key.StartsWith(Prefix, StringComparison.Ordinal)
            || key.Length != Prefix.Length + 36)
        {
            return false;
        }

        return Guid.TryParse(key.AsSpan(Prefix.Length), out jobId) && jobId != Guid.Empty;
    }
}

/// <summary>
/// 暂停/恢复审计动作。
/// </summary>
public static class TransferJobOperationAuditActions
{
    /// <summary>任务暂停。</summary>
    public const string Paused = "TRANSFER_JOB_PAUSED";

    /// <summary>任务恢复。</summary>
    public const string Resumed = "TRANSFER_JOB_RESUMED";
}

/// <summary>
/// 任务人工操作错误码。
/// </summary>
public static class TransferJobOperationErrorCodes
{
    /// <summary>任务不存在。</summary>
    public const string NotFound = "JOB_NOT_FOUND";

    /// <summary>任务当前状态不允许该操作。</summary>
    public const string InvalidState = "JOB_INVALID_STATE";

    /// <summary>查询参数非法。</summary>
    public const string InvalidQuery = "JOB_QUERY_INVALID";

    /// <summary>并发冲突导致操作未生效。</summary>
    public const string Conflict = "JOB_OPERATION_CONFLICT";
}

/// <summary>
/// 任务人工操作结果类型。
/// </summary>
public enum TransferJobOperationOutcome
{
    /// <summary>操作已生效。</summary>
    Success = 0,

    /// <summary>操作此前已生效，本次幂等返回。</summary>
    Idempotent = 1,

    /// <summary>任务不存在。</summary>
    NotFound = 2,

    /// <summary>任务状态不允许该操作。</summary>
    InvalidState = 3,

    /// <summary>并发状态变化导致操作冲突。</summary>
    Conflict = 4,
}

/// <summary>
/// 任务列表排序字段。
/// </summary>
public enum TransferJobSortField
{
    /// <summary>按创建时间排序。</summary>
    CreatedAt,

    /// <summary>按状态变更时间排序。</summary>
    StatusChangedAt,

    /// <summary>按任务标识排序。</summary>
    Id,
}

/// <summary>
/// 任务列表过滤条件。
/// </summary>
public sealed record TransferJobQuery(
    TransferJobStatus? Status,
    Guid? DestinationId,
    Guid? ObjectId,
    int Limit,
    int Offset,
    TransferJobSortField SortField = TransferJobSortField.CreatedAt,
    bool SortDescending = true);

/// <summary>
/// 任务列表项。
/// </summary>
public sealed record TransferJobListItem(
    Guid Id,
    Guid ObjectId,
    Guid DestinationId,
    TransferJobStatus Status,
    int Attempts,
    DateTimeOffset? NextRetryAt,
    string? LastErrorCode,
    string? LastErrorMessage,
    bool Paused,
    DateTimeOffset StatusChangedAt,
    DateTimeOffset CreatedAt);

/// <summary>
/// 任务关联对象摘要。
/// </summary>
public sealed record TransferJobObjectSummary(
    Guid Id,
    string SopInstanceUid,
    string SopClassUid,
    string StudyUid,
    string SeriesUid,
    string? Modality,
    long Size,
    string Checksum);

/// <summary>
/// 任务目标节点摘要。
/// </summary>
public sealed record TransferJobDestinationSummary(
    Guid Id,
    string Name,
    string AeTitle,
    string? Host,
    int Port,
    bool Enabled);

/// <summary>
/// 任务路由决策摘要。
/// </summary>
public sealed record TransferJobRoutingSummary(
    Guid? RouteRuleId,
    string? RouteSnapshotHash);

/// <summary>
/// 任务投递尝试摘要。
/// </summary>
public sealed record TransferJobAttemptSummary(
    Guid Id,
    TransferAttemptResult Result,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt);

/// <summary>
/// 任务详情，包含对象、目标、路由与尝试记录。
/// </summary>
public sealed record TransferJobDetails(
    Guid Id,
    Guid ObjectId,
    Guid DestinationId,
    TransferJobStatus Status,
    int Attempts,
    DateTimeOffset? NextRetryAt,
    string? LastErrorCode,
    string? LastErrorMessage,
    DateTimeOffset StatusChangedAt,
    DateTimeOffset CreatedAt,
    bool Paused,
    TransferJobObjectSummary? DicomObject,
    TransferJobDestinationSummary? Destination,
    TransferJobRoutingSummary Routing,
    IReadOnlyList<TransferJobAttemptSummary> AttemptHistory);

/// <summary>
/// 任务分页查询结果。
/// </summary>
public sealed record TransferJobQueryResult(
    IReadOnlyList<TransferJobListItem> Items,
    int TotalCount);

/// <summary>
/// 任务查询接口。
/// </summary>
public interface ITransferJobQueryService
{
    /// <summary>按过滤条件分页查询任务。</summary>
    Task<TransferJobQueryResult> ListAsync(TransferJobQuery query, CancellationToken cancellationToken);

    /// <summary>查询任务详情。</summary>
    Task<TransferJobDetails?> GetAsync(Guid jobId, CancellationToken cancellationToken);
}

/// <summary>
/// 任务人工操作结果。
/// </summary>
public sealed record TransferJobOperationResult(
    TransferJobOperationOutcome Outcome,
    string? ErrorCode,
    string? Message,
    TransferJobDetails? Job);

/// <summary>
/// 任务人工操作接口：重试、取消、暂停与恢复。
/// </summary>
public interface ITransferJobOperations
{
    /// <summary>对 Failed/DeadLetter/Unknown 任务发起人工重试。</summary>
    Task<TransferJobOperationResult> RetryAsync(Guid jobId, string actor, CancellationToken cancellationToken);

    /// <summary>取消 Pending/RetryWait 任务。</summary>
    Task<TransferJobOperationResult> CancelAsync(Guid jobId, string actor, CancellationToken cancellationToken);

    /// <summary>暂停 Pending/RetryWait 任务，暂停后不被领取。</summary>
    Task<TransferJobOperationResult> PauseAsync(Guid jobId, string actor, CancellationToken cancellationToken);

    /// <summary>恢复已暂停的 Pending/RetryWait 任务。</summary>
    Task<TransferJobOperationResult> ResumeAsync(Guid jobId, string actor, CancellationToken cancellationToken);
}

/// <summary>
/// 任务暂停状态持久化接口（system_setting）。
/// </summary>
public interface ITransferJobPauseStore
{
    /// <summary>暂停任务并写入审计，已暂停时幂等返回。</summary>
    Task<TransferJobOperationOutcome> PauseAsync(
        Guid jobId,
        string actor,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken);

    /// <summary>恢复任务并写入审计，未暂停时幂等返回。</summary>
    Task<TransferJobOperationOutcome> ResumeAsync(
        Guid jobId,
        string actor,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken);

    /// <summary>清理任务暂停标记（不写审计，用于取消成功后清理）。</summary>
    Task ClearAsync(Guid jobId, CancellationToken cancellationToken);
}

/// <summary>
/// 规范化任务操作审计操作者（去除首尾空白并截断到最大长度）。
/// </summary>
public static class TransferJobActorNormalizer
{
    /// <summary>规范化操作者，空值抛出异常。</summary>
    public static string Normalize(string? actor)
    {
        var normalized = actor?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new ArgumentException("Actor must not be empty.", nameof(actor));
        }

        return normalized.Length <= TransferJobOperationLimits.MaxActorLength
            ? normalized
            : normalized[..TransferJobOperationLimits.MaxActorLength];
    }
}
