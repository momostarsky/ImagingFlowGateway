using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Claims pending/retry-wait transfer jobs and records delivery attempts and audit events.
/// </summary>
public sealed class TransferJobStore : ITransferJobStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public TransferJobStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<TransferJobClaim?> ClaimNextAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var job = await FindClaimableJobAsync(context, now, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        job.Status = TransferJobStatus.InProgress;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        var dicomObject = await context.DicomObjects
            .AsNoTracking()
            .SingleAsync(candidate => candidate.Id == job.ObjectId, cancellationToken)
            .ConfigureAwait(false);

        return new TransferJobClaim(
            job.Id,
            job.ObjectId,
            job.DestinationId,
            job.Attempts,
            dicomObject.SopInstanceUid,
            dicomObject.FilePath,
            dicomObject.Checksum,
            dicomObject.Size);
    }

    public async Task CompleteAsync(Guid jobId, TransferJobCompletion completion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(completion);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var job = await context.TransferJobs
            .SingleOrDefaultAsync(candidate => candidate.Id == jobId, cancellationToken)
            .ConfigureAwait(false);
        if (job is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        job.Status = completion.Status;
        job.Attempts += 1;
        job.NextRetryAt = completion.NextRetryAt;

        context.TransferAttempts.Add(new TransferAttempt
        {
            Id = Guid.NewGuid(),
            JobId = jobId,
            StartedAt = now,
            EndedAt = now,
            Result = completion.Result,
            ErrorCode = completion.ErrorCode,
            ErrorMessage = completion.ErrorMessage,
        });

        context.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            Actor = "WORKER",
            Action = completion.Status == TransferJobStatus.Delivered ? "C_STORE_DELIVERED" : "C_STORE_DELIVERY_FAILED",
            Resource = $"transfer_job:{jobId:D}",
            Timestamp = now,
            Outcome = completion.Status == TransferJobStatus.Delivered ? AuditOutcome.Success : AuditOutcome.Failure,
        });

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<DicomNodeData?> GetNodeAsync(Guid nodeId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await context.DicomNodes
            .AsNoTracking()
            .Where(node => node.Id == nodeId)
            .Select(node => new DicomNodeData(node.Id, node.Name, node.AeTitle, node.Host, node.Port, node.Enabled))
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<DicomObjectData?> GetObjectAsync(Guid objectId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await context.DicomObjects
            .AsNoTracking()
            .Where(dicomObject => dicomObject.Id == objectId)
            .Select(dicomObject => new DicomObjectData(
                dicomObject.Id,
                dicomObject.SopInstanceUid,
                dicomObject.FilePath,
                dicomObject.Checksum,
                dicomObject.Size))
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<TransferJob?> FindClaimableJobAsync(
        GatewayDbContext context,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (context.Database.IsNpgsql())
        {
            return await context.TransferJobs
                .FromSqlRaw(
                    """
                    SELECT * FROM transfer_job
                    WHERE status IN ('Pending', 'RetryWait')
                      AND (next_retry_at IS NULL OR next_retry_at <= {0})
                    ORDER BY id
                    FOR UPDATE SKIP LOCKED
                    LIMIT 1
                    """,
                    now)
                .SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        return await context.TransferJobs
            .Where(job => job.Status == TransferJobStatus.Pending
                || (job.Status == TransferJobStatus.RetryWait && (job.NextRetryAt == null || job.NextRetryAt <= now)))
            .OrderBy(job => job.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
