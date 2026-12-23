using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Observability;

namespace UnitTests.Observability;

public sealed class GatewayMetricsTests
{
    [Fact]
    public void CalculateSuccessRate_ClampsFailuresAndHandlesZeroTotal()
    {
        Assert.Equal(0, GatewayMetrics.CalculateSuccessRate(0, 5));
        Assert.Equal(0.5, GatewayMetrics.CalculateSuccessRate(4, 2));
        Assert.Equal(0, GatewayMetrics.CalculateSuccessRate(4, 9));
        Assert.Equal(1, GatewayMetrics.CalculateSuccessRate(4, -1));
    }

    [Theory]
    [InlineData(new[] { 0.1, 0.2, 0.3, 0.4 }, 0.5, 0.25)]
    [InlineData(new[] { 0.1, 0.2, 0.3, 0.4 }, 0.95, 0.385)]
    [InlineData(new[] { 0.1, 0.2, 0.3, 0.4 }, 0.99, 0.397)]
    [InlineData(new[] { 3.0 }, 0.5, 3.0)]
    public void CalculateQuantile_LinearInterpolation(double[] samples, double quantile, double expected)
    {
        var actual = GatewayMetrics.CalculateQuantile(samples, quantile);

        Assert.Equal(expected, actual, 6);
    }

    [Fact]
    public void CalculateQuantile_EmptyReturnsZero()
    {
        Assert.Equal(0, GatewayMetrics.CalculateQuantile([], 0.5));
    }

    [Theory]
    [InlineData("storage_protection_critical", "STORAGE_PROTECTION_CRITICAL")]
    [InlineData(" CAPACITY_RESERVATION_FAILED ", "CAPACITY_RESERVATION_FAILED")]
    [InlineData("CAPACITY_EXHAUSTED", "CAPACITY_EXHAUSTED")]
    [InlineData("CAPACITY_PROBE_FAILED", "CAPACITY_PROBE_FAILED")]
    [InlineData("1.2.840.10008.1.2.3", "other")]
    [InlineData("", "other")]
    [InlineData(null, "other")]
    public void NormalizeRejectionReason_AllowsOnlyFiniteEnum(string? raw, string expected)
    {
        Assert.Equal(expected, GatewayMetrics.NormalizeRejectionReason(raw));
    }

    [Fact]
    public void Render_ProducesPrometheusTextWithBoundedLabelsAndNoUid()
    {
        var snapshot = new GatewayMetricsSnapshot(
            new Dictionary<TransferJobStatus, int>
            {
                [TransferJobStatus.Delivered] = 7,
                [TransferJobStatus.DeadLetter] = 2,
            },
            DeliveryAttemptsTotal: 4,
            DeliveryAttemptsFailed: 1,
            DeliverySuccessRate: 0.75,
            DeliveryDurationsSeconds: [0.1, 0.4, 1.2, 70],
            StorageFreeBytes: 1024,
            StorageUsedBytes: 512,
            StorageReservedBytes: 64,
            ReceptionRejectedByReason: new Dictionary<string, int>
            {
                ["storage_protection_critical"] = 2,
                ["1.2.840.113619.2.55"] = 3,
            },
            CleanupCandidates: 5);

        var text = GatewayMetrics.Render(snapshot);

        Assert.Contains("gateway_jobs_by_status{status=\"Delivered\"} 7\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_jobs_by_status{status=\"DeadLetter\"} 2\n", text, StringComparison.Ordinal);
        Assert.Contains("# TYPE gateway_jobs_by_status gauge\n", text, StringComparison.Ordinal);
        Assert.Contains("# TYPE gateway_delivery_total counter\n", text, StringComparison.Ordinal);
        Assert.Contains("# TYPE gateway_delivery_failures_total counter\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_delivery_total 4\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_delivery_failures_total 1\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_delivery_success_rate 0.75\n", text, StringComparison.Ordinal);
        Assert.Contains("# TYPE gateway_delivery_duration_seconds histogram\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_delivery_duration_seconds_bucket{le=\"0.1\"} 1\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_delivery_duration_seconds_bucket{le=\"0.5\"} 2\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_delivery_duration_seconds_bucket{le=\"+Inf\"} 4\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_delivery_duration_seconds_count 4\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_delivery_duration_seconds_sum 71.7\n", text, StringComparison.Ordinal);
        Assert.Contains("# TYPE gateway_delivery_duration_seconds_quantile gauge\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_delivery_duration_seconds_quantile{quantile=\"0.5\"} 0.8\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_delivery_duration_seconds_quantile{quantile=\"0.95\"}", text, StringComparison.Ordinal);
        Assert.Contains("gateway_delivery_duration_seconds_quantile{quantile=\"0.99\"}", text, StringComparison.Ordinal);
        Assert.Contains("gateway_storage_free_bytes 1024\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_storage_used_bytes 512\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_storage_reserved_bytes 64\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_reception_rejected_total{reason=\"STORAGE_PROTECTION_CRITICAL\"} 2\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_reception_rejected_total{reason=\"other\"} 3\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_cleanup_candidates 5\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("1.2.840.113619.2.55", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_EmptyDurations_EmitsZeroHistogramAndQuantiles()
    {
        var snapshot = new GatewayMetricsSnapshot(
            new Dictionary<TransferJobStatus, int>(),
            0,
            0,
            0,
            [],
            0,
            0,
            0,
            new Dictionary<string, int>(),
            0);

        var text = GatewayMetrics.Render(snapshot);

        Assert.Contains("gateway_delivery_duration_seconds_bucket{le=\"+Inf\"} 0\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_delivery_duration_seconds_sum 0\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_delivery_duration_seconds_quantile{quantile=\"0.5\"} 0\n", text, StringComparison.Ordinal);
        Assert.Contains("gateway_reception_rejected_total{reason=\"other\"} 0\n", text, StringComparison.Ordinal);
    }
}
