using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

public sealed class CleanupJobStore : ICleanupJobRepository
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public CleanupJobStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<CleanupJob> CreateAsync(
        CleanupJobMode mode,
        int candidateCount,
        long candidateBytes,
        CleanupJobStatus status,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken)
    {
        if (candidateCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(candidateCount), "Candidate count must not be negative.");
        }

        if (candidateBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(candidateBytes), "Candidate bytes must not be negative.");
        }

        var job = new CleanupJob
        {
            Id = Guid.NewGuid(),
            Mode = mode,
            CandidateCount = candidateCount,
            CandidateBytes = candidateBytes,
            Status = status,
            StartedAt = startedAt,
            FinishedAt = startedAt,
            DeletedCount = 0,
        };

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.CleanupJobs.Add(job);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return job;
    }

    public async Task<CleanupJob?> GetAsync(Guid jobId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.CleanupJobs
            .AsNoTracking()
            .SingleOrDefaultAsync(job => job.Id == jobId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CleanupJob>> ListAsync(int limit, CancellationToken cancellationToken)
    {
        if (limit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be greater than zero.");
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.CleanupJobs
            .AsNoTracking()
            .OrderByDescending(job => job.StartedAt)
            .Take(limit)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<CleanupJobRecord> CreateDryRunAsync(
        int candidateCount,
        long candidateBytes,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken)
    {
        var job = await CreateAsync(
            CleanupJobMode.DryRun,
            candidateCount,
            candidateBytes,
            CleanupJobStatus.Completed,
            startedAt,
            cancellationToken).ConfigureAwait(false);
        return ToRecord(job);
    }

    public async Task<IReadOnlyList<CleanupJobRecord>> ListRecentAsync(int limit, CancellationToken cancellationToken)
    {
        var jobs = await ListAsync(limit, cancellationToken).ConfigureAwait(false);
        return jobs.Select(ToRecord).ToArray();
    }

    public async Task<CleanupJobQueryResult> QueryAsync(
        CleanupJobQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Limit is < 1 or > CleanupJobQueryLimits.MaxListLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(query),
                query.Limit,
                $"Limit must be between 1 and {CleanupJobQueryLimits.MaxListLimit}.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(query.Offset);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var jobs = context.CleanupJobs.AsNoTracking().AsQueryable();
        var totalCount = await jobs.CountAsync(cancellationToken).ConfigureAwait(false);
        var ordered = (query.SortField, query.SortDescending) switch
        {
            (CleanupJobSortField.Id, true) => jobs
                .OrderByDescending(job => job.Id)
                .ThenByDescending(job => job.StartedAt),
            (CleanupJobSortField.Id, false) => jobs
                .OrderBy(job => job.Id)
                .ThenBy(job => job.StartedAt),
            (CleanupJobSortField.Status, true) => jobs
                .OrderByDescending(job => job.Status)
                .ThenByDescending(job => job.Id),
            (CleanupJobSortField.Status, false) => jobs
                .OrderBy(job => job.Status)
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
        return new CleanupJobQueryResult(rows.Select(ToRecord).ToArray(), totalCount);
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
