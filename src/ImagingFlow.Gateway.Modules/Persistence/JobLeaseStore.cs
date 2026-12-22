using System.Data.Common;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Persists atomic transfer job claims with row skipping, heartbeat lease renewals, and expired lease reclamation.
/// </summary>
public sealed class JobLeaseStore : IJobLeaseStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public JobLeaseStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<JobLeaseClaim?> TryClaimNextAsync(
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        var owner = ValidateLeaseOwner(leaseOwner);
        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "Lease duration must be greater than zero.");
        }

        var utcNow = now.ToUniversalTime();
        var expiresAt = utcNow + leaseDuration;

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        ClaimedJobRow? claimed;
        if (context.Database.IsNpgsql())
        {
            claimed = await ClaimWithSkipLockedAsync(
                context,
                transaction,
                owner,
                utcNow,
                expiresAt,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            claimed = await ClaimTrackedAsync(
                context,
                owner,
                utcNow,
                expiresAt,
                cancellationToken).ConfigureAwait(false);
        }

        if (claimed is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        var objectData = await context.DicomObjects
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == claimed.Value.ObjectId, cancellationToken)
            .ConfigureAwait(false);
        if (objectData is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        context.AuditEvents.Add(CreateAudit(
            owner,
            TransferJobAuditActions.Claimed,
            claimed.Value.JobId,
            utcNow));

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        var jobClaim = new TransferJobClaim(
            claimed.Value.JobId,
            claimed.Value.ObjectId,
            claimed.Value.DestinationId,
            claimed.Value.Attempts,
            objectData.SopInstanceUid,
            objectData.FilePath,
            objectData.Checksum,
            objectData.Size);

        return new JobLeaseClaim(jobClaim, owner, utcNow, expiresAt);
    }

    public async Task<bool> TryRenewAsync(
        Guid jobId,
        string leaseOwner,
        DateTimeOffset now,
        DateTimeOffset leaseExpiresAt,
        CancellationToken cancellationToken)
    {
        var owner = ValidateLeaseOwner(leaseOwner);
        var utcNow = now.ToUniversalTime();
        var expiresAt = leaseExpiresAt.ToUniversalTime();
        if (expiresAt <= utcNow)
        {
            throw new ArgumentOutOfRangeException(
                nameof(leaseExpiresAt),
                "Lease expiration must be after the current time.");
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        if (context.Database.IsNpgsql())
        {
            var affected = await context.TransferJobs
                .Where(job => job.Id == jobId
                    && job.Status == TransferJobStatus.InProgress
                    && job.LeaseOwner == owner
                    && job.LeaseExpiresAt != null
                    && job.LeaseExpiresAt > utcNow)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(job => job.LeaseExpiresAt, expiresAt),
                    cancellationToken)
                .ConfigureAwait(false);
            return affected == 1;
        }

        var candidate = await context.TransferJobs
            .SingleOrDefaultAsync(job => job.Id == jobId, cancellationToken)
            .ConfigureAwait(false);
        if (candidate is null
            || candidate.Status != TransferJobStatus.InProgress
            || !string.Equals(candidate.LeaseOwner, owner, StringComparison.Ordinal)
            || candidate.LeaseExpiresAt is null
            || candidate.LeaseExpiresAt <= utcNow)
        {
            return false;
        }

        candidate.LeaseExpiresAt = expiresAt;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<Guid>> ReclaimExpiredAsync(
        DateTimeOffset now,
        string actor,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(actor))
        {
            throw new ArgumentException("Actor must not be empty.", nameof(actor));
        }

        var utcNow = now.ToUniversalTime();
        var truncatedActor = Truncate(actor, JobLeaseLimits.MaxActorLength) ?? "UNKNOWN";

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        IReadOnlyList<Guid> reclaimedIds;
        if (context.Database.IsNpgsql())
        {
            reclaimedIds = await ReclaimWithReturningAsync(context, transaction, utcNow, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            reclaimedIds = await ReclaimTrackedAsync(context, utcNow, cancellationToken).ConfigureAwait(false);
        }

        foreach (var jobId in reclaimedIds)
        {
            context.AuditEvents.Add(CreateAudit(
                truncatedActor,
                TransferJobAuditActions.LeaseExpired,
                jobId,
                utcNow));
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return reclaimedIds;
    }

    private static async Task<ClaimedJobRow?> ClaimWithSkipLockedAsync(
        GatewayDbContext context,
        IDbContextTransaction transaction,
        string leaseOwner,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        var connection = context.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = """
            WITH candidate AS (
                SELECT job.id
                FROM transfer_job AS job
                WHERE job.status IN ('Pending', 'RetryWait')
                  AND (job.next_retry_at IS NULL OR job.next_retry_at <= @now)
                  AND (job.lease_owner IS NULL OR job.lease_expires_at IS NULL OR job.lease_expires_at <= @now)
                  AND NOT EXISTS (
                      SELECT 1
                      FROM system_setting AS setting
                      WHERE setting.key = 'transfer_job.paused:' || job.id::text
                  )
                  AND EXISTS (
                      SELECT 1
                      FROM dicom_object AS obj
                      WHERE obj.id = job.object_id
                  )
                ORDER BY job.id
                FOR UPDATE SKIP LOCKED
                LIMIT 1
            )
            UPDATE transfer_job AS job
            SET status = 'InProgress',
                lease_owner = @lease_owner,
                lease_expires_at = @lease_expires_at,
                status_changed_at = @now,
                next_retry_at = NULL,
                last_error_code = NULL,
                last_error_message = NULL
            FROM candidate
            WHERE job.id = candidate.id
            RETURNING job.id, job.object_id, job.destination_id, job.attempts;
            """;

        AddParameter(command, "@now", now);
        AddParameter(command, "@lease_owner", leaseOwner);
        AddParameter(command, "@lease_expires_at", expiresAt);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new ClaimedJobRow(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetGuid(2),
            reader.GetInt32(3));
    }

    private static async Task<ClaimedJobRow?> ClaimTrackedAsync(
        GatewayDbContext context,
        string leaseOwner,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        var pausedKeys = await context.SystemSettings
            .AsNoTracking()
            .Where(setting => setting.Key.StartsWith(TransferJobPauseKeys.Prefix))
            .Select(setting => setting.Key)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var pausedIds = pausedKeys
            .Select(key => TransferJobPauseKeys.TryParseJobId(key, out var jobId) ? jobId : Guid.Empty)
            .Where(jobId => jobId != Guid.Empty)
            .ToArray();
        var candidate = await (
                from job in context.TransferJobs
                where (job.Status == TransferJobStatus.Pending || job.Status == TransferJobStatus.RetryWait)
                    && !pausedIds.Contains(job.Id)
                    && (job.NextRetryAt == null || job.NextRetryAt <= now)
                    && (job.LeaseOwner == null || job.LeaseExpiresAt == null || job.LeaseExpiresAt <= now)
                join obj in context.DicomObjects on job.ObjectId equals obj.Id
                orderby job.Id
                select job)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (candidate is null)
        {
            return null;
        }

        candidate.Status = TransferJobStatus.InProgress;
        candidate.LeaseOwner = leaseOwner;
        candidate.LeaseExpiresAt = expiresAt;
        candidate.StatusChangedAt = now;
        candidate.NextRetryAt = null;
        candidate.LastErrorCode = null;
        candidate.LastErrorMessage = null;

        return new ClaimedJobRow(
            candidate.Id,
            candidate.ObjectId,
            candidate.DestinationId,
            candidate.Attempts);
    }

    private static async Task<IReadOnlyList<Guid>> ReclaimWithReturningAsync(
        GatewayDbContext context,
        IDbContextTransaction transaction,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var connection = context.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = """
            UPDATE transfer_job
            SET status = 'Pending',
                lease_owner = NULL,
                lease_expires_at = NULL,
                status_changed_at = @now,
                next_retry_at = NULL,
                last_error_code = NULL,
                last_error_message = NULL
            WHERE status = 'InProgress'
              AND (lease_expires_at IS NULL OR lease_expires_at <= @now)
            RETURNING id;
            """;

        AddParameter(command, "@now", now);

        var reclaimed = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            reclaimed.Add(reader.GetGuid(0));
        }

        reclaimed.Sort();
        return reclaimed;
    }

    private static async Task<IReadOnlyList<Guid>> ReclaimTrackedAsync(
        GatewayDbContext context,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var jobs = await context.TransferJobs
            .Where(job => job.Status == TransferJobStatus.InProgress
                && (job.LeaseExpiresAt == null || job.LeaseExpiresAt <= now))
            .OrderBy(job => job.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var job in jobs)
        {
            job.Status = TransferJobStatus.Pending;
            job.LeaseOwner = null;
            job.LeaseExpiresAt = null;
            job.StatusChangedAt = now;
            job.NextRetryAt = null;
            job.LastErrorCode = null;
            job.LastErrorMessage = null;
        }

        return jobs.Select(job => job.Id).ToList();
    }

    private static AuditEvent CreateAudit(string actor, string action, Guid jobId, DateTimeOffset timestamp)
        => new()
        {
            Id = Guid.NewGuid(),
            Actor = actor,
            Action = action,
            Resource = $"transfer_job:{jobId:D}",
            Timestamp = timestamp,
            Outcome = AuditOutcome.Success,
        };

    private static string ValidateLeaseOwner(string leaseOwner)
    {
        if (string.IsNullOrWhiteSpace(leaseOwner))
        {
            throw new ArgumentException("Lease owner must not be empty.", nameof(leaseOwner));
        }

        var trimmed = leaseOwner.Trim();
        if (trimmed.Length > JobLeaseLimits.MaxLeaseOwnerLength)
        {
            throw new ArgumentException(
                $"Lease owner must not exceed {JobLeaseLimits.MaxLeaseOwnerLength} characters.",
                nameof(leaseOwner));
        }

        return trimmed;
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength];
    }

    private readonly record struct ClaimedJobRow(Guid JobId, Guid ObjectId, Guid DestinationId, int Attempts);
}
