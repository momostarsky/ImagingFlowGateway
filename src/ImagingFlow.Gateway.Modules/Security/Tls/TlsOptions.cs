namespace ImagingFlow.Gateway.Security.Tls;

/// <summary>
/// DICOM TLS 配置（Security:Tls）。不提供跳过证书校验的配置项。
/// </summary>
public sealed class TlsOptions
{
    public const string SectionName = "Security:Tls";
    public const int DefaultRotationCheckIntervalSeconds = 30;
    public const int DefaultAlertCooldownSeconds = 60;

    public bool Enabled { get; set; }

    public string? CertificatePath { get; set; }

    public string? CertificatePassword { get; set; }

    public string? TrustedCaPath { get; set; }

    public bool RequireClientCertificate { get; set; }

    public string[] Protocols { get; set; } = ["Tls12", "Tls13"];

    public string[] AllowedThumbprints { get; set; } = [];

    public bool CheckCertificateRevocation { get; set; }

    public int CertificateRotationCheckIntervalSeconds { get; set; } = DefaultRotationCheckIntervalSeconds;

    public int AlertCooldownSeconds { get; set; } = DefaultAlertCooldownSeconds;
}
