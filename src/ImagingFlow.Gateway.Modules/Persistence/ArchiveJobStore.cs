using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// 归档任务、尝试与副本的持久化实现：状态条件更新、续传偏移读取、失败记录与验证副本提交。
/// </summary>
public sealed class ArchiveJobStore : IArchiveJobRepository, IArchiveJobQueryService
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public ArchiveJobStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<ArchiveJobRecord> CreateJobAsync(ArchiveJobCreate create, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        if (create.TotalObjects < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(create), "Total objects must not be negative.");
        }

        var entity = new ArchiveJob
        {
            Id = Guid.NewGuid(),
            Status = ArchiveJobStatus.Pending,
            Window = create.Window,
            WindowStart = create.WindowStart,
            WindowEnd = create.WindowEnd,
            TotalObjects = create.TotalObjects,
            CompletedObjects = 0,
            FailedObjects = 0,
        };

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.ArchiveJobs.Add(entity);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<ArchiveJobRecord?> GetJobAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.ArchiveJobs
            .AsNoTracking()
            .SingleOrDefaultAsync(job => job.Id == id, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<ArchiveJobRecord?> GetActiveJobAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.ArchiveJobs
            .AsNoTracking()
            .Where(job => job.Status == ArchiveJobStatus.Pending || job.Status == ArchiveJobStatus.Running)
            .OrderBy(job => job.Status == ArchiveJobStatus.Running ? 0 : 1)
            .ThenByDescending(job => job.StartedAt)
            .ThenBy(job => job.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<bool> TryTransitionJobAsync(
        Guid id,
        ArchiveJobStatus expectedStatus,
        ArchiveJobStatus newStatus,
        int completedObjects,
        int failedObjects,
        DateTimeOffset? startedAt,
        DateTimeOffset? finishedAt,
        DateTimeOffset? cancelledAt,
        CancellationToken cancellationToken)
    {
        if (!ArchiveJobTransitions.CanTransition(expectedStatus, newStatus))
        {
            return false;
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var updated = await context.ArchiveJobs
            .Where(job => job.Id == id && job.Status == expectedStatus)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(job => job.Status, newStatus)
                    .SetProperty(job => job.CompletedObjects, completedObjects)
                    .SetProperty(job => job.FailedObjects, failedObjects)
                    .SetProperty(job => job.StartedAt, job => startedAt ?? job.StartedAt)
                    .SetProperty(job => job.FinishedAt, job => finishedAt ?? job.FinishedAt)
                    .SetProperty(job => job.CancelledAt, job => cancelledAt ?? job.CancelledAt),
                cancellationToken)
            .ConfigureAwait(false);
        return updated > 0;
    }

    public async Task UpdateJobProgressAsync(
        Guid id,
        int completedObjects,
        int failedObjects,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await context.ArchiveJobs
            .Where(job => job.Id == id && (job.Status == ArchiveJobStatus.Pending || job.Status == ArchiveJobStatus.Running))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(job => job.CompletedObjects, completedObjects)
                    .SetProperty(job => job.FailedObjects, failedObjects),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<ArchiveResumeState> GetResumeStateAsync(
        Guid objectId,
        Guid volumeId,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var copy = await context.ArchiveCopies
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.ObjectId == objectId && item.VolumeId == volumeId, cancellationToken)
            .ConfigureAwait(false);
        var latestAttempt = await context.ArchiveAttempts
            .AsNoTracking()
            .Where(attempt => attempt.ObjectId == objectId)
            .OrderByDescending(attempt => attempt.StartedAt)
            .ThenByDescending(attempt => attempt.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        var hasVerified = copy is not null && copy.Status == ArchiveCopyStatus.Verified && copy.VerifiedAt.HasValue;
        return new ArchiveResumeState(
            latestAttempt?.ResumeOffset ?? 0,
            copy?.AttemptCount ?? 0,
            hasVerified);
    }

    public async Task<ArchiveAttemptRecord> StartAttemptAsync(
        Guid jobId,
        Guid objectId,
        long resumeOffset,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken)
    {
        var entity = new ArchiveAttempt
        {
            Id = Guid.NewGuid(),
            ArchiveJobId = jobId,
            ObjectId = objectId,
            StartedAt = startedAt,
            EndedAt = null,
            Result = ArchiveAttemptResult.Failure,
            BytesTransferred = 0,
            ResumeOffset = resumeOffset,
        };

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.ArchiveAttempts.Add(entity);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<ArchiveAttemptRecord> FinishAttemptAsync(
        Guid attemptId,
        ArchiveAttemptFinish finish,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(finish);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.ArchiveAttempts
            .SingleOrDefaultAsync(attempt => attempt.Id == attemptId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Archive attempt '{attemptId}' was not found.");
        entity.Result = finish.Result;
        entity.EndedAt = finish.EndedAt;
        entity.BytesTransferred = finish.BytesTransferred;
        entity.ResumeOffset = finish.ResumeOffset;
        entity.ChecksumRemote = finish.ChecksumRemote;
        entity.ErrorCode = finish.ErrorCode;
        entity.ErrorMessage = finish.ErrorMessage;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task RecordCopyFailureAsync(ArchiveCopyFailure failure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(failure);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var copy = await context.ArchiveCopies
            .SingleOrDefaultAsync(
                item => item.ObjectId == failure.ObjectId && item.VolumeId == failure.VolumeId,
                cancellationToken)
            .ConfigureAwait(false);
        var verified = copy is not null && copy.Status == ArchiveCopyStatus.Verified && copy.VerifiedAt.HasValue;
        if (!verified)
        {
            if (copy is null)
            {
                copy = new ArchiveCopy
                {
                    Id = Guid.NewGuid(),
                    ObjectId = failure.ObjectId,
                    VolumeId = failure.VolumeId,
                };
                context.ArchiveCopies.Add(copy);
            }

            copy.RemotePath = failure.RemotePath;
            copy.Size = failure.SizeBytes;
            copy.Checksum = failure.Checksum;
            copy.Status = ArchiveCopyStatus.Failed;
            copy.VerifiedAt = null;
            copy.VerifiedSize = null;
            copy.AttemptCount = Math.Max(copy.AttemptCount, failure.AttemptCount);

            var storage = await context.StorageObjects
                .SingleOrDefaultAsync(item => item.ObjectId == failure.ObjectId, cancellationToken)
                .ConfigureAwait(false);
            if (storage is not null
                && storage.ArchiveStatus is not (ArchiveStatus.Archived or ArchiveStatus.Verified)
                && storage.ArchiveVerifiedAt is null)
            {
                storage.ArchiveStatus = ArchiveStatus.Failed;
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ArchiveCommitResult> CommitVerifiedCopyAsync(
        ArchiveVerifiedCopy commit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(commit);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var storage = await context.StorageObjects
                .SingleOrDefaultAsync(item => item.ObjectId == commit.ObjectId, cancellationToken)
                .ConfigureAwait(false);
            if (storage is null)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new ArchiveCommitResult(
                    ArchiveCommitOutcome.NotFound,
                    null,
                    ArchiveErrorCodes.JobNotFound,
                    "Storage object was not found.");
            }

            var copy = await context.ArchiveCopies
                .SingleOrDefaultAsync(
                    item => item.ObjectId == commit.ObjectId && item.VolumeId == commit.VolumeId,
                    cancellationToken)
                .ConfigureAwait(false);
            var alreadyVerified = copy is not null
                && copy.Status == ArchiveCopyStatus.Verified
                && copy.VerifiedAt.HasValue
                && storage.ArchiveStatus is ArchiveStatus.Archived or ArchiveStatus.Verified
                && storage.ArchiveVerifiedAt.HasValue;
            if (alreadyVerified)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new ArchiveCommitResult(ArchiveCommitOutcome.AlreadyVerified, copy!.Id, null, null);
            }

            if (copy is null)
            {
                copy = new ArchiveCopy
                {
                    Id = Guid.NewGuid(),
                    ObjectId = commit.ObjectId,
                    VolumeId = commit.VolumeId,
                };
                context.ArchiveCopies.Add(copy);
            }

            copy.RemotePath = commit.RemotePath;
            copy.Size = commit.SizeBytes;
            copy.Checksum = commit.Checksum;
            copy.Status = ArchiveCopyStatus.Verified;
            copy.VerifiedAt = commit.VerifiedAt;
            copy.VerifiedSize = commit.VerifiedSize;
            copy.AttemptCount = Math.Max(copy.AttemptCount, commit.AttemptCount);

            storage.ArchiveStatus = ArchiveStatus.Archived;
            storage.ArchiveVerifiedAt = commit.VerifiedAt;

            context.AuditEvents.Add(new AuditEvent
            {
                Id = Guid.NewGuid(),
                Actor = "WORKER",
                Action = ArchiveAuditActions.Verified,
                Resource = $"storage_object:{commit.ObjectId:D}",
                Timestamp = commit.VerifiedAt,
                Outcome = AuditOutcome.Success,
            });

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new ArchiveCommitResult(ArchiveCommitOutcome.Committed, copy.Id, null, null);
        }
        catch (DbUpdateException exception)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new ArchiveCommitResult(
                ArchiveCommitOutcome.StateConflict,
                null,
                ArchiveAttemptErrorCodes.StateConflict,
                exception.Message);
        }
    }

    public async Task<ArchiveJobQueryResult> QueryJobsAsync(ArchiveJobQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Limit is < 1 or > ArchiveJobQueryLimits.MaxListLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(query),
                query.Limit,
                $"Limit must be between 1 and {ArchiveJobQueryLimits.MaxListLimit}.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(query.Offset);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var jobs = context.ArchiveJobs.AsNoTracking().AsQueryable();
        if (query.Status.HasValue)
        {
            var status = query.Status.Value;
            jobs = jobs.Where(job => job.Status == status);
        }

        var total = await jobs.CountAsync(cancellationToken).ConfigureAwait(false);
        var ordered = (query.SortField, query.SortDescending) switch
        {
            (ArchiveJobSortField.Id, true) => jobs.OrderByDescending(job => job.Id),
            (ArchiveJobSortField.Id, false) => jobs.OrderBy(job => job.Id),
            (ArchiveJobSortField.Status, true) => jobs
                .OrderByDescending(job => job.Status)
                .ThenByDescending(job => job.StartedAt)
                .ThenByDescending(job => job.Id),
            (ArchiveJobSortField.Status, false) => jobs
                .OrderBy(job => job.Status)
                .ThenBy(job => job.StartedAt)
                .ThenBy(job => job.Id),
            (_, true) => jobs
                .OrderByDescending(job => job.StartedAt)
                .ThenByDescending(job => job.Id),
            _ => jobs
                .OrderBy(job => job.StartedAt)
                .ThenBy(job => job.Id),
        };
        var rows = await ordered
            .Skip(query.Offset)
            .Take(query.Limit)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        return new ArchiveJobQueryResult(rows.Select(ToListItem).ToArray(), total);
    }

    async Task<ArchiveJobDetails?> IArchiveJobQueryService.GetJobAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var job = await context.ArchiveJobs
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (job is null)
        {
            return null;
        }

        var attempts = await context.ArchiveAttempts
            .AsNoTracking()
            .Where(item => item.ArchiveJobId == id)
            .OrderBy(item => item.StartedAt)
            .ThenBy(item => item.Id)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var objectIds = attempts.Select(attempt => attempt.ObjectId).Distinct().ToArray();
        var sopUids = await context.DicomObjects
            .AsNoTracking()
            .Where(item => objectIds.Contains(item.Id))
            .Select(item => new { item.Id, item.SopInstanceUid })
            .ToDictionaryAsync(item => item.Id, item => item.SopInstanceUid, cancellationToken)
            .ConfigureAwait(false);
        var attemptDetails = attempts
            .Select(attempt => new ArchiveJobAttemptDetails(
                attempt.Id,
                attempt.ObjectId,
                sopUids.GetValueOrDefault(attempt.ObjectId),
                attempt.StartedAt,
                attempt.EndedAt,
                attempt.Result,
                attempt.ErrorCode,
                attempt.ErrorMessage,
                attempt.BytesTransferred,
                attempt.ResumeOffset,
                attempt.ChecksumRemote))
            .ToArray();
        return new ArchiveJobDetails(
            job.Id,
            job.Status,
            job.Window,
            job.WindowStart,
            job.WindowEnd,
            job.TotalObjects,
            job.CompletedObjects,
            job.FailedObjects,
            job.StartedAt,
            job.FinishedAt,
            job.CancelledAt,
            attemptDetails);
    }

    public async Task<ArchiveCopyDetails?> GetCopyBySopInstanceUidAsync(
        string sopInstanceUid,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sopInstanceUid))
        {
            return null;
        }

        var normalized = sopInstanceUid.Trim();
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await (
                from copy in context.ArchiveCopies.AsNoTracking()
                join dicom in context.DicomObjects.AsNoTracking() on copy.ObjectId equals dicom.Id
                where dicom.SopInstanceUid == normalized
                orderby copy.Status == ArchiveCopyStatus.Verified descending,
                    copy.VerifiedAt descending,
                    copy.Id
                select new { copy, dicom })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        return new ArchiveCopyDetails(
            row.copy.Id,
            row.copy.ObjectId,
            row.dicom.SopInstanceUid,
            row.dicom.StudyUid,
            row.dicom.SeriesUid,
            row.copy.VolumeId,
            row.copy.RemotePath,
            row.copy.Size,
            row.copy.Checksum,
            row.copy.Status,
            row.copy.VerifiedAt,
            row.copy.VerifiedSize,
            row.copy.AttemptCount);
    }

    private static ArchiveJobRecord ToRecord(ArchiveJob job)
        => new(
            job.Id,
            job.Status,
            job.Window,
            job.WindowStart,
            job.WindowEnd,
            job.TotalObjects,
            job.CompletedObjects,
            job.FailedObjects,
            job.StartedAt,
            job.FinishedAt,
            job.CancelledAt);

    private static ArchiveJobListItem ToListItem(ArchiveJob job)
        => new(
            job.Id,
            job.Status,
            job.Window,
            job.WindowStart,
            job.WindowEnd,
            job.TotalObjects,
            job.CompletedObjects,
            job.FailedObjects,
            job.StartedAt,
            job.FinishedAt,
            job.CancelledAt);

    private static ArchiveAttemptRecord ToRecord(ArchiveAttempt attempt)
        => new(
            attempt.Id,
            attempt.ArchiveJobId,
            attempt.ObjectId,
            attempt.StartedAt,
            attempt.EndedAt,
            attempt.Result,
            attempt.ErrorCode,
            attempt.ErrorMessage,
            attempt.BytesTransferred,
            attempt.ResumeOffset,
            attempt.ChecksumRemote);
}
