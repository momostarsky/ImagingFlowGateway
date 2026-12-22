using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Persists validated transfer job transitions with a conditional status update, attempt, and audit event.
/// </summary>
public sealed class TransferJobTransitionStore : ITransferJobTransitionStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public TransferJobTransitionStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<TransferJobTransitionSnapshot?> GetAsync(Guid jobId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await context.TransferJobs
            .AsNoTracking()
            .Where(job => job.Id == jobId)
            .Select(job => new TransferJobTransitionSnapshot(job.Id, job.Status, job.Attempts, job.NextRetryAt))
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> TryApplyAsync(TransferJobTransitionUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        var errorCode = Truncate(update.ErrorCode, TransferJobTransitionLimits.MaxErrorCodeLength);
        var attemptIncrement = update.IncrementAttempts ? 1 : 0;

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        bool applied;
        if (context.Database.IsNpgsql())
        {
            var affected = await ApplyConditionalUpdateAsync(
                context,
                update,
                errorCode,
                attemptIncrement,
                cancellationToken).ConfigureAwait(false);
            applied = affected == 1;
        }
        else
        {
            applied = await ApplyTrackedUpdateAsync(
                context,
                update,
                errorCode,
                attemptIncrement,
                cancellationToken).ConfigureAwait(false);
        }

        if (!applied)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        if (update.Attempt is not null)
        {
            context.TransferAttempts.Add(new TransferAttempt
            {
                Id = Guid.NewGuid(),
                JobId = update.JobId,
                StartedAt = update.Attempt.StartedAt ?? update.OccurredAt,
                EndedAt = update.Attempt.EndedAt ?? update.OccurredAt,
                Result = update.Attempt.Result,
                ErrorCode = Truncate(update.Attempt.ErrorCode, TransferJobTransitionLimits.MaxErrorCodeLength),
                ErrorMessage = update.Attempt.ErrorMessage,
            });
        }

        context.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            Actor = Truncate(update.Actor, TransferJobTransitionLimits.MaxActorLength) ?? "UNKNOWN",
            Action = update.AuditAction,
            Resource = $"transfer_job:{update.JobId:D}",
            Timestamp = update.OccurredAt,
            Outcome = update.AuditOutcome,
        });

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static async Task<int> ApplyConditionalUpdateAsync(
        GatewayDbContext context,
        TransferJobTransitionUpdate update,
        string? errorCode,
        int attemptIncrement,
        CancellationToken cancellationToken)
    {
        return await context.TransferJobs
            .Where(job => job.Id == update.JobId && job.Status == update.ExpectedStatus)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(job => job.Status, update.TargetStatus)
                    .SetProperty(job => job.StatusChangedAt, update.OccurredAt)
                    .SetProperty(job => job.Attempts, job => job.Attempts + attemptIncrement)
                    .SetProperty(job => job.NextRetryAt, update.NextRetryAt)
                    .SetProperty(job => job.LastErrorCode, errorCode)
                    .SetProperty(job => job.LastErrorMessage, update.ErrorMessage)
                    .SetProperty(job => job.LeaseOwner, (string?)null)
                    .SetProperty(job => job.LeaseExpiresAt, (DateTimeOffset?)null),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<bool> ApplyTrackedUpdateAsync(
        GatewayDbContext context,
        TransferJobTransitionUpdate update,
        string? errorCode,
        int attemptIncrement,
        CancellationToken cancellationToken)
    {
        var job = await context.TransferJobs
            .SingleOrDefaultAsync(candidate => candidate.Id == update.JobId, cancellationToken)
            .ConfigureAwait(false);
        if (job is null || job.Status != update.ExpectedStatus)
        {
            return false;
        }

        job.Status = update.TargetStatus;
        job.StatusChangedAt = update.OccurredAt;
        job.Attempts += attemptIncrement;
        job.NextRetryAt = update.NextRetryAt;
        job.LastErrorCode = errorCode;
        job.LastErrorMessage = update.ErrorMessage;
        job.LeaseOwner = null;
        job.LeaseExpiresAt = null;
        return true;
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength];
    }
}
