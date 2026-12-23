using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Claims pending/retry-wait transfer jobs and records delivery outcomes through the unified transition service.
/// </summary>
public sealed class TransferJobStore : ITransferJobStore
{
    private const string WorkerActor = "WORKER";
    private const int MaxClaimAttempts = 8;

    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;
    private readonly ITransferJobTransitionService _transitionService;

    public TransferJobStore(
        IDbContextFactory<GatewayDbContext> contextFactory,
        ITransferJobTransitionService transitionService)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _transitionService = transitionService ?? throw new ArgumentNullException(nameof(transitionService));
    }

    public async Task<TransferJobClaim?> ClaimNextAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxClaimAttempts; attempt++)
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var candidate = await FindClaimableJobAsync(context, now, cancellationToken).ConfigureAwait(false);
            if (candidate is null)
            {
                return null;
            }

            var transition = await _transitionService.TransitionAsync(
                new TransferJobTransitionRequest(
                    candidate.JobId,
                    TransferJobStatus.InProgress,
                    TransferJobTransitionReasons.Claimed,
                    WorkerActor),
                cancellationToken).ConfigureAwait(false);
            if (transition.Outcome != TransferJobTransitionOutcome.Success)
            {
                continue;
            }

            return new TransferJobClaim(
                candidate.JobId,
                candidate.ObjectId,
                candidate.DestinationId,
                candidate.Attempts,
                candidate.SopInstanceUid,
                candidate.FilePath,
                candidate.Checksum,
                candidate.SizeBytes);
        }

        return null;
    }

    public async Task CompleteAsync(Guid jobId, TransferJobCompletion completion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(completion);

        await _transitionService.TransitionAsync(
            new TransferJobTransitionRequest(
                jobId,
                completion.Status,
                ResolveReason(completion.Status),
                WorkerActor,
                completion.ErrorCode,
                completion.ErrorMessage,
                completion.NextRetryAt,
                new TransferJobTransitionAttempt(
                    completion.Result,
                    completion.ErrorCode,
                    completion.ErrorMessage)),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<DicomNodeData?> GetNodeAsync(Guid nodeId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await context.DicomNodes
            .AsNoTracking()
            .Where(node => node.Id == nodeId)
            .Select(node => new DicomNodeData(node.Id, node.Name, node.AeTitle, node.Host, node.Port, node.Enabled, node.UseTls))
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

    private static string ResolveReason(TransferJobStatus status) => status switch
    {
        TransferJobStatus.Delivered => TransferJobTransitionReasons.DeliverySucceeded,
        TransferJobStatus.RetryWait => TransferJobTransitionReasons.DeliveryRetryable,
        TransferJobStatus.Unknown => TransferJobTransitionReasons.DeliveryUnknown,
        TransferJobStatus.DeadLetter => TransferJobTransitionReasons.MaxAttemptsExceeded,
        TransferJobStatus.Pending => TransferJobTransitionReasons.LeaseExpired,
        TransferJobStatus.Cancelled => TransferJobTransitionReasons.ManualCancel,
        TransferJobStatus.InProgress => TransferJobTransitionReasons.Claimed,
        _ => TransferJobTransitionReasons.DeliveryPermanent,
    };

    private static async Task<TransferJobCandidate?> FindClaimableJobAsync(
        GatewayDbContext context,
        DateTimeOffset now,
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
        return await context.TransferJobs
            .AsNoTracking()
            .Where(job => (job.Status == TransferJobStatus.Pending || job.Status == TransferJobStatus.RetryWait)
                && !pausedIds.Contains(job.Id)
                && (job.NextRetryAt == null || job.NextRetryAt <= now))
            .OrderBy(job => job.Id)
            .Join(
                context.DicomObjects.AsNoTracking(),
                job => job.ObjectId,
                dicomObject => dicomObject.Id,
                (job, dicomObject) => new TransferJobCandidate(
                    job.Id,
                    job.ObjectId,
                    job.DestinationId,
                    job.Attempts,
                    dicomObject.SopInstanceUid,
                    dicomObject.FilePath,
                    dicomObject.Checksum,
                    dicomObject.Size))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private sealed record TransferJobCandidate(
        Guid JobId,
        Guid ObjectId,
        Guid DestinationId,
        int Attempts,
        string SopInstanceUid,
        string FilePath,
        string Checksum,
        long SizeBytes);
}
