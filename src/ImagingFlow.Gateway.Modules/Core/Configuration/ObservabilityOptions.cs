namespace ImagingFlow.Gateway.Core.Configuration;

/// <summary>
/// 可观测性配置：指标端点、后台刷新、告警评估与 DICOM 监听心跳。
/// </summary>
public sealed class ObservabilityOptions
{
    public const string SectionName = "Observability";

    /// <summary>是否暴露 /api/v1/metrics 指标端点。</summary>
    public bool MetricsEndpointEnabled { get; set; } = true;

    /// <summary>数据库聚合指标的后台刷新间隔（秒）。</summary>
    public int MetricsRefreshIntervalSeconds { get; set; } = 15;

    /// <summary>告警评估后台任务间隔（秒）。</summary>
    public int AlertEvaluationIntervalSeconds { get; set; } = 30;

    /// <summary>同一去重键告警的冷却时间（秒）。</summary>
    public int AlertCooldownSeconds { get; set; } = 300;

    /// <summary>时间窗口内进入 Dead Letter 的任务数超过该阈值时触发告警。</summary>
    public int DeadLetterGrowthThreshold { get; set; } = 10;

    /// <summary>Dead Letter 增长统计窗口（分钟）。</summary>
    public int DeadLetterGrowthWindowMinutes { get; set; } = 15;

    /// <summary>WorkerHost 写入 DICOM 监听心跳的周期（秒）。</summary>
    public int DicomListenerHeartbeatIntervalSeconds { get; set; } = 10;

    /// <summary>DICOM 监听心跳超时阈值（秒），超过后就绪检查降级。</summary>
    public int DicomListenerHeartbeatTimeoutSeconds { get; set; } = 30;

    /// <summary>单个健康检查的超时时间（秒）。</summary>
    public int HealthCheckTimeoutSeconds { get; set; } = 5;
}
