using System.Globalization;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>
/// 数据库聚合后的原始指标数据，由 Persistence 实现、Observability 计算与渲染。
/// </summary>
public sealed record ObservabilityMetricsData(
    IReadOnlyDictionary<TransferJobStatus, int> JobsByStatus,
    int DeliveryAttemptsTotal,
    int DeliveryAttemptsFailed,
    IReadOnlyList<double> DeliveryDurationsSeconds,
    IReadOnlyDictionary<string, int> ReceptionRejectedByReason);

public interface IObservabilityMetricsDataSource
{
    Task<ObservabilityMetricsData> GetMetricsDataAsync(CancellationToken cancellationToken);
}

public interface ICleanupCandidateMetricsProvider
{
    Task<int> GetCleanupCandidateCountAsync(DateTimeOffset now, CancellationToken cancellationToken);
}

public sealed record DatabaseHealthProbeResult(
    bool CanConnect,
    bool MigrationsUpToDate,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public interface IDatabaseHealthProbe
{
    Task<DatabaseHealthProbeResult> CheckAsync(CancellationToken cancellationToken);
}

public interface ISystemSettingStore
{
    Task<string?> GetAsync(string key, CancellationToken cancellationToken);

    Task SetAsync(string key, string value, DateTimeOffset updatedAt, CancellationToken cancellationToken);
}

public sealed record DicomListenerHeartbeatSnapshot(
    string Status,
    string ListenIpAddress,
    int Port,
    string AeTitle,
    DateTimeOffset UpdatedAt);

/// <summary>
/// worker.dicom_listener 心跳的序列化格式：状态、监听地址/端口、AE Title 与更新时间。
/// </summary>
public static class DicomListenerHeartbeat
{
    public const string SettingKey = "worker.dicom_listener";
    public const string StatusListening = "listening";
    public const string StatusStopped = "stopped";

    public static string Serialize(DicomListenerHeartbeatSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return JsonSerializer.Serialize(new
        {
            status = snapshot.Status,
            listenIpAddress = snapshot.ListenIpAddress,
            port = snapshot.Port,
            aeTitle = snapshot.AeTitle,
            updatedAt = snapshot.UpdatedAt,
        });
    }

    public static bool TryParse(string? value, out DicomListenerHeartbeatSnapshot snapshot)
    {
        snapshot = null!;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(value);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!TryGetString(root, "status", out var status) || string.IsNullOrWhiteSpace(status))
            {
                return false;
            }

            if (!TryGetString(root, "listenIpAddress", out var listenIpAddress))
            {
                return false;
            }

            if (!TryGetInt32(root, "port", out var port) || port is < 0 or > 65535)
            {
                return false;
            }

            if (!TryGetString(root, "aeTitle", out var aeTitle))
            {
                return false;
            }

            if (!TryGetString(root, "updatedAt", out var updatedAtText)
                || !DateTimeOffset.TryParse(
                    updatedAtText,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var updatedAt))
            {
                return false;
            }

            snapshot = new DicomListenerHeartbeatSnapshot(status, listenIpAddress, port, aeTitle, updatedAt);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetProperty(JsonElement root, string name, out JsonElement value)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetString(JsonElement root, string name, out string value)
    {
        value = string.Empty;
        if (!TryGetProperty(root, name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString() ?? string.Empty;
        return true;
    }

    private static bool TryGetInt32(JsonElement root, string name, out int value)
    {
        value = 0;
        if (!TryGetProperty(root, name, out var element) || element.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        return element.TryGetInt32(out value);
    }
}

public sealed record AlertEventWriteRequest(
    string AlertType,
    string DedupKey,
    string Severity,
    string Message,
    DateTimeOffset TriggeredAt);

public sealed record AlertEventRecord(
    Guid Id,
    string AlertType,
    string DedupKey,
    string Severity,
    string Message,
    string Status,
    DateTimeOffset TriggeredAt);

public enum AlertEventSortField
{
    TriggeredAt,
    AlertType,
    Severity,
}

public sealed record AlertEventQuery(
    int Page,
    int PageSize,
    AlertEventSortField SortField = AlertEventSortField.TriggeredAt,
    bool Descending = true);

public sealed record AlertEventQueryResult(
    IReadOnlyList<AlertEventRecord> Items,
    int Total);

public interface IAlertEventStore
{
    /// <summary>
    /// 在冷却窗口内按去重键写入告警；命中冷却或写入失败由实现按需返回 null。
    /// </summary>
    Task<AlertEventRecord?> TryWriteAsync(
        AlertEventWriteRequest request,
        TimeSpan cooldown,
        CancellationToken cancellationToken);

    Task<AlertEventQueryResult> QueryAsync(AlertEventQuery query, CancellationToken cancellationToken);
}

public interface ITransferJobAlertSignalSource
{
    Task<int> CountDeadLettersSinceAsync(DateTimeOffset since, CancellationToken cancellationToken);
}

public interface IStorageCriticalStateReader
{
    Task<StorageProtectionEventEntry?> GetLatestStateChangedAsync(CancellationToken cancellationToken);
}

public static class AlertTypes
{
    public const string DeadLetterGrowth = "dead_letter_growth";
    public const string DatabaseUnavailable = "database_unavailable";
    public const string TlsHandshakeFailed = "tls_handshake_failed";
    public const string TlsCertificateRejected = "tls_certificate_rejected";
    public const string TlsWhitelistMatched = "tls_whitelist_matched";
    public const string TlsCertificateRotationFailed = "tls_certificate_rotation_failed";
    public const string LicenseExpired = "license_expired";
    public const string LicenseInvalid = "license_invalid";
}

public static class AlertDedupKeys
{
    public const string DeadLetterGrowth = "dead_letter_growth";
    public const string DatabaseUnavailable = "database_unavailable";
    public const string TlsHandshakeFailed = "tls_handshake_failed";
    public const string TlsCertificateRejected = "tls_certificate_rejected";
    public const string TlsWhitelistMatched = "tls_whitelist_matched";
    public const string TlsCertificateRotationFailed = "tls_certificate_rotation_failed";
    public const string LicenseExpiredGracePeriod = "license_expired_grace_period";
    public const string LicenseExpiredDisabled = "license_expired_disabled";
    public const string LicenseInvalid = "license_invalid";
}

public static class AlertSeverities
{
    public const string Warning = "warning";
    public const string Critical = "critical";
}

public static class AlertStatuses
{
    public const string Open = "open";
}

public static class AlertAuditActions
{
    public const string Actor = "system";
    public const string Triggered = "ALERT_TRIGGERED";
}
