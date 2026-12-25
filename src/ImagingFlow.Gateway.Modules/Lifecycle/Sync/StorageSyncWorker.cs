using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.Extensions.Hosting;

namespace ImagingFlow.Gateway.Lifecycle;

public enum SyncCycleOutcome
{
    Disabled,
    OutsideWindow,
    NoCandidates,
    ProbeFailed,
    Completed,
    Failed,
    Cancelled,
}

public sealed record SyncCycleResult(
    SyncCycleOutcome Outcome,
    Guid? JobId,
    int CompletedObjects,
    int FailedObjects,
    string? ErrorCode,
    string? ErrorMessage);

/// <summary>
/// 存储同步 Worker：窗口内启动归档任务、分块写入、校验后提交、窗口结束安全中断并保留续传偏移。
/// </summary>
public sealed class StorageSyncWorker : BackgroundService
{
    private readonly StorageOptions _storageOptions;
    private readonly IArchiveJobRepository _repository;
    private readonly ArchiveJobService _jobService;
    private readonly IRemoteStorageAdapter _adapter;
    private readonly IRemoteStorageVolumeStore _volumeStore;
    private readonly ArchiveCompletionService _completionService;
    private readonly ChunkedTransfer _transfer;
    private readonly Func<string, string> _resolveLocalPath;
    private readonly IStoragePolicyStore _policyStore;
    private readonly TimeProvider _timeProvider;
    private readonly IAuditEventWriter? _auditWriter;
    private readonly IAlertEventStore? _alertStore;

    public StorageSyncWorker(
        StorageOptions storageOptions,
        IArchiveJobRepository repository,
        ArchiveJobService jobService,
        IRemoteStorageAdapter adapter,
        IRemoteStorageVolumeStore volumeStore,
        ArchiveCompletionService completionService,
        Func<string, string> resolveLocalPath,
        IStoragePolicyStore policyStore,
        TimeProvider? timeProvider = null,
        IAuditEventWriter? auditWriter = null,
        IAlertEventStore? alertStore = null)
    {
        _storageOptions = storageOptions ?? throw new ArgumentNullException(nameof(storageOptions));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _jobService = jobService ?? throw new ArgumentNullException(nameof(jobService));
        _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
        _volumeStore = volumeStore ?? throw new ArgumentNullException(nameof(volumeStore));
        _completionService = completionService ?? throw new ArgumentNullException(nameof(completionService));
        _resolveLocalPath = resolveLocalPath ?? throw new ArgumentNullException(nameof(resolveLocalPath));
        _policyStore = policyStore ?? throw new ArgumentNullException(nameof(policyStore));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _auditWriter = auditWriter;
        _alertStore = alertStore;
        _transfer = new ChunkedTransfer(checked((int)_storageOptions.Archive.ChunkSizeBytes));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunCycleAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // 轮询循环不得因单次异常退出；下个周期继续。
            }

            try
            {
                var interval = TimeSpan.FromSeconds(Math.Max(1, _storageOptions.Archive.PollIntervalSeconds));
                await Task.Delay(interval, _timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task<SyncCycleResult> RunCycleAsync(CancellationToken cancellationToken)
    {
        var archiveOptions = _storageOptions.Archive;
        if (!archiveOptions.Enabled)
        {
            return new SyncCycleResult(SyncCycleOutcome.Disabled, null, 0, 0, null, "Archive sync is disabled.");
        }

        var now = _timeProvider.GetUtcNow();
        var policy = await _policyStore.GetOrCreateAsync(cancellationToken).ConfigureAwait(false);
        var window = SyncWindow.Evaluate(now, archiveOptions, policy);
        var job = await _repository.GetActiveJobAsync(cancellationToken).ConfigureAwait(false);

        if (job is not null)
        {
            if (!window.IsOpen)
            {
                await CancelJobAsync(job, now, cancellationToken).ConfigureAwait(false);
                return new SyncCycleResult(
                    SyncCycleOutcome.Cancelled,
                    job.Id,
                    job.CompletedObjects,
                    job.FailedObjects,
                    ArchiveAttemptErrorCodes.WindowEnded,
                    "Archive sync window closed before active job resumed.");
            }
        }
        else
        {
            if (!window.IsOpen)
            {
                return new SyncCycleResult(SyncCycleOutcome.OutsideWindow, null, 0, 0, null, window.Reason);
            }

            if (string.IsNullOrWhiteSpace(_adapter.RootPath))
            {
                return new SyncCycleResult(
                    SyncCycleOutcome.ProbeFailed,
                    null,
                    0,
                    0,
                    ArchiveErrorCodes.RemoteNotConfigured,
                    "Remote root path is not configured.");
            }

            var probe = await _adapter.ProbeAsync(requiredBytes: 0, cancellationToken).ConfigureAwait(false);
            if (!probe.Available)
            {
                await TryWriteAlertAsync(
                    ArchiveAlertTypes.SyncFailed,
                    "archive_sync:remote_probe",
                    $"{probe.ErrorCode}: {probe.ErrorMessage}",
                    now,
                    cancellationToken).ConfigureAwait(false);
                return new SyncCycleResult(
                    SyncCycleOutcome.ProbeFailed,
                    null,
                    0,
                    0,
                    probe.ErrorCode ?? RemoteStorageErrorCodes.IoError,
                    probe.ErrorMessage);
            }

            var creation = await _jobService.StartScheduledJobAsync(cancellationToken).ConfigureAwait(false);
            if (!creation.Success)
            {
                var outcome = creation.Outcome switch
                {
                    ArchiveJobOperationOutcome.NoCandidates => SyncCycleOutcome.NoCandidates,
                    ArchiveJobOperationOutcome.OutsideWindow or ArchiveJobOperationOutcome.SyncDisabled => SyncCycleOutcome.OutsideWindow,
                    _ => SyncCycleOutcome.Failed,
                };
                return new SyncCycleResult(
                    outcome,
                    null,
                    0,
                    0,
                    creation.ErrorCode,
                    creation.ErrorMessage);
            }

            job = await _repository.GetJobAsync(creation.Job!.Id, cancellationToken).ConfigureAwait(false);
            if (job is null)
            {
                return new SyncCycleResult(
                    SyncCycleOutcome.Failed,
                    creation.Job.Id,
                    0,
                    0,
                    ArchiveErrorCodes.JobNotFound,
                    "Archive job disappeared after creation.");
            }
        }

        return await ProcessActiveJobAsync(job, archiveOptions, policy, cancellationToken).ConfigureAwait(false);
    }

    private async Task<SyncCycleResult> ProcessActiveJobAsync(
        ArchiveJobRecord job,
        StorageArchiveOptions archiveOptions,
        StoragePolicySnapshot policy,
        CancellationToken cancellationToken)
    {
        var completed = job.CompletedObjects;
        var failed = job.FailedObjects;

        if (job.Status == ArchiveJobStatus.Pending)
        {
            var startedAt = _timeProvider.GetUtcNow();
            var transitioned = await _repository
                .TryTransitionJobAsync(
                    job.Id,
                    ArchiveJobStatus.Pending,
                    ArchiveJobStatus.Running,
                    completed,
                    failed,
                    startedAt,
                    finishedAt: null,
                    cancelledAt: null,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!transitioned)
            {
                var refreshed = await _repository.GetJobAsync(job.Id, cancellationToken).ConfigureAwait(false);
                if (refreshed is null || refreshed.Status != ArchiveJobStatus.Running)
                {
                    return new SyncCycleResult(
                        SyncCycleOutcome.Failed,
                        job.Id,
                        completed,
                        failed,
                        ArchiveAttemptErrorCodes.StateConflict,
                        "Archive job could not transition to Running.");
                }

                completed = refreshed.CompletedObjects;
                failed = refreshed.FailedObjects;
            }
        }

        Guid volumeId;
        try
        {
            volumeId = await _volumeStore
                .EnsureRemoteVolumeAsync(_adapter.RootPath, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException)
        {
            return new SyncCycleResult(
                SyncCycleOutcome.Failed,
                job.Id,
                completed,
                failed,
                ArchiveErrorCodes.RemoteNotConfigured,
                exception.Message);
        }

        var now = _timeProvider.GetUtcNow();
        var candidates = await _jobService.SelectCandidatesAsync(now, cancellationToken).ConfigureAwait(false);
        if (candidates.Count == 0)
        {
            return await FinalizeJobAsync(job.Id, completed, failed, cancellationToken).ConfigureAwait(false);
        }

        foreach (var candidate in candidates)
        {
            var currentNow = _timeProvider.GetUtcNow();
            var window = SyncWindow.Evaluate(currentNow, archiveOptions, policy);
            if (!window.IsOpen)
            {
                await CancelJobAsync(
                    new ArchiveJobRecord(
                        job.Id,
                        ArchiveJobStatus.Running,
                        job.Window,
                        job.WindowStart,
                        job.WindowEnd,
                        job.TotalObjects,
                        completed,
                        failed,
                        job.StartedAt,
                        job.FinishedAt,
                        job.CancelledAt),
                    currentNow,
                    cancellationToken).ConfigureAwait(false);
                return new SyncCycleResult(
                    SyncCycleOutcome.Cancelled,
                    job.Id,
                    completed,
                    failed,
                    ArchiveAttemptErrorCodes.WindowEnded,
                    "Archive sync window closed; stopped before next object.");
            }

            var result = await ProcessCandidateAsync(
                job.Id,
                volumeId,
                candidate,
                archiveOptions,
                policy,
                cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case CandidateOutcome.Completed:
                    completed++;
                    break;
                case CandidateOutcome.Failed:
                    failed++;
                    break;
                case CandidateOutcome.Interrupted:
                    await CancelJobAsync(
                        new ArchiveJobRecord(
                            job.Id,
                            ArchiveJobStatus.Running,
                            job.Window,
                            job.WindowStart,
                            job.WindowEnd,
                            job.TotalObjects,
                            completed,
                            failed,
                            job.StartedAt,
                            job.FinishedAt,
                            job.CancelledAt),
                        _timeProvider.GetUtcNow(),
                        result.ErrorCode == ArchiveAttemptErrorCodes.Shutdown
                            ? CancellationToken.None
                            : cancellationToken).ConfigureAwait(false);
                    return new SyncCycleResult(
                        SyncCycleOutcome.Cancelled,
                        job.Id,
                        completed,
                        failed,
                        result.ErrorCode ?? ArchiveAttemptErrorCodes.WindowEnded,
                        result.ErrorMessage);
                default:
                    break;
            }

            await _repository
                .UpdateJobProgressAsync(job.Id, completed, failed, cancellationToken)
                .ConfigureAwait(false);
        }

        return await FinalizeJobAsync(job.Id, completed, failed, cancellationToken).ConfigureAwait(false);
    }

    private async Task<SyncCycleResult> FinalizeJobAsync(
        Guid jobId,
        int completed,
        int failed,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var finalStatus = failed > 0 && completed == 0 ? ArchiveJobStatus.Failed : ArchiveJobStatus.Completed;
        var transitioned = await _repository
            .TryTransitionJobAsync(
                jobId,
                ArchiveJobStatus.Running,
                finalStatus,
                completed,
                failed,
                startedAt: null,
                finishedAt: now,
                cancelledAt: null,
                cancellationToken)
            .ConfigureAwait(false);
        if (!transitioned)
        {
            // 任务可能已被并发取消/完成，读取最终状态返回。
            var current = await _repository.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
            return new SyncCycleResult(
                current?.Status == ArchiveJobStatus.Cancelled ? SyncCycleOutcome.Cancelled : SyncCycleOutcome.Failed,
                jobId,
                completed,
                failed,
                ArchiveAttemptErrorCodes.StateConflict,
                "Archive job state changed before finalization.");
        }

        return new SyncCycleResult(
            finalStatus == ArchiveJobStatus.Failed ? SyncCycleOutcome.Failed : SyncCycleOutcome.Completed,
            jobId,
            completed,
            failed,
            null,
            null);
    }

    private async Task CancelJobAsync(ArchiveJobRecord job, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (job.Status == ArchiveJobStatus.Pending)
        {
            await _repository
                .TryTransitionJobAsync(
                    job.Id,
                    ArchiveJobStatus.Pending,
                    ArchiveJobStatus.Cancelled,
                    job.CompletedObjects,
                    job.FailedObjects,
                    startedAt: null,
                    finishedAt: now,
                    cancelledAt: now,
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (job.Status == ArchiveJobStatus.Running)
        {
            await _repository
                .TryTransitionJobAsync(
                    job.Id,
                    ArchiveJobStatus.Running,
                    ArchiveJobStatus.Cancelled,
                    job.CompletedObjects,
                    job.FailedObjects,
                    startedAt: null,
                    finishedAt: now,
                    cancelledAt: now,
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<CandidateProcessResult> ProcessCandidateAsync(
        Guid jobId,
        Guid volumeId,
        ArchiveCandidate candidate,
        StorageArchiveOptions archiveOptions,
        StoragePolicySnapshot policy,
        CancellationToken cancellationToken)
    {
        var remotePath = RemotePathBuilder.BuildRelativePath(candidate.ObjectId, candidate.LocalCreatedAt);
        string localFullPath;
        try
        {
            localFullPath = _resolveLocalPath(candidate.LocalPath);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or InvalidOperationException)
        {
            return await FailBeforeAttemptAsync(
                volumeId,
                candidate,
                remotePath,
                ArchiveAttemptErrorCodes.LocalFileMissing,
                exception.Message,
                cancellationToken).ConfigureAwait(false);
        }

        var resume = await _repository
            .GetResumeStateAsync(candidate.ObjectId, volumeId, cancellationToken)
            .ConfigureAwait(false);
        if (resume.HasVerifiedCopy)
        {
            return new CandidateProcessResult(CandidateOutcome.Completed, null, "Already verified.");
        }

        var startOffset = 0L;
        if (resume.ResumeOffset > 0 && resume.ResumeOffset <= candidate.SizeBytes)
        {
            try
            {
                if (await _adapter.ExistsAsync(remotePath, cancellationToken).ConfigureAwait(false))
                {
                    var remoteSize = await _adapter.GetSizeAsync(remotePath, cancellationToken).ConfigureAwait(false);
                    startOffset = remoteSize == resume.ResumeOffset ? resume.ResumeOffset : 0;
                }
            }
            catch (RemoteStorageException)
            {
                startOffset = 0;
            }
        }

        var attemptCount = resume.AttemptCount + 1;
        var startedAt = _timeProvider.GetUtcNow();
        var attempt = await _repository
            .StartAttemptAsync(jobId, candidate.ObjectId, startOffset, startedAt, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var probe = await _adapter
                .ProbeAsync(candidate.SizeBytes - startOffset, cancellationToken)
                .ConfigureAwait(false);
            if (!probe.Available)
            {
                var code = probe.ErrorCode ?? ArchiveAttemptErrorCodes.RemoteProbeFailed;
                var message = probe.ErrorMessage ?? "Remote storage probe failed.";
                await FinishFailureAsync(attempt.Id, 0, startOffset, null, code, message, ct: cancellationToken)
                    .ConfigureAwait(false);
                await RecordFailureAsync(candidate, volumeId, remotePath, attemptCount, cancellationToken)
                    .ConfigureAwait(false);
                await TryWriteAlertAsync(
                    ArchiveAlertTypes.SyncFailed,
                    $"archive_sync:{candidate.ObjectId:D}",
                    $"{code}: {message}",
                    _timeProvider.GetUtcNow(),
                    cancellationToken).ConfigureAwait(false);
                await TryWriteAuditAsync(
                    ArchiveAuditActions.Failed,
                    candidate.ObjectId,
                    AuditOutcome.Failure,
                    _timeProvider.GetUtcNow(),
                    cancellationToken).ConfigureAwait(false);
                return new CandidateProcessResult(CandidateOutcome.Failed, code, message);
            }

            var transfer = await _transfer
                .TransferAsync(
                    localFullPath,
                    remotePath,
                    candidate.SizeBytes,
                    startOffset,
                    _adapter,
                    () => !SyncWindow.Evaluate(_timeProvider.GetUtcNow(), archiveOptions, policy).IsOpen,
                    cancellationToken)
                .ConfigureAwait(false);

            if (transfer.Interrupted)
            {
                var code = transfer.ErrorCode ?? ArchiveAttemptErrorCodes.WindowEnded;
                var message = transfer.ErrorMessage ?? "Archive transfer was interrupted.";
                var endedAt = _timeProvider.GetUtcNow();
                await FinishFailureAsync(
                        attempt.Id,
                        transfer.BytesTransferred,
                        transfer.ResumeOffset,
                        null,
                        code,
                        message,
                        ct: cancellationToken)
                    .ConfigureAwait(false);
                await RecordFailureAsync(candidate, volumeId, remotePath, attemptCount, cancellationToken)
                    .ConfigureAwait(false);
                await TryWriteAlertAsync(
                    ArchiveAlertTypes.SyncInterrupted,
                    $"archive_interrupt:{candidate.ObjectId:D}",
                    $"{code}: resume_offset={transfer.ResumeOffset}",
                    endedAt,
                    cancellationToken).ConfigureAwait(false);
                return new CandidateProcessResult(CandidateOutcome.Interrupted, code, message);
            }

            if (transfer.Completed)
            {
                var verifiedAt = _timeProvider.GetUtcNow();
                var completion = await _completionService
                    .CompleteAsync(
                        new ArchiveCompletionRequest(
                            candidate.ObjectId,
                            volumeId,
                            localFullPath,
                            remotePath,
                            candidate.SizeBytes,
                            candidate.Checksum,
                            attemptCount,
                            verifiedAt),
                        cancellationToken)
                    .ConfigureAwait(false);
                if (completion.Verified)
                {
                    await _repository
                        .FinishAttemptAsync(
                            attempt.Id,
                            new ArchiveAttemptFinish(
                                ArchiveAttemptResult.Success,
                                verifiedAt,
                                transfer.BytesTransferred,
                                candidate.SizeBytes,
                                completion.RemoteSha256,
                                null,
                                null),
                            cancellationToken)
                        .ConfigureAwait(false);
                    return new CandidateProcessResult(CandidateOutcome.Completed, null, null);
                }

                var code = completion.ErrorCode ?? ArchiveAttemptErrorCodes.StateConflict;
                var message = completion.ErrorMessage ?? "Archive verification failed.";
                await FinishFailureAsync(
                        attempt.Id,
                        transfer.BytesTransferred,
                        0,
                        completion.RemoteSha256,
                        code,
                        message,
                        ct: cancellationToken)
                    .ConfigureAwait(false);
                await RecordFailureAsync(candidate, volumeId, remotePath, attemptCount, cancellationToken)
                    .ConfigureAwait(false);
                await TryWriteAlertAsync(
                    ArchiveAlertTypes.SyncFailed,
                    $"archive_sync:{candidate.ObjectId:D}",
                    $"{code}: {message}",
                    verifiedAt,
                    cancellationToken).ConfigureAwait(false);
                await TryWriteAuditAsync(
                    ArchiveAuditActions.Failed,
                    candidate.ObjectId,
                    AuditOutcome.Failure,
                    verifiedAt,
                    cancellationToken).ConfigureAwait(false);
                return new CandidateProcessResult(CandidateOutcome.Failed, code, message);
            }

            var errorCode = transfer.ErrorCode ?? RemoteStorageErrorCodes.IoError;
            var errorMessage = transfer.ErrorMessage ?? "Archive transfer failed.";
            var failedAt = _timeProvider.GetUtcNow();
            await FinishFailureAsync(
                    attempt.Id,
                    transfer.BytesTransferred,
                    transfer.ResumeOffset,
                    null,
                    errorCode,
                    errorMessage,
                    ct: cancellationToken)
                .ConfigureAwait(false);
            await RecordFailureAsync(candidate, volumeId, remotePath, attemptCount, cancellationToken)
                .ConfigureAwait(false);
            await TryWriteAlertAsync(
                ArchiveAlertTypes.SyncFailed,
                $"archive_sync:{candidate.ObjectId:D}",
                $"{errorCode}: {errorMessage}",
                failedAt,
                cancellationToken).ConfigureAwait(false);
            await TryWriteAuditAsync(
                ArchiveAuditActions.Failed,
                candidate.ObjectId,
                AuditOutcome.Failure,
                failedAt,
                cancellationToken).ConfigureAwait(false);
            return new CandidateProcessResult(CandidateOutcome.Failed, errorCode, errorMessage);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var endedAt = _timeProvider.GetUtcNow();
            await FinishFailureAsync(
                    attempt.Id,
                    0,
                    0,
                    null,
                    ArchiveAttemptErrorCodes.Shutdown,
                    "Archive sync worker is shutting down.",
                    CancellationToken.None)
                .ConfigureAwait(false);
            return new CandidateProcessResult(
                CandidateOutcome.Interrupted,
                ArchiveAttemptErrorCodes.Shutdown,
                "Archive sync worker is shutting down.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or RemoteStorageException)
        {
            var code = RemoteStorageErrorClassifier.Classify(exception);
            var failedAt = _timeProvider.GetUtcNow();
            await FinishFailureAsync(
                    attempt.Id,
                    0,
                    0,
                    null,
                    code,
                    exception.Message,
                    ct: cancellationToken)
                .ConfigureAwait(false);
            await RecordFailureAsync(candidate, volumeId, remotePath, attemptCount, cancellationToken)
                .ConfigureAwait(false);
            await TryWriteAlertAsync(
                ArchiveAlertTypes.SyncFailed,
                $"archive_sync:{candidate.ObjectId:D}",
                $"{code}: {exception.Message}",
                failedAt,
                cancellationToken).ConfigureAwait(false);
            return new CandidateProcessResult(CandidateOutcome.Failed, code, exception.Message);
        }
    }

    private async Task<CandidateProcessResult> FailBeforeAttemptAsync(
        Guid volumeId,
        ArchiveCandidate candidate,
        string remotePath,
        string errorCode,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        var resume = await _repository
            .GetResumeStateAsync(candidate.ObjectId, volumeId, cancellationToken)
            .ConfigureAwait(false);
        await RecordFailureAsync(candidate, volumeId, remotePath, resume.AttemptCount + 1, cancellationToken)
            .ConfigureAwait(false);
        await TryWriteAlertAsync(
            ArchiveAlertTypes.SyncFailed,
            $"archive_sync:{candidate.ObjectId:D}",
            $"{errorCode}: {errorMessage}",
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        await TryWriteAuditAsync(
            ArchiveAuditActions.Failed,
            candidate.ObjectId,
            AuditOutcome.Failure,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        return new CandidateProcessResult(CandidateOutcome.Failed, errorCode, errorMessage);
    }

    private Task<ArchiveAttemptRecord> FinishFailureAsync(
        Guid attemptId,
        long bytesTransferred,
        long resumeOffset,
        string? checksumRemote,
        string errorCode,
        string errorMessage,
        CancellationToken ct)
        => _repository.FinishAttemptAsync(
            attemptId,
            new ArchiveAttemptFinish(
                ArchiveAttemptResult.Failure,
                _timeProvider.GetUtcNow(),
                bytesTransferred,
                resumeOffset,
                checksumRemote,
                errorCode,
                errorMessage),
            ct);

    private Task RecordFailureAsync(
        ArchiveCandidate candidate,
        Guid volumeId,
        string remotePath,
        int attemptCount,
        CancellationToken cancellationToken)
        => _repository.RecordCopyFailureAsync(
            new ArchiveCopyFailure(
                candidate.ObjectId,
                volumeId,
                remotePath,
                candidate.SizeBytes,
                candidate.Checksum,
                attemptCount),
            cancellationToken);

    private async Task TryWriteAlertAsync(
        string alertType,
        string dedupKey,
        string message,
        DateTimeOffset triggeredAt,
        CancellationToken cancellationToken)
    {
        if (_alertStore is null)
        {
            return;
        }

        await _alertStore
            .TryWriteAsync(
                new AlertEventWriteRequest(alertType, dedupKey, "warning", message, triggeredAt),
                TimeSpan.FromMinutes(5),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task TryWriteAuditAsync(
        string action,
        Guid objectId,
        AuditOutcome outcome,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        if (_auditWriter is null)
        {
            return;
        }

        await _auditWriter
            .WriteAsync(
                new AuditEntry(
                    "WORKER",
                    action,
                    $"storage_object:{objectId:D}",
                    occurredAt,
                    outcome),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private enum CandidateOutcome
    {
        Completed,
        Failed,
        Interrupted,
    }

    private sealed record CandidateProcessResult(
        CandidateOutcome Outcome,
        string? ErrorCode,
        string? ErrorMessage);
}
