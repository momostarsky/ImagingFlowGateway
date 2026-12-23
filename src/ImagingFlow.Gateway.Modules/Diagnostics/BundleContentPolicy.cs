using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace ImagingFlow.Gateway.Diagnostics;

/// <summary>
/// 诊断包配置快照条目：键名、是否已设置与非敏感安全值。
/// </summary>
public sealed record ConfigurationEntry(string Key, bool IsSet, string? Value);

/// <summary>
/// 诊断包内容白名单策略：限定允许输出的文件名与配置键，并过滤敏感配置值。
/// </summary>
public static class BundleContentPolicy
{
    public const int FormatVersion = 1;
    public const string ManifestFileName = "manifest.json";

    private enum ValueMode
    {
        None,
        Boolean,
        Integer,
        Number,
        Scheme,
        Text,
    }

    private sealed record KeyRule(string Key, ValueMode Mode);

    private static readonly string[] ContentFileNames =
    [
        "configuration.json",
        "database.json",
        "health.json",
        "license.json",
        "log-summary.json",
        "metrics.json",
        "version.json",
    ];

    private static readonly KeyRule[] ConfigurationKeyRules =
    [
        new("Gateway:InstanceName", ValueMode.Text),
        new("Gateway:EnvironmentName", ValueMode.Text),
        new("Gateway:DataRootPath", ValueMode.None),
        new("Api:ListenUrl", ValueMode.Scheme),
        new("Database:ConnectionString", ValueMode.None),

        new("Dicom:ListenIpAddress", ValueMode.None),
        new("Dicom:ListenPort", ValueMode.Integer),
        new("Dicom:AeTitle", ValueMode.Text),
        new("Dicom:MaxObjectSizeBytes", ValueMode.Integer),
        new("Dicom:MaxClientsAllowed", ValueMode.Integer),
        new("Dicom:MaxConcurrentStores", ValueMode.Integer),
        new("Dicom:DeliveryPollIntervalSeconds", ValueMode.Integer),
        new("Dicom:DeliveryMaxAttempts", ValueMode.Integer),
        new("Dicom:DeliveryRequestTimeoutSeconds", ValueMode.Integer),
        new("Dicom:Compatibility:PermissiveParsingEnabled", ValueMode.Boolean),
        new("Dicom:Compatibility:AllowedCallingAeTitles", ValueMode.None),
        new("Dicom:Compatibility:AllowedTransferSyntaxUids", ValueMode.None),

        new("Storage:MonitorIntervalSeconds", ValueMode.Integer),
        new("Storage:WarningFreePercent", ValueMode.Number),
        new("Storage:CriticalFreePercent", ValueMode.Number),
        new("Storage:MinimumFreeSpaceBytes", ValueMode.Integer),
        new("Storage:EmergencyReserveBytes", ValueMode.Integer),
        new("Storage:RecoveryHysteresisPercent", ValueMode.Number),
        new("Storage:RecoveryBufferBytes", ValueMode.Integer),
        new("Storage:InitialReservationBytes", ValueMode.Integer),
        new("Storage:ReservationIncrementBytes", ValueMode.Integer),
        new("Storage:ReceiveGuardChunkBytes", ValueMode.Integer),
        new("Storage:RetentionDays", ValueMode.Integer),
        new("Storage:CleanupEnabled", ValueMode.Boolean),
        new("Storage:AllowCleanupWithoutArchive", ValueMode.Boolean),

        new("Delivery:WorkerCount", ValueMode.Integer),
        new("Delivery:LeaseDurationSeconds", ValueMode.Integer),
        new("Delivery:LeaseRenewSeconds", ValueMode.Integer),
        new("Delivery:BaseRetryDelaySeconds", ValueMode.Integer),
        new("Delivery:MaxRetryDelaySeconds", ValueMode.Integer),
        new("Delivery:RetryJitterRatio", ValueMode.Number),

        new("Observability:MetricsEndpointEnabled", ValueMode.Boolean),
        new("Observability:MetricsRefreshIntervalSeconds", ValueMode.Integer),
        new("Observability:AlertEvaluationIntervalSeconds", ValueMode.Integer),
        new("Observability:AlertCooldownSeconds", ValueMode.Integer),
        new("Observability:DeadLetterGrowthThreshold", ValueMode.Integer),
        new("Observability:DeadLetterGrowthWindowMinutes", ValueMode.Integer),
        new("Observability:DicomListenerHeartbeatIntervalSeconds", ValueMode.Integer),
        new("Observability:DicomListenerHeartbeatTimeoutSeconds", ValueMode.Integer),
        new("Observability:HealthCheckTimeoutSeconds", ValueMode.Integer),

        new("Auth:BootstrapAdminUser", ValueMode.None),
        new("Auth:BootstrapAdminPasswordHash", ValueMode.None),
        new("Auth:SessionHours", ValueMode.Integer),
        new("Auth:CookieName", ValueMode.Text),
        new("Auth:KeyRingRelativePath", ValueMode.None),
        new("Auth:LockoutMaxAttempts", ValueMode.Integer),
        new("Auth:LockoutMinutes", ValueMode.Integer),

        new("Backup:BackupRootPath", ValueMode.None),
        new("Backup:PgDumpExecutablePath", ValueMode.None),
        new("Backup:PgRestoreExecutablePath", ValueMode.None),
        new("Backup:ProcessTimeoutSeconds", ValueMode.Integer),

        new("Security:Https:CertificatePath", ValueMode.None),
        new("Security:Https:CertificatePassword", ValueMode.None),
        new("Security:Https:RequireHttps", ValueMode.Boolean),
        new("Security:Https:HstsEnabled", ValueMode.Boolean),
        new("Security:Https:HttpRedirectPort", ValueMode.Integer),

        new("Security:Tls:Enabled", ValueMode.Boolean),
        new("Security:Tls:CertificatePath", ValueMode.None),
        new("Security:Tls:CertificatePassword", ValueMode.None),
        new("Security:Tls:TrustedCaPath", ValueMode.None),
        new("Security:Tls:RequireClientCertificate", ValueMode.Boolean),
        new("Security:Tls:Protocols", ValueMode.None),
        new("Security:Tls:AllowedThumbprints", ValueMode.None),
        new("Security:Tls:CheckCertificateRevocation", ValueMode.Boolean),
        new("Security:Tls:CertificateRotationCheckIntervalSeconds", ValueMode.Integer),
        new("Security:Tls:AlertCooldownSeconds", ValueMode.Integer),

        new("Licensing:LicenseFilePath", ValueMode.None),
        new("Licensing:PublicKey", ValueMode.None),
        new("Licensing:GracePeriodDays", ValueMode.Integer),
    ];

    public static IReadOnlyList<string> AllowedContentFiles { get; } = Array.AsReadOnly(ContentFileNames);

    public static bool IsAllowedContentFile(string? fileName)
        => !string.IsNullOrWhiteSpace(fileName)
            && ContentFileNames.Contains(fileName, StringComparer.Ordinal);

    /// <summary>
    /// 仅按白名单收集配置项：白名单外的键完全剔除；敏感键仅报告是否设置，不输出值。
    /// </summary>
    public static IReadOnlyList<ConfigurationEntry> CollectConfigurationEntries(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var entries = new List<ConfigurationEntry>(ConfigurationKeyRules.Length);
        foreach (var rule in ConfigurationKeyRules)
        {
            var raw = configuration[rule.Key];
            var isSet = !string.IsNullOrEmpty(raw);
            entries.Add(new ConfigurationEntry(
                rule.Key,
                isSet,
                isSet ? ToSafeValue(rule.Mode, raw!) : null));
        }

        return entries;
    }

    private static string? ToSafeValue(ValueMode mode, string raw)
    {
        switch (mode)
        {
            case ValueMode.None:
                return null;
            case ValueMode.Boolean:
                return bool.TryParse(raw, out var boolean)
                    ? (boolean ? "true" : "false")
                    : null;
            case ValueMode.Integer:
                return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer)
                    ? integer.ToString(CultureInfo.InvariantCulture)
                    : null;
            case ValueMode.Number:
                return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    && double.IsFinite(number)
                    ? number.ToString(CultureInfo.InvariantCulture)
                    : null;
            case ValueMode.Scheme:
                if (Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    return uri.Scheme;
                }

                return null;
            case ValueMode.Text:
                return raw;
            default:
                return null;
        }
    }
}
