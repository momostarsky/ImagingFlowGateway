using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Api;

/// <summary>
/// 告警查询端点契约说明。
/// </summary>
public static class AlertApiContract
{
    /// <summary>告警查询端点路径。</summary>
    public const string Path = "/api/v1/alerts";
}

/// <summary>
/// 告警端点错误码。
/// </summary>
public static class AlertApiErrorCodes
{
    /// <summary>告警查询参数非法。</summary>
    public const string InvalidQuery = "QUERY_INVALID";
}

/// <summary>
/// 告警事件响应模型。
/// </summary>
public sealed record AlertEventResponse(
    Guid Id,
    string AlertType,
    string DedupKey,
    string Severity,
    string Message,
    string Status,
    DateTimeOffset TriggeredAt);

/// <summary>
/// 存储 Critical 只读状态，直接来自 storage_protection_event 的最近一次状态变化事件。
/// </summary>
public sealed record StorageCriticalResponse(
    bool IsCritical,
    string Status,
    Guid? VolumeId,
    string? ReasonCode,
    DateTimeOffset? LatestStateChangedAt);

/// <summary>
/// 告警查询响应，包含分页告警事件与只读存储 Critical 状态。
/// </summary>
public sealed record AlertsResponse(
    IReadOnlyList<AlertEventResponse> Items,
    int Page,
    int PageSize,
    int Total,
    StorageCriticalResponse StorageCritical);

/// <summary>
/// 告警与存储 Critical 状态响应映射。
/// </summary>
public static class AlertApiMapper
{
    public static AlertEventResponse ToEvent(AlertEventRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new AlertEventResponse(
            record.Id,
            record.AlertType,
            record.DedupKey,
            record.Severity,
            record.Message,
            record.Status,
            record.TriggeredAt);
    }

    public static StorageCriticalResponse ToStorageCritical(StorageProtectionEventEntry? latestStateChanged)
    {
        if (latestStateChanged is null)
        {
            return new StorageCriticalResponse(false, "unknown", null, null, null);
        }

        var isCritical = latestStateChanged.ToStatus == StorageVolumeStatus.Critical;
        var status = latestStateChanged.ToStatus switch
        {
            StorageVolumeStatus.Critical => "critical",
            null => "unknown",
            _ => "normal",
        };
        return new StorageCriticalResponse(
            isCritical,
            status,
            latestStateChanged.VolumeId,
            latestStateChanged.ReasonCode,
            latestStateChanged.OccurredAt);
    }
}
