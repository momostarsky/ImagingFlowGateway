using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>导出任务、导出项与导出清理记录的持久化实现。</summary>
public sealed class ExportJobStore : IExportJobStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public ExportJobStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task CreateJobAsync(
        ExportJobRecord job,
        IReadOnlyList<ExportItemRecord> items,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(items);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.ExportJobs.Add(ToEntity(job));
        context.ExportItems.AddRange(items.Select(ToEntity));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ExportJobRecord?> GetJobAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.ExportJobs
            .AsNoTracking()
            .SingleOrDefaultAsync(job => job.Id == id, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<ExportJobRecord>> ListJobsAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.ExportJobs
            .AsNoTracking()
            .OrderByDescending(job => job.CreatedAt)
            .ThenBy(job => job.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task UpdateJobAsync(ExportJobRecord job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.ExportJobs
            .SingleOrDefaultAsync(candidate => candidate.Id == job.Id, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            throw new InvalidOperationException($"Export job '{job.Id:D}' was not found.");
        }

        Apply(entity, job);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ExportItemRecord>> ListItemsAsync(
        Guid jobId,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.ExportItems
            .AsNoTracking()
            .Where(item => item.ExportJobId == jobId)
            .OrderBy(item => item.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task UpdateItemAsync(ExportItemRecord item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.ExportItems
            .SingleOrDefaultAsync(candidate => candidate.Id == item.Id, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            throw new InvalidOperationException($"Export item '{item.Id:D}' was not found.");
        }

        Apply(entity, item);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ExportJobRecord>> ListCleanupCandidatesAsync(
        DateTimeOffset finishedBefore,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.ExportJobs
            .AsNoTracking()
            .Where(job => job.CleanedAt == null
                && job.FinishedAt != null
                && job.FinishedAt < finishedBefore
                && (job.Status == ExportJobStatus.Completed
                    || job.Status == ExportJobStatus.PartialFailed
                    || job.Status == ExportJobStatus.Failed
                    || job.Status == ExportJobStatus.Cancelled))
            .OrderBy(job => job.FinishedAt)
            .ThenBy(job => job.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task AddCleanupRecordAsync(
        ExportCleanupRecordData record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.ExportCleanupRecords.Add(new ExportCleanupRecord
        {
            Id = record.Id,
            ExportJobId = record.ExportJobId,
            Path = record.Path,
            DeletedBytes = record.DeletedBytes,
            Reason = record.Reason,
            Outcome = record.Outcome,
            CreatedAt = record.CreatedAt,
            DeletedAt = record.DeletedAt,
        });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveCleanupOutcomeAsync(
        Guid recordId,
        CleanupRecordOutcome outcome,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.ExportCleanupRecords
            .SingleOrDefaultAsync(record => record.Id == recordId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            throw new InvalidOperationException($"Export cleanup record '{recordId:D}' was not found.");
        }

        entity.Outcome = outcome;
        entity.DeletedAt = deletedAt;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task MarkJobCleanedAsync(Guid jobId, DateTimeOffset cleanedAt, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.ExportJobs
            .SingleOrDefaultAsync(job => job.Id == jobId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            throw new InvalidOperationException($"Export job '{jobId:D}' was not found.");
        }

        entity.CleanedAt = cleanedAt;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static ExportJob ToEntity(ExportJobRecord record) => new()
    {
        Id = record.Id,
        QueryId = record.QueryId,
        ProfileId = record.ProfileId,
        ProfileSnapshotHash = record.ProfileSnapshotHash,
        Status = record.Status,
        DestinationPath = record.DestinationPath,
        TotalObjects = record.TotalObjects,
        ExportedObjects = record.ExportedObjects,
        FailedObjects = record.FailedObjects,
        ReservedBytes = record.ReservedBytes,
        ManifestSha256 = record.ManifestSha256,
        PackageSha256 = record.PackageSha256,
        StartedAt = record.StartedAt,
        FinishedAt = record.FinishedAt,
        PausedAt = record.PausedAt,
        CleanedAt = record.CleanedAt,
        CreatedBy = record.CreatedBy,
        CreatedAt = record.CreatedAt,
        ErrorCode = record.ErrorCode,
        ErrorMessage = record.ErrorMessage,
        BurnedInOverrideJson = record.BurnedInOverrideJson,
    };

    private static void Apply(ExportJob entity, ExportJobRecord record)
    {
        entity.Status = record.Status;
        entity.DestinationPath = record.DestinationPath;
        entity.TotalObjects = record.TotalObjects;
        entity.ExportedObjects = record.ExportedObjects;
        entity.FailedObjects = record.FailedObjects;
        entity.ReservedBytes = record.ReservedBytes;
        entity.ManifestSha256 = record.ManifestSha256;
        entity.PackageSha256 = record.PackageSha256;
        entity.StartedAt = record.StartedAt;
        entity.FinishedAt = record.FinishedAt;
        entity.PausedAt = record.PausedAt;
        entity.CleanedAt = record.CleanedAt;
        entity.ErrorCode = record.ErrorCode;
        entity.ErrorMessage = record.ErrorMessage;
        entity.BurnedInOverrideJson = record.BurnedInOverrideJson;
    }

    private static ExportJobRecord ToRecord(ExportJob entity) => new(
        entity.Id,
        entity.QueryId,
        entity.ProfileId,
        entity.ProfileSnapshotHash,
        entity.Status,
        entity.DestinationPath,
        entity.TotalObjects,
        entity.ExportedObjects,
        entity.FailedObjects,
        entity.ReservedBytes,
        entity.ManifestSha256,
        entity.PackageSha256,
        entity.StartedAt,
        entity.FinishedAt,
        entity.PausedAt,
        entity.CleanedAt,
        entity.CreatedBy,
        entity.CreatedAt,
        entity.ErrorCode,
        entity.ErrorMessage,
        entity.BurnedInOverrideJson);

    private static ExportItem ToEntity(ExportItemRecord record) => new()
    {
        Id = record.Id,
        ExportJobId = record.ExportJobId,
        ObjectId = record.ObjectId,
        OutputPath = record.OutputPath,
        OutputSopInstanceUid = record.OutputSopInstanceUid,
        Status = record.Status,
        ErrorCode = record.ErrorCode,
        ErrorMessage = record.ErrorMessage,
        ValidationResult = record.ValidationResult,
        BurnedInRisk = record.BurnedInRisk,
        Checksum = record.Checksum,
    };

    private static void Apply(ExportItem entity, ExportItemRecord record)
    {
        entity.OutputPath = record.OutputPath;
        entity.OutputSopInstanceUid = record.OutputSopInstanceUid;
        entity.Status = record.Status;
        entity.ErrorCode = record.ErrorCode;
        entity.ErrorMessage = record.ErrorMessage;
        entity.ValidationResult = record.ValidationResult;
        entity.BurnedInRisk = record.BurnedInRisk;
        entity.Checksum = record.Checksum;
    }

    private static ExportItemRecord ToRecord(ExportItem entity) => new(
        entity.Id,
        entity.ExportJobId,
        entity.ObjectId,
        entity.OutputPath,
        entity.OutputSopInstanceUid,
        entity.Status,
        entity.ErrorCode,
        entity.ErrorMessage,
        entity.ValidationResult,
        entity.BurnedInRisk,
        entity.Checksum);
}
