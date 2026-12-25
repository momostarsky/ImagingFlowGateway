using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Lifecycle;

/// <summary>
/// 归档任务服务：窗口判定、候选选择、定时/人工重试入队（人工重试受窗口策略约束）。
/// </summary>
public sealed class ArchiveJobService
{
    private readonly IArchiveJobRepository _repository;
    private readonly IArchiveCandidateSource _candidateSource;
    private readonly IStoragePolicyStore _policyStore;
    private readonly StorageOptions _storageOptions;
    private readonly TimeProvider _timeProvider;
    private readonly IAuditEventWriter? _auditWriter;

    public ArchiveJobService(
        IArchiveJobRepository repository,
        IArchiveCandidateSource candidateSource,
        IStoragePolicyStore policyStore,
        StorageOptions storageOptions,
        TimeProvider? timeProvider = null,
        IAuditEventWriter? auditWriter = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _candidateSource = candidateSource ?? throw new ArgumentNullException(nameof(candidateSource));
        _policyStore = policyStore ?? throw new ArgumentNullException(nameof(policyStore));
        _storageOptions = storageOptions ?? throw new ArgumentNullException(nameof(storageOptions));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _auditWriter = auditWriter;
    }

    public async Task<SyncWindowDecision> EvaluateWindowAsync(CancellationToken cancellationToken)
    {
        var policy = await _policyStore.GetOrCreateAsync(cancellationToken).ConfigureAwait(false);
        var now = _timeProvider.GetUtcNow();
        return SyncWindow.Evaluate(now, _storageOptions.Archive, policy);
    }

    public async Task<IReadOnlyList<ArchiveCandidate>> SelectCandidatesAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var facts = await _candidateSource.GetCandidateFactsAsync(cancellationToken).ConfigureAwait(false);
        return ArchiveCandidateSelector.Select(facts, now, _storageOptions.Archive);
    }

    public async Task<ArchiveJobOperationResult> StartScheduledJobAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var policy = await _policyStore.GetOrCreateAsync(cancellationToken).ConfigureAwait(false);
        var decision = SyncWindow.Evaluate(now, _storageOptions.Archive, policy);
        if (!_storageOptions.Archive.Enabled)
        {
            return Failure(
                ArchiveJobOperationOutcome.SyncDisabled,
                ArchiveErrorCodes.SyncDisabled,
                "Archive sync is disabled by configuration.");
        }

        if (!decision.IsOpen)
        {
            return Failure(
                ArchiveJobOperationOutcome.OutsideWindow,
                ArchiveErrorCodes.OutsideWindow,
                $"Archive sync window is not open ({decision.Reason}).");
        }

        var active = await _repository.GetActiveJobAsync(cancellationToken).ConfigureAwait(false);
        if (active is not null)
        {
            return Failure(
                ArchiveJobOperationOutcome.Conflict,
                ArchiveErrorCodes.JobConflict,
                "An active archive job already exists.");
        }

        var candidates = await SelectCandidatesAsync(now, cancellationToken).ConfigureAwait(false);
        if (candidates.Count == 0)
        {
            return Failure(
                ArchiveJobOperationOutcome.NoCandidates,
                ArchiveErrorCodes.NoCandidates,
                "No archive candidates are ready.");
        }

        var job = await _repository
            .CreateJobAsync(
                new ArchiveJobCreate(
                    decision.WindowStartUtc,
                    decision.WindowEndUtc,
                    decision.WindowKey,
                    candidates.Count),
                cancellationToken)
            .ConfigureAwait(false);
        return Success(job);
    }

    public async Task<ArchiveJobOperationResult> RetryAsync(
        Guid jobId,
        string actor,
        CancellationToken cancellationToken)
    {
        var sourceJob = await _repository.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (sourceJob is null)
        {
            return Failure(
                ArchiveJobOperationOutcome.JobNotFound,
                ArchiveErrorCodes.JobNotFound,
                $"Archive job '{jobId:D}' was not found.");
        }

        if (Core.Domain.ArchiveJobTransitions.IsActive(sourceJob.Status))
        {
            return Failure(
                ArchiveJobOperationOutcome.Conflict,
                ArchiveErrorCodes.JobConflict,
                "The requested archive job is still active.");
        }

        var now = _timeProvider.GetUtcNow();
        var policy = await _policyStore.GetOrCreateAsync(cancellationToken).ConfigureAwait(false);
        var decision = SyncWindow.Evaluate(now, _storageOptions.Archive, policy);
        if (!_storageOptions.Archive.Enabled)
        {
            return Failure(
                ArchiveJobOperationOutcome.SyncDisabled,
                ArchiveErrorCodes.SyncDisabled,
                "Archive sync is disabled by configuration.");
        }

        if (!decision.IsOpen)
        {
            return Failure(
                ArchiveJobOperationOutcome.OutsideWindow,
                ArchiveErrorCodes.OutsideWindow,
                $"Archive sync window is not open ({decision.Reason}).");
        }

        var active = await _repository.GetActiveJobAsync(cancellationToken).ConfigureAwait(false);
        if (active is not null)
        {
            return Failure(
                ArchiveJobOperationOutcome.Conflict,
                ArchiveErrorCodes.JobConflict,
                "An active archive job already exists.");
        }

        var candidates = await SelectCandidatesAsync(now, cancellationToken).ConfigureAwait(false);
        if (candidates.Count == 0)
        {
            return Failure(
                ArchiveJobOperationOutcome.NoCandidates,
                ArchiveErrorCodes.NoCandidates,
                "No archive candidates are ready.");
        }

        var job = await _repository
            .CreateJobAsync(
                new ArchiveJobCreate(
                    decision.WindowStartUtc,
                    decision.WindowEndUtc,
                    decision.WindowKey,
                    candidates.Count),
                cancellationToken)
            .ConfigureAwait(false);
        if (_auditWriter is not null)
        {
            await _auditWriter
                .WriteAsync(
                    new AuditEntry(
                        string.IsNullOrWhiteSpace(actor) ? "OPERATOR" : actor,
                        ArchiveAuditActions.Retried,
                        $"archive_job:{job.Id:D}",
                        now,
                        Core.Domain.AuditOutcome.Success),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        return Success(job);
    }

    private static ArchiveJobOperationResult Failure(
        ArchiveJobOperationOutcome outcome,
        string errorCode,
        string message)
        => new(outcome, null, errorCode, message);

    private static ArchiveJobOperationResult Success(ArchiveJobRecord job)
        => new(
            ArchiveJobOperationOutcome.Success,
            new ArchiveJobListItem(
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
                job.CancelledAt),
            null,
            null);
}
