namespace ImagingFlow.Gateway.Security.Https;

/// <summary>
/// 管理 API HTTPS 配置（Security:Https）。启用 HTTPS 时证书与私钥必须有效，不提供跳过校验开关。
/// </summary>
public sealed class HttpsOptions
{
    public const string SectionName = "Security:Https";

    public string? CertificatePath { get; set; }

    public string? CertificatePassword { get; set; }

    public bool RequireHttps { get; set; }

    public bool HstsEnabled { get; set; } = true;

    /// <summary>
    /// RequireHttps 开启时用于接收 HTTP 请求并返回 307 重定向的端口，默认 5080，且不得与 HTTPS 端口相同。
    /// </summary>
    public int? HttpRedirectPort { get; set; }
}
