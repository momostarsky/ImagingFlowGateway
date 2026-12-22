using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// 以 system_setting 键保存任务暂停标记，暂停/恢复不改任务状态并在同一事务内写入审计。
/// </summary>
public sealed class JobPauseStore : ITransferJobPauseStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public JobPauseStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<TransferJobOperationOutcome> PauseAsync(
        Guid jobId,
        string actor,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        var normalizedActor = TransferJobActorNormalizer.Normalize(actor);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var failure = await LockEligibleJobAsync(context, jobId, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return failure.Value;
        }

        var key = TransferJobPauseKeys.ForJob(jobId);
        var alreadyPaused = await context.SystemSettings
            .AsNoTracking()
            .AnyAsync(setting => setting.Key == key, cancellationToken)
            .ConfigureAwait(false);
        if (alreadyPaused)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return TransferJobOperationOutcome.Idempotent;
        }

        context.SystemSettings.Add(new SystemSetting
        {
            Key = key,
            Value = TransferJobPauseKeys.PausedValue,
            UpdatedAt = occurredAt,
        });
        context.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            Actor = normalizedActor,
            Action = TransferJobOperationAuditActions.Paused,
            Resource = $"transfer_job:{jobId:D}",
            Timestamp = occurredAt,
            Outcome = AuditOutcome.Success,
        });

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return TransferJobOperationOutcome.Success;
    }

    public async Task<TransferJobOperationOutcome> ResumeAsync(
        Guid jobId,
        string actor,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        var normalizedActor = TransferJobActorNormalizer.Normalize(actor);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var failure = await LockEligibleJobAsync(context, jobId, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return failure.Value;
        }

        var key = TransferJobPauseKeys.ForJob(jobId);
        var setting = await context.SystemSettings
            .SingleOrDefaultAsync(candidate => candidate.Key == key, cancellationToken)
            .ConfigureAwait(false);
        if (setting is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return TransferJobOperationOutcome.Idempotent;
        }

        context.SystemSettings.Remove(setting);
        context.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            Actor = normalizedActor,
            Action = TransferJobOperationAuditActions.Resumed,
            Resource = $"transfer_job:{jobId:D}",
            Timestamp = occurredAt,
            Outcome = AuditOutcome.Success,
        });

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return TransferJobOperationOutcome.Success;
    }

    public async Task ClearAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var key = TransferJobPauseKeys.ForJob(jobId);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (context.Database.IsNpgsql())
        {
            await context.SystemSettings
                .Where(setting => setting.Key == key)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var setting = await context.SystemSettings
            .SingleOrDefaultAsync(candidate => candidate.Key == key, cancellationToken)
            .ConfigureAwait(false);
        if (setting is not null)
        {
            context.SystemSettings.Remove(setting);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 仅允许 Pending/RetryWait 任务暂停或恢复；Npgsql 下通过同值更新锁定任务行，
    /// 与 Worker 领取/取消迁移在同一任务行上串行化。
    /// </summary>
    private static async Task<TransferJobOperationOutcome?> LockEligibleJobAsync(
        GatewayDbContext context,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        if (context.Database.IsNpgsql())
        {
            var eligible = await context.TransferJobs
                .Where(job => job.Id == jobId
                    && (job.Status == TransferJobStatus.Pending || job.Status == TransferJobStatus.RetryWait))
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(job => job.StatusChangedAt, job => job.StatusChangedAt),
                    cancellationToken)
                .ConfigureAwait(false);
            if (eligible == 1)
            {
                return null;
            }

            var exists = await context.TransferJobs
                .AsNoTracking()
                .AnyAsync(job => job.Id == jobId, cancellationToken)
                .ConfigureAwait(false);
            return exists ? TransferJobOperationOutcome.InvalidState : TransferJobOperationOutcome.NotFound;
        }

        var job = await context.TransferJobs
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == jobId, cancellationToken)
            .ConfigureAwait(false);
        if (job is null)
        {
            return TransferJobOperationOutcome.NotFound;
        }

        return job.Status is TransferJobStatus.Pending or TransferJobStatus.RetryWait
            ? null
            : TransferJobOperationOutcome.InvalidState;
    }
}
