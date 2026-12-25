using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// 受保护清理的持久化实现：任务与记录先落库，再更新对象删除状态。
/// </summary>
public sealed class CleanupExecutionStore : ICleanupExecutionStore, ICleanupRecordQueryStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public CleanupExecutionStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<IReadOnlyList<CleanupExecutionCandidate>> GetCandidatesAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var storages = await context.StorageObjects
            .AsNoTracking()
            .OrderBy(item => item.LocalCreatedAt)
            .ThenBy(item => item.ObjectId)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var sopUids = await context.DicomObjects
            .AsNoTracking()
            .Select(item => new { item.Id, item.SopInstanceUid })
            .ToDictionaryAsync(item => item.Id, item => item.SopInstanceUid, cancellationToken)
            .ConfigureAwait(false);
        var transfers = await context.TransferJobs
            .AsNoTracking()
            .Select(item => new { item.ObjectId, item.Status })
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var copies = await context.ArchiveCopies
            .AsNoTracking()
            .OrderByDescending(copy => copy.Status == ArchiveCopyStatus.Verified)
            .ThenByDescending(copy => copy.VerifiedAt)
            .ThenBy(copy => copy.Id)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);

        var transferLookup = transfers
            .GroupBy(item => item.ObjectId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<TransferJobStatus>)group.Select(item => item.Status).ToArray());
        var copyLookup = copies
            .GroupBy(copy => copy.ObjectId)
            .ToDictionary(
                group => group.Key,
                group => group.FirstOrDefault(copy => copy.Status == ArchiveCopyStatus.Verified && copy.VerifiedAt.HasValue)
                    ?? group.First());

        return storages
            .Select(storage =>
            {
                var copy = copyLookup.GetValueOrDefault(storage.ObjectId);
                var verified = copy is not null && copy.Status == ArchiveCopyStatus.Verified && copy.VerifiedAt.HasValue;
                return new CleanupExecutionCandidate(
                    storage.ObjectId,
                    sopUids.GetValueOrDefault(storage.ObjectId),
                    storage.LocalPath,
                    storage.LocalSize,
                    storage.LocalStorageStatus,
                    storage.LocalCreatedAt,
                    transferLookup.GetValueOrDefault(storage.ObjectId) ?? [],
                    storage.ArchiveStatus,
                    storage.ArchiveVerifiedAt,
                    verified ? copy!.Id : null,
                    copy?.Status,
                    copy?.VerifiedAt,
                    copy?.Size,
                    copy?.Checksum,
                    copy?.VerifiedSize,
                    storage.LocalSize,
                    storage.ChecksumValue);
            })
            .ToArray();
    }

    public async Task<CleanupJobCreationResult> CreateCleanupJobAsync(
        CleanupJobMode mode,
        IReadOnlyList<CleanupPreparedRecord> records,
        long totalBytes,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
        {
            throw new ArgumentException("At least one cleanup record is required.", nameof(records));
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var job = new CleanupJob
        {
            Id = Guid.NewGuid(),
            Mode = mode,
            Status = CleanupJobStatus.Running,
            CandidateCount = records.Count,
            CandidateBytes = records.Sum(record => record.SizeBytes),
            TotalBytes = totalBytes,
            DeletedCount = 0,
            FailedCount = 0,
            StartedAt = startedAt,
            FinishedAt = null,
        };
        context.CleanupJobs.Add(job);
        var createdRecords = new List<CreatedCleanupRecord>(records.Count);
        foreach (var record in records)
        {
            var entity = new CleanupRecord
            {
                Id = Guid.NewGuid(),
                CleanupJobId = job.Id,
                ObjectId = record.ObjectId,
                LocalPath = record.LocalPath,
                SizeBytes = record.SizeBytes,
                VerifiedCopyId = record.VerifiedCopyId,
                Reason = record.Reason,
                Outcome = CleanupRecordOutcome.Pending,
            };
            context.CleanupRecords.Add(entity);
            createdRecords.Add(new CreatedCleanupRecord(entity.Id, record.ObjectId));
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new CleanupJobCreationResult(ToRecord(job), createdRecords);
    }

    public async Task MarkRecordDeletedAsync(Guid recordId, DateTimeOffset deletedAt, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var record = await context.CleanupRecords
            .SingleOrDefaultAsync(item => item.Id == recordId, cancellationToken)
            .ConfigureAwait(false);
        if (record is null)
        {
            return;
        }

        record.Outcome = CleanupRecordOutcome.Deleted;
        record.DeletedAt = deletedAt;
        record.ErrorCode = null;
        record.ErrorMessage = null;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task MarkRecordFailedAsync(
        Guid recordId,
        string errorCode,
        string errorMessage,
        DateTimeOffset failedAt,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var record = await context.CleanupRecords
            .SingleOrDefaultAsync(item => item.Id == recordId, cancellationToken)
            .ConfigureAwait(false);
        if (record is null)
        {
            return;
        }

        record.Outcome = CleanupRecordOutcome.Failed;
        record.DeletedAt = null;
        record.ErrorCode = errorCode;
        record.ErrorMessage = errorMessage;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task MarkObjectDeletedAsync(Guid objectId, DateTimeOffset deletedAt, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var storage = await context.StorageObjects
            .SingleOrDefaultAsync(item => item.ObjectId == objectId, cancellationToken)
            .ConfigureAwait(false);
        if (storage is null)
        {
            return;
        }

        storage.LocalStorageStatus = LocalStorageStatus.Deleted;
        storage.LocalDeletedAt = deletedAt;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task FinalizeCleanupJobAsync(
        Guid jobId,
        CleanupJobStatus status,
        int deletedCount,
        int failedCount,
        DateTimeOffset finishedAt,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var job = await context.CleanupJobs
            .SingleOrDefaultAsync(item => item.Id == jobId, cancellationToken)
            .ConfigureAwait(false);
        if (job is null)
        {
            return;
        }

        job.Status = status;
        job.DeletedCount = deletedCount;
        job.FailedCount = failedCount;
        job.FinishedAt = finishedAt;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CleanupRecordDetails>> ListByJobAsync(
        Guid cleanupJobId,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var records = await context.CleanupRecords
            .AsNoTracking()
            .Where(record => record.CleanupJobId == cleanupJobId)
            .OrderBy(record => record.ObjectId)
            .ThenBy(record => record.Id)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        if (records.Length == 0)
        {
            return [];
        }

        var objectIds = records.Select(record => record.ObjectId).Distinct().ToArray();
        var sopUids = await context.DicomObjects
            .AsNoTracking()
            .Where(item => objectIds.Contains(item.Id))
            .Select(item => new { item.Id, item.SopInstanceUid })
            .ToDictionaryAsync(item => item.Id, item => item.SopInstanceUid, cancellationToken)
            .ConfigureAwait(false);
        return records
            .Select(record => new CleanupRecordDetails(
                record.Id,
                record.CleanupJobId,
                record.ObjectId,
                sopUids.GetValueOrDefault(record.ObjectId),
                record.LocalPath,
                record.SizeBytes,
                record.VerifiedCopyId,
                record.Reason,
                record.Outcome,
                record.DeletedAt,
                record.ErrorCode,
                record.ErrorMessage))
            .ToArray();
    }

    private static CleanupJobRecord ToRecord(CleanupJob job)
        => new(
            job.Id,
            job.Mode,
            job.Status,
            job.CandidateCount,
            job.CandidateBytes,
            job.DeletedCount,
            job.StartedAt,
            job.FinishedAt,
            job.TotalBytes,
            job.FailedCount);
}
