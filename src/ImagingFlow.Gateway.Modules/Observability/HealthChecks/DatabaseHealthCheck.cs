using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ImagingFlow.Gateway.Observability.HealthChecks;

/// <summary>
/// 就绪检查：数据库可连接且迁移无待应用项。
/// 数据库不可达为 Unhealthy；迁移待应用为 Degraded。
/// </summary>
public sealed class DatabaseHealthCheck : IHealthCheck
{
    private readonly IDatabaseHealthProbe _probe;
    private readonly ObservabilityOptions _options;

    public DatabaseHealthCheck(IDatabaseHealthProbe probe, ObservabilityOptions options)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.HealthCheckTimeoutSeconds));
        try
        {
            var result = await _probe.CheckAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!result.CanConnect)
            {
                return HealthCheckResult.Unhealthy(
                    "Database is unreachable.",
                    data: new Dictionary<string, object>
                    {
                        ["errorCode"] = result.ErrorCode ?? "DATABASE_UNREACHABLE",
                    });
            }

            if (!result.MigrationsUpToDate)
            {
                return HealthCheckResult.Degraded(
                    "Database has pending migrations.",
                    data: new Dictionary<string, object>
                    {
                        ["errorCode"] = result.ErrorCode ?? "MIGRATIONS_PENDING",
                    });
            }

            return HealthCheckResult.Healthy("Database is reachable and migrations are up to date.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy(
                "Database health probe timed out.",
                data: new Dictionary<string, object> { ["errorCode"] = "DATABASE_PROBE_TIMEOUT" });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy(
                "Database health probe failed.",
                exception,
                new Dictionary<string, object> { ["errorCode"] = "DATABASE_PROBE_FAILED" });
        }
    }
}
