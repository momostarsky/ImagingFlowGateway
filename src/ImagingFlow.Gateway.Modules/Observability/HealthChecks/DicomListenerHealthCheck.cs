using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ImagingFlow.Gateway.Observability.HealthChecks;

/// <summary>
/// 就绪检查：读取 WorkerHost 写入的 worker.dicom_listener 心跳。
/// 心跳缺失、状态非 listening 或超时返回 Degraded，而非整体 Unhealthy。
/// </summary>
public sealed class DicomListenerHealthCheck : IHealthCheck
{
    private readonly ISystemSettingStore _settingStore;
    private readonly ObservabilityOptions _options;
    private readonly TimeProvider _timeProvider;

    public DicomListenerHealthCheck(
        ISystemSettingStore settingStore,
        ObservabilityOptions options,
        TimeProvider? timeProvider = null)
    {
        _settingStore = settingStore ?? throw new ArgumentNullException(nameof(settingStore));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.HealthCheckTimeoutSeconds));
        try
        {
            var raw = await _settingStore
                .GetAsync(DicomListenerHeartbeat.SettingKey, timeoutCts.Token)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return HealthCheckResult.Degraded(
                    "DICOM listener heartbeat is missing.",
                    data: new Dictionary<string, object> { ["errorCode"] = "DICOM_LISTENER_HEARTBEAT_MISSING" });
            }

            if (!DicomListenerHeartbeat.TryParse(raw, out var snapshot) || snapshot is null)
            {
                return HealthCheckResult.Degraded(
                    "DICOM listener heartbeat is invalid.",
                    data: new Dictionary<string, object> { ["errorCode"] = "DICOM_LISTENER_HEARTBEAT_INVALID" });
            }

            var data = new Dictionary<string, object>
            {
                ["status"] = snapshot.Status,
                ["port"] = snapshot.Port,
                ["updatedAt"] = snapshot.UpdatedAt,
            };
            if (!string.Equals(snapshot.Status, DicomListenerHeartbeat.StatusListening, StringComparison.OrdinalIgnoreCase))
            {
                data["errorCode"] = "DICOM_LISTENER_NOT_LISTENING";
                return HealthCheckResult.Degraded("DICOM listener is not listening.", data: data);
            }

            var age = _timeProvider.GetUtcNow() - snapshot.UpdatedAt;
            if (age > TimeSpan.FromSeconds(_options.DicomListenerHeartbeatTimeoutSeconds))
            {
                data["errorCode"] = "DICOM_LISTENER_HEARTBEAT_STALE";
                return HealthCheckResult.Degraded("DICOM listener heartbeat is stale.", data: data);
            }

            return HealthCheckResult.Healthy("DICOM listener is listening.", data);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Degraded(
                "DICOM listener heartbeat check timed out.",
                data: new Dictionary<string, object> { ["errorCode"] = "DICOM_LISTENER_HEARTBEAT_TIMEOUT" });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return HealthCheckResult.Degraded(
                "DICOM listener heartbeat check failed.",
                exception,
                new Dictionary<string, object> { ["errorCode"] = "DICOM_LISTENER_HEARTBEAT_UNAVAILABLE" });
        }
    }
}
