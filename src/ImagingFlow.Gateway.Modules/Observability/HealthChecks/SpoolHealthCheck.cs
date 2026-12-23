using ImagingFlow.Gateway.Core.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ImagingFlow.Gateway.Observability.HealthChecks;

/// <summary>
/// 就绪检查：Spool 目录可创建且可写入临时探测文件。
/// 探测失败返回 Unhealthy，与监听心跳降级区分。
/// </summary>
public sealed class SpoolHealthCheck : IHealthCheck
{
    private readonly string _spoolPath;
    private readonly string _tempPath;
    private readonly ObservabilityOptions _options;

    public SpoolHealthCheck(string spoolPath, ObservabilityOptions options)
    {
        if (string.IsNullOrWhiteSpace(spoolPath))
        {
            throw new ArgumentException("Spool path must not be empty.", nameof(spoolPath));
        }

        _spoolPath = spoolPath;
        _tempPath = Path.Combine(spoolPath, "temp");
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.HealthCheckTimeoutSeconds));
        string? probePath = null;
        try
        {
            Directory.CreateDirectory(_tempPath);
            probePath = Path.Combine(_tempPath, $".ready-probe-{Guid.NewGuid():N}");
            var payload = new byte[] { 0x4F, 0x4B };
            await using (var stream = new FileStream(
                probePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 16,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(payload, timeoutCts.Token).ConfigureAwait(false);
                await stream.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            }

            File.Delete(probePath);
            probePath = null;
            return HealthCheckResult.Healthy(
                "Spool directory is writable.",
                new Dictionary<string, object> { ["path"] = _spoolPath });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy(
                "Spool write probe timed out.",
                data: new Dictionary<string, object> { ["errorCode"] = "SPOOL_PROBE_TIMEOUT" });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy(
                "Spool directory is not writable.",
                exception,
                new Dictionary<string, object> { ["errorCode"] = "SPOOL_UNWRITABLE" });
        }
        finally
        {
            if (probePath is not null)
            {
                try
                {
                    File.Delete(probePath);
                }
                catch (IOException)
                {
                    // 探测文件清理失败不改变健康结论。
                }
                catch (UnauthorizedAccessException)
                {
                    // 同上。
                }
            }
        }
    }
}
