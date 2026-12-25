using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Lifecycle;

/// <summary>
/// 归档候选选择：已持久化、已全部转发、无有效副本、达到最小年龄、未超出重试/退避上限；
/// 同一对象去重并应用批次数量/字节上限。
/// </summary>
public sealed class ArchiveCandidateSelector
{
    public static IReadOnlyList<ArchiveCandidate> Select(
        IReadOnlyList<ArchiveCandidateFacts> facts,
        DateTimeOffset now,
        StorageArchiveOptions options)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxObjectsPerBatch <= 0 || options.MaxBytesPerBatch <= 0)
        {
            return [];
        }

        var minCreatedAt = now - TimeSpan.FromDays(options.MinObjectAgeDays);
        var seen = new HashSet<Guid>();
        var selected = new List<ArchiveCandidate>();
        long selectedBytes = 0;
        var ordered = facts
            .OrderBy(item => item.LocalCreatedAt)
            .ThenBy(item => item.ObjectId);

        foreach (var fact in ordered)
        {
            if (selected.Count >= options.MaxObjectsPerBatch)
            {
                break;
            }

            if (!seen.Add(fact.ObjectId))
            {
                continue;
            }

            if (fact.ObjectId == Guid.Empty
                || fact.LocalStorageStatus != LocalStorageStatus.Persisted
                || fact.HasVerifiedCopy
                || fact.HasActiveAttempt
                || fact.LocalCreatedAt > minCreatedAt
                || fact.SizeBytes < 0
                || string.IsNullOrWhiteSpace(fact.LocalPath))
            {
                continue;
            }

            if (fact.TransferStatuses.Count == 0
                || fact.TransferStatuses.Any(status => status != TransferJobStatus.Delivered))
            {
                continue;
            }

            var failedAttempts = Math.Max(fact.FailedCopyAttempts, 0);
            if (!ArchiveRetryPolicy.CanRetry(failedAttempts, options)
                || !ArchiveRetryPolicy.IsBackoffElapsed(failedAttempts, fact.LastAttemptAt, now, options))
            {
                continue;
            }

            if (selected.Count > 0 && selectedBytes + fact.SizeBytes > options.MaxBytesPerBatch)
            {
                break;
            }

            selected.Add(new ArchiveCandidate(
                fact.ObjectId,
                fact.SopInstanceUid,
                fact.LocalPath,
                fact.SizeBytes,
                fact.Checksum,
                fact.LocalCreatedAt));
            selectedBytes += fact.SizeBytes;
        }

        return selected;
    }
}
