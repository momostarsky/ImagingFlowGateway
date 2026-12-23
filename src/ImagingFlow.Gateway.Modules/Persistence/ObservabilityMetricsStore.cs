using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// 从持久化表聚合指标与 Dead Letter 告警信号，不在内存中保存跨请求状态。
/// </summary>
public sealed class ObservabilityMetricsStore : IObservabilityMetricsDataSource, ITransferJobAlertSignalSource
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public ObservabilityMetricsStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<ObservabilityMetricsData> GetMetricsDataAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var statusCounts = await context.TransferJobs
            .AsNoTracking()
            .GroupBy(job => job.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var jobsByStatus = statusCounts.ToDictionary(item => item.Status, item => item.Count);

        var attempts = await context.TransferAttempts
            .AsNoTracking()
            .Select(attempt => new { attempt.Result, attempt.StartedAt, attempt.EndedAt })
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var failed = attempts.Count(attempt => attempt.Result != TransferAttemptResult.Success);
        var durations = attempts
            .Where(attempt => attempt.EndedAt.HasValue && attempt.EndedAt.Value >= attempt.StartedAt)
            .Select(attempt => (attempt.EndedAt!.Value - attempt.StartedAt).TotalSeconds)
            .ToArray();

        var rejections = await context.StorageProtectionEvents
            .AsNoTracking()
            .Where(item => item.EventType == StorageProtectionEventType.CapacityRejected
                || item.EventType == StorageProtectionEventType.ReceiveAborted)
            .GroupBy(item => item.ReasonCode)
            .Select(group => new { ReasonCode = group.Key, Count = group.Count() })
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var rejectionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in rejections)
        {
            var key = string.IsNullOrWhiteSpace(item.ReasonCode) ? "UNKNOWN" : item.ReasonCode.Trim();
            rejectionCounts[key] = rejectionCounts.TryGetValue(key, out var current)
                ? current + item.Count
                : item.Count;
        }

        return new ObservabilityMetricsData(
            jobsByStatus,
            attempts.Length,
            failed,
            durations,
            rejectionCounts);
    }

    public async Task<int> CountDeadLettersSinceAsync(DateTimeOffset since, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);
        return await context.TransferJobs
            .AsNoTracking()
            .CountAsync(
                job => job.Status == TransferJobStatus.DeadLetter && job.StatusChangedAt >= since,
                cancellationToken)
            .ConfigureAwait(false);
    }
}
