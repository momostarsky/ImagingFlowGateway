using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// 任务与详情查询、分页实现，读取 system_setting 计算暂停标记。
/// </summary>
public sealed class TransferJobQueryStore : ITransferJobQueryService
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public TransferJobQueryStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<TransferJobQueryResult> ListAsync(TransferJobQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Limit is < 1 or > TransferJobOperationLimits.MaxListLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(query),
                query.Limit,
                $"Limit must be between 1 and {TransferJobOperationLimits.MaxListLimit}.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(query.Offset);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var filtered = context.TransferJobs.AsNoTracking().AsQueryable();
        if (query.Status is not null)
        {
            filtered = filtered.Where(job => job.Status == query.Status.Value);
        }

        if (query.DestinationId is not null)
        {
            filtered = filtered.Where(job => job.DestinationId == query.DestinationId.Value);
        }

        if (query.ObjectId is not null)
        {
            filtered = filtered.Where(job => job.ObjectId == query.ObjectId.Value);
        }

        var totalCount = await filtered.CountAsync(cancellationToken).ConfigureAwait(false);
        var ordered = (query.SortField, query.SortDescending) switch
        {
            (TransferJobSortField.StatusChangedAt, true) => filtered
                .OrderByDescending(job => job.StatusChangedAt)
                .ThenByDescending(job => job.Id),
            (TransferJobSortField.StatusChangedAt, false) => filtered
                .OrderBy(job => job.StatusChangedAt)
                .ThenBy(job => job.Id),
            (TransferJobSortField.Id, true) => filtered
                .OrderByDescending(job => job.Id)
                .ThenByDescending(job => job.CreatedAt),
            (TransferJobSortField.Id, false) => filtered
                .OrderBy(job => job.Id)
                .ThenBy(job => job.CreatedAt),
            (_, true) => filtered
                .OrderByDescending(job => job.CreatedAt)
                .ThenByDescending(job => job.Id),
            _ => filtered
                .OrderBy(job => job.CreatedAt)
                .ThenBy(job => job.Id),
        };
        var jobs = await ordered
            .Skip(query.Offset)
            .Take(query.Limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var pausedIds = await LoadPausedJobIdsAsync(context, jobs, cancellationToken).ConfigureAwait(false);
        var items = jobs
            .Select(job => new TransferJobListItem(
                job.Id,
                job.ObjectId,
                job.DestinationId,
                job.Status,
                job.Attempts,
                job.NextRetryAt,
                job.LastErrorCode,
                job.LastErrorMessage,
                pausedIds.Contains(job.Id),
                job.StatusChangedAt,
                job.CreatedAt))
            .ToList();

        return new TransferJobQueryResult(items, totalCount);
    }

    public async Task<TransferJobDetails?> GetAsync(Guid jobId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var job = await context.TransferJobs
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == jobId, cancellationToken)
            .ConfigureAwait(false);
        if (job is null)
        {
            return null;
        }

        var dicomObject = await context.DicomObjects
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == job.ObjectId, cancellationToken)
            .ConfigureAwait(false);
        var destination = await context.DicomNodes
            .AsNoTracking()
            .SingleOrDefaultAsync(node => node.Id == job.DestinationId, cancellationToken)
            .ConfigureAwait(false);
        var attempts = await context.TransferAttempts
            .AsNoTracking()
            .Where(attempt => attempt.JobId == job.Id)
            .OrderBy(attempt => attempt.StartedAt)
            .ThenBy(attempt => attempt.Id)
            .Select(attempt => new TransferJobAttemptSummary(
                attempt.Id,
                attempt.Result,
                attempt.ErrorCode,
                attempt.ErrorMessage,
                attempt.StartedAt,
                attempt.EndedAt))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var paused = await IsPausedAsync(context, job, cancellationToken).ConfigureAwait(false);

        var objectSummary = dicomObject is null
            ? null
            : new TransferJobObjectSummary(
                dicomObject.Id,
                dicomObject.SopInstanceUid,
                dicomObject.SopClassUid,
                dicomObject.StudyUid,
                dicomObject.SeriesUid,
                dicomObject.Modality,
                dicomObject.Size,
                dicomObject.Checksum);
        var destinationSummary = destination is null
            ? null
            : new TransferJobDestinationSummary(
                destination.Id,
                destination.Name,
                destination.AeTitle,
                destination.Host,
                destination.Port,
                destination.Enabled);

        return new TransferJobDetails(
            job.Id,
            job.ObjectId,
            job.DestinationId,
            job.Status,
            job.Attempts,
            job.NextRetryAt,
            job.LastErrorCode,
            job.LastErrorMessage,
            job.StatusChangedAt,
            job.CreatedAt,
            paused,
            objectSummary,
            destinationSummary,
            new TransferJobRoutingSummary(job.RouteRuleId, job.RouteSnapshotHash),
            attempts);
    }

    private static async Task<HashSet<Guid>> LoadPausedJobIdsAsync(
        GatewayDbContext context,
        IReadOnlyList<TransferJob> jobs,
        CancellationToken cancellationToken)
    {
        var candidates = jobs
            .Where(job => job.Status is TransferJobStatus.Pending or TransferJobStatus.RetryWait)
            .Select(job => job.Id)
            .ToList();
        if (candidates.Count == 0)
        {
            return [];
        }

        var keys = candidates.Select(TransferJobPauseKeys.ForJob).ToList();
        var storedKeys = await context.SystemSettings
            .AsNoTracking()
            .Where(setting => keys.Contains(setting.Key))
            .Select(setting => setting.Key)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var paused = new HashSet<Guid>();
        foreach (var storedKey in storedKeys)
        {
            if (TransferJobPauseKeys.TryParseJobId(storedKey, out var jobId))
            {
                paused.Add(jobId);
            }
        }

        return paused;
    }

    private static async Task<bool> IsPausedAsync(
        GatewayDbContext context,
        TransferJob job,
        CancellationToken cancellationToken)
    {
        if (job.Status is not (TransferJobStatus.Pending or TransferJobStatus.RetryWait))
        {
            return false;
        }

        var key = TransferJobPauseKeys.ForJob(job.Id);
        return await context.SystemSettings
            .AsNoTracking()
            .AnyAsync(setting => setting.Key == key, cancellationToken)
            .ConfigureAwait(false);
    }
}
