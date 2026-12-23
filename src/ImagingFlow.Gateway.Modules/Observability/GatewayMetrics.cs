using System.Globalization;
using System.Text;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Observability;

/// <summary>
/// 指标计算所需的快照：数据库聚合结果、存储卷快照与清理候选数。
/// </summary>
public sealed record GatewayMetricsSnapshot(
    IReadOnlyDictionary<TransferJobStatus, int> JobsByStatus,
    int DeliveryAttemptsTotal,
    int DeliveryAttemptsFailed,
    double DeliverySuccessRate,
    IReadOnlyList<double> DeliveryDurationsSeconds,
    long StorageFreeBytes,
    long StorageUsedBytes,
    long StorageReservedBytes,
    IReadOnlyDictionary<string, int> ReceptionRejectedByReason,
    int CleanupCandidates);

/// <summary>
/// M4-T4 指标定义、分位数/成功率计算与 Prometheus 文本渲染。
/// 标签值仅取有限枚举，禁止直接使用 UID 等高基数字符串。
/// </summary>
public static class GatewayMetrics
{
    public const string ContentType = "text/plain; version=0.0.4; charset=utf-8";

    public const string JobsByStatusName = "gateway_jobs_by_status";
    public const string DeliveryTotalName = "gateway_delivery_total";
    public const string DeliveryFailuresName = "gateway_delivery_failures_total";
    public const string DeliverySuccessRateName = "gateway_delivery_success_rate";
    public const string DeliveryDurationName = "gateway_delivery_duration_seconds";
    public const string DeliveryDurationQuantileName = "gateway_delivery_duration_seconds_quantile";
    public const string StorageFreeBytesName = "gateway_storage_free_bytes";
    public const string StorageUsedBytesName = "gateway_storage_used_bytes";
    public const string StorageReservedBytesName = "gateway_storage_reserved_bytes";
    public const string ReceptionRejectedName = "gateway_reception_rejected_total";
    public const string CleanupCandidatesName = "gateway_cleanup_candidates";

    public const string UnknownRejectionReason = "other";

    /// <summary>延迟直方图桶边界（秒），与渲染顺序一致。</summary>
    public static readonly double[] DurationBuckets = [0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 30, 60];

    /// <summary>允许进入 reason 标签的有限原因集合。</summary>
    public static readonly string[] KnownRejectionReasons =
    [
        "STORAGE_PROTECTION_CRITICAL",
        "CAPACITY_RESERVATION_FAILED",
        "CAPACITY_EXHAUSTED",
        "CAPACITY_PROBE_FAILED",
        UnknownRejectionReason,
    ];

    public static double CalculateSuccessRate(int totalAttempts, int failedAttempts)
    {
        if (totalAttempts <= 0)
        {
            return 0;
        }

        var clampedFailed = Math.Clamp(failedAttempts, 0, totalAttempts);
        return (double)(totalAttempts - clampedFailed) / totalAttempts;
    }

    public static double CalculateQuantile(IReadOnlyList<double> values, double quantile)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (quantile is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(quantile), quantile, "Quantile must be between 0 and 1.");
        }

        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.OrderBy(value => value).ToArray();
        if (sorted.Length == 1)
        {
            return sorted[0];
        }

        var position = (sorted.Length - 1) * quantile;
        var lowerIndex = (int)Math.Floor(position);
        var upperIndex = (int)Math.Ceiling(position);
        if (lowerIndex == upperIndex)
        {
            return sorted[lowerIndex];
        }

        var fraction = position - lowerIndex;
        return sorted[lowerIndex] + ((sorted[upperIndex] - sorted[lowerIndex]) * fraction);
    }

    public static string NormalizeRejectionReason(string? reasonCode)
    {
        if (string.IsNullOrWhiteSpace(reasonCode))
        {
            return UnknownRejectionReason;
        }

        var candidate = reasonCode.Trim().ToUpperInvariant();
        return KnownRejectionReasons.Contains(candidate, StringComparer.Ordinal)
            ? candidate
            : UnknownRejectionReason;
    }

    public static string Render(GatewayMetricsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var builder = new StringBuilder();
        AppendJobsByStatus(snapshot, builder);
        AppendDeliveryCounters(snapshot, builder);
        AppendDeliveryDuration(snapshot, builder);
        AppendStorage(snapshot, builder);
        AppendReceptionRejected(snapshot, builder);
        AppendCleanupCandidates(snapshot, builder);
        return builder.ToString();
    }

    private static void AppendJobsByStatus(GatewayMetricsSnapshot snapshot, StringBuilder builder)
    {
        builder.Append("# HELP ").Append(JobsByStatusName)
            .Append(" Current transfer jobs grouped by finite status label.\n");
        builder.Append("# TYPE ").Append(JobsByStatusName).Append(" gauge\n");
        foreach (var status in Enum.GetValues<TransferJobStatus>())
        {
            snapshot.JobsByStatus.TryGetValue(status, out var count);
            builder.Append(JobsByStatusName)
                .Append("{status=\"").Append(status).Append("\"} ")
                .Append(FormatInteger(Math.Max(0, count))).Append('\n');
        }
    }

    private static void AppendDeliveryCounters(GatewayMetricsSnapshot snapshot, StringBuilder builder)
    {
        var total = Math.Max(0, snapshot.DeliveryAttemptsTotal);
        var failures = Math.Clamp(snapshot.DeliveryAttemptsFailed, 0, total);

        builder.Append("# HELP ").Append(DeliveryTotalName)
            .Append(" Total number of DICOM delivery attempts.\n");
        builder.Append("# TYPE ").Append(DeliveryTotalName).Append(" counter\n");
        builder.Append(DeliveryTotalName).Append(' ').Append(FormatInteger(total)).Append('\n');

        builder.Append("# HELP ").Append(DeliveryFailuresName)
            .Append(" Total number of failed or unknown DICOM delivery attempts.\n");
        builder.Append("# TYPE ").Append(DeliveryFailuresName).Append(" counter\n");
        builder.Append(DeliveryFailuresName).Append(' ').Append(FormatInteger(failures)).Append('\n');

        builder.Append("# HELP ").Append(DeliverySuccessRateName)
            .Append(" Share of delivery attempts that succeeded (0-1).\n");
        builder.Append("# TYPE ").Append(DeliverySuccessRateName).Append(" gauge\n");
        builder.Append(DeliverySuccessRateName).Append(' ')
            .Append(FormatDouble(snapshot.DeliverySuccessRate)).Append('\n');
    }

    private static void AppendDeliveryDuration(GatewayMetricsSnapshot snapshot, StringBuilder builder)
    {
        var sorted = (snapshot.DeliveryDurationsSeconds ?? [])
            .Where(value => double.IsFinite(value) && value >= 0)
            .OrderBy(value => value)
            .ToArray();

        builder.Append("# HELP ").Append(DeliveryDurationName)
            .Append(" Delivery attempt duration histogram in seconds.\n");
        builder.Append("# TYPE ").Append(DeliveryDurationName).Append(" histogram\n");
        foreach (var bucket in DurationBuckets)
        {
            var cumulative = sorted.Count(duration => duration <= bucket);
            builder.Append(DeliveryDurationName).Append("_bucket{le=\"")
                .Append(FormatDouble(bucket)).Append("\"} ")
                .Append(FormatInteger(cumulative)).Append('\n');
        }

        builder.Append(DeliveryDurationName).Append("_bucket{le=\"+Inf\"} ")
            .Append(FormatInteger(sorted.Length)).Append('\n');
        builder.Append(DeliveryDurationName).Append("_sum ")
            .Append(FormatDouble(sorted.Sum())).Append('\n');
        builder.Append(DeliveryDurationName).Append("_count ")
            .Append(FormatInteger(sorted.Length)).Append('\n');

        builder.Append("# HELP ").Append(DeliveryDurationQuantileName)
            .Append(" Delivery attempt duration quantiles in seconds.\n");
        builder.Append("# TYPE ").Append(DeliveryDurationQuantileName).Append(" gauge\n");
        foreach (var quantile in new[] { 0.5, 0.95, 0.99 })
        {
            builder.Append(DeliveryDurationQuantileName)
                .Append("{quantile=\"").Append(FormatDouble(quantile)).Append("\"} ")
                .Append(FormatDouble(CalculateQuantile(sorted, quantile))).Append('\n');
        }
    }

    private static void AppendStorage(GatewayMetricsSnapshot snapshot, StringBuilder builder)
    {
        AppendSimpleGauge(
            builder,
            StorageFreeBytesName,
            "Free bytes reported by the spool storage volume snapshot.",
            snapshot.StorageFreeBytes);
        AppendSimpleGauge(
            builder,
            StorageUsedBytesName,
            "Used spool bytes reported by the spool storage volume snapshot.",
            snapshot.StorageUsedBytes);
        AppendSimpleGauge(
            builder,
            StorageReservedBytesName,
            "Reserved bytes reported by the spool storage volume snapshot.",
            snapshot.StorageReservedBytes);
    }

    private static void AppendReceptionRejected(GatewayMetricsSnapshot snapshot, StringBuilder builder)
    {
        builder.Append("# HELP ").Append(ReceptionRejectedName)
            .Append(" DICOM reception rejections grouped by finite reason label.\n");
        builder.Append("# TYPE ").Append(ReceptionRejectedName).Append(" counter\n");
        var normalized = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var reason in KnownRejectionReasons)
        {
            normalized[reason] = 0;
        }

        foreach (var pair in snapshot.ReceptionRejectedByReason)
        {
            var key = NormalizeRejectionReason(pair.Key);
            normalized[key] += Math.Max(0, pair.Value);
        }

        foreach (var reason in KnownRejectionReasons)
        {
            builder.Append(ReceptionRejectedName)
                .Append("{reason=\"").Append(reason).Append("\"} ")
                .Append(FormatInteger(normalized[reason])).Append('\n');
        }
    }

    private static void AppendCleanupCandidates(GatewayMetricsSnapshot snapshot, StringBuilder builder)
    {
        AppendSimpleGauge(
            builder,
            CleanupCandidatesName,
            "Number of storage objects currently eligible for cleanup.",
            snapshot.CleanupCandidates);
    }

    private static void AppendSimpleGauge(StringBuilder builder, string name, string help, long value)
    {
        builder.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
        builder.Append("# TYPE ").Append(name).Append(" gauge\n");
        builder.Append(name).Append(' ').Append(FormatInteger(Math.Max(0, value))).Append('\n');
    }

    private static string FormatInteger(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatDouble(double value)
    {
        if (!double.IsFinite(value))
        {
            return "0";
        }

        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }
}
