namespace ImagingFlow.Gateway.Core.Configuration;

/// <summary>
/// 离线 Ed25519 License 配置。
/// </summary>
public sealed class LicensingOptions
{
    public const string SectionName = "Licensing";
    public const int DefaultGracePeriodDays = 30;
    public const int MaxGracePeriodDays = 365;

    /// <summary>
    /// License JSON 文件路径；未配置或文件不存在时状态为 Missing（核心能力保持开启）。
    /// </summary>
    public string? LicenseFilePath { get; set; }

    /// <summary>
    /// 可选公钥覆盖（Base64 编码 32 字节 Ed25519 原始公钥），仅用于受控部署或自动化测试；
    /// 未配置时使用内置发布公钥。
    /// </summary>
    public string? PublicKey { get; set; }

    /// <summary>
    /// 默认宽限期天数；License 载荷中的 grace_period_days 可覆盖该值。
    /// </summary>
    public int GracePeriodDays { get; set; } = DefaultGracePeriodDays;
}
