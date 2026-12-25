using ImagingFlow.Gateway.Core.Configuration;

namespace ImagingFlow.Gateway.Lifecycle;

/// <summary>
/// 归档重试策略：指数退避（base * 2^(attempts-1)）与最大尝试次数上限。
/// </summary>
public static class ArchiveRetryPolicy
{
    public static bool CanRetry(int failedAttemptCount, StorageArchiveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return failedAttemptCount < options.MaxAttemptsPerObject;
    }

    public static TimeSpan ComputeDelay(int failedAttemptCount, StorageArchiveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (failedAttemptCount <= 0)
        {
            return TimeSpan.Zero;
        }

        var baseSeconds = (double)options.RetryBaseDelaySeconds;
        var maxSeconds = (double)options.RetryMaxDelaySeconds;
        var exponent = Math.Min(failedAttemptCount - 1, 20);
        var delaySeconds = Math.Min(baseSeconds * Math.Pow(2, exponent), maxSeconds);
        if (delaySeconds < 0)
        {
            delaySeconds = 0;
        }

        return TimeSpan.FromSeconds(delaySeconds);
    }

    public static bool IsBackoffElapsed(
        int failedAttemptCount,
        DateTimeOffset? lastAttemptAt,
        DateTimeOffset now,
        StorageArchiveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (failedAttemptCount <= 0 || !lastAttemptAt.HasValue)
        {
            return true;
        }

        var delay = ComputeDelay(failedAttemptCount, options);
        return now >= lastAttemptAt.Value + delay;
    }
}
