using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// 归档候选事实数据源：加载存储对象、转发状态、归档副本与尝试记录。
/// </summary>
public sealed class ArchiveCandidateSource : IArchiveCandidateSource
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public ArchiveCandidateSource(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<IReadOnlyList<ArchiveCandidateFacts>> GetCandidateFactsAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var storageObjects = await context.StorageObjects
            .AsNoTracking()
            .OrderBy(item => item.LocalCreatedAt)
            .ThenBy(item => item.ObjectId)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var objectInfo = await context.DicomObjects
            .AsNoTracking()
            .Select(item => new { item.Id, item.SopInstanceUid })
            .ToDictionaryAsync(item => item.Id, item => item.SopInstanceUid, cancellationToken)
            .ConfigureAwait(false);
        var transferStatuses = await context.TransferJobs
            .AsNoTracking()
            .Select(item => new { item.ObjectId, item.Status })
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var copies = await context.ArchiveCopies
            .AsNoTracking()
            .Select(copy => new { copy.ObjectId, copy.Status, copy.VerifiedAt, copy.AttemptCount })
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var attempts = await context.ArchiveAttempts
            .AsNoTracking()
            .Select(attempt => new { attempt.ObjectId, attempt.StartedAt, attempt.EndedAt })
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);

        var statusLookup = transferStatuses
            .GroupBy(item => item.ObjectId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<TransferJobStatus>)group.Select(item => item.Status).ToArray());
        var verifiedObjects = copies
            .Where(copy => copy.Status == ArchiveCopyStatus.Verified && copy.VerifiedAt.HasValue)
            .Select(copy => copy.ObjectId)
            .ToHashSet();
        var failedAttemptLookup = copies
            .Where(copy => copy.Status == ArchiveCopyStatus.Failed)
            .GroupBy(copy => copy.ObjectId)
            .ToDictionary(group => group.Key, group => group.Max(copy => copy.AttemptCount));
        var lastAttemptLookup = attempts
            .GroupBy(attempt => attempt.ObjectId)
            .ToDictionary(group => group.Key, group => (DateTimeOffset?)group.Max(attempt => attempt.StartedAt));
        var activeAttemptObjects = attempts
            .Where(attempt => attempt.EndedAt == null)
            .Select(attempt => attempt.ObjectId)
            .ToHashSet();

        return storageObjects
            .Select(storage => new ArchiveCandidateFacts(
                storage.ObjectId,
                objectInfo.GetValueOrDefault(storage.ObjectId) ?? string.Empty,
                storage.LocalPath,
                storage.LocalSize,
                storage.ChecksumValue,
                storage.LocalStorageStatus,
                storage.LocalCreatedAt,
                statusLookup.GetValueOrDefault(storage.ObjectId) ?? [],
                verifiedObjects.Contains(storage.ObjectId),
                failedAttemptLookup.GetValueOrDefault(storage.ObjectId),
                lastAttemptLookup.GetValueOrDefault(storage.ObjectId),
                activeAttemptObjects.Contains(storage.ObjectId)))
            .ToArray();
    }
}
