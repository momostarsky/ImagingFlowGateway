namespace ImagingFlow.Gateway.Persistence.Entities;

/// <summary>
/// 系统告警事件记录（M4-T4）：类型、去重键、严重级别、消息、状态与触发时间。
/// </summary>
public sealed class AlertEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string AlertType { get; set; } = string.Empty;

    public string DedupKey { get; set; } = string.Empty;

    public string Severity { get; set; } = "warning";

    public string Message { get; set; } = string.Empty;

    public string Status { get; set; } = "open";

    public DateTimeOffset TriggeredAt { get; set; } = DateTimeOffset.UtcNow;
}
