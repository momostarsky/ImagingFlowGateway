namespace ImagingFlow.Gateway.Api;

/// <summary>
/// 指标端点契约说明（采集与暴露在 M4-T4 实现）。
/// </summary>
public static class MetricsApiContract
{
    /// <summary>指标端点路径。</summary>
    public const string Path = "/api/v1/metrics";

    /// <summary>Prometheus 文本 exposition 内容类型。</summary>
    public const string PrometheusContentType = "text/plain; version=0.0.4; charset=utf-8";
}

/// <summary>
/// 指标端点错误码。
/// </summary>
public static class MetricsApiErrorCodes
{
    /// <summary>指标采集不可用。</summary>
    public const string Unavailable = "METRICS_UNAVAILABLE";
}

/// <summary>
/// 指标端点查询参数契约。
/// </summary>
public sealed record MetricsQuery(string? Format = null);

/// <summary>
/// 指标样本响应模型（供 M4-T4 指标端点使用）。
/// </summary>
public sealed record MetricSampleResponse(
    string Name,
    string Type,
    string? Help,
    IReadOnlyDictionary<string, string> Labels,
    double Value);
