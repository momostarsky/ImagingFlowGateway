using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Lifecycle;

/// <summary>
/// 归档恢复服务：按 Study/Series 读取已验证副本，下载到临时区校验大小/SHA-256 后原子 rename 到本地对象路径，
/// 再提交 storage_object 状态与 transfer_job 重建；失败保留原状态并告警/审计。
/// </summary>
public sealed class ArchiveRestoreService
{
    private readonly IRestoreCandidateSource _candidateSource;
    private readonly IRestoreCommitStore _commitStore;
    private readonly IRemoteStorageAdapter _adapter;
    private readonly RestorePathResolver _pathResolver;
    private readonly TimeProvider _timeProvider;
    private readonly Func<Guid> _jobIdFactory;

    public ArchiveRestoreService(
        IRestoreCandidateSource candidateSource,
        IRestoreCommitStore commitStore,
        IRemoteStorageAdapter adapter,
        RestorePathResolver pathResolver,
        TimeProvider? timeProvider = null,
        Func<Guid>? jobIdFactory = null)
    {
        _candidateSource = candidateSource ?? throw new ArgumentNullException(nameof(candidateSource));
        _commitStore = commitStore ?? throw new ArgumentNullException(nameof(commitStore));
        _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
        _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _jobIdFactory = jobIdFactory ?? Guid.NewGuid;
    }

    public async Task<ArchiveRestoreResult> RestoreAsync(
        string? studyInstanceUid,
        string? seriesInstanceUid,
        string actor,
        CancellationToken cancellationToken)
    {
        var hasStudy = !string.IsNullOrWhiteSpace(studyInstanceUid);
        var hasSeries = !string.IsNullOrWhiteSpace(seriesInstanceUid);
        if (!hasStudy && !hasSeries)
        {
            return Failed(ArchiveErrorCodes.InvalidRequest, "At least one of studyInstanceUid or seriesInstanceUid is required.");
        }

        string? normalizedStudy = null;
        string? normalizedSeries = null;
        if (hasStudy && !RestorePlanner.IsValidUid(studyInstanceUid, out normalizedStudy))
        {
            return Failed(ArchiveErrorCodes.InvalidRequest, "studyInstanceUid is not a valid DICOM UID.");
        }

        if (hasSeries && !RestorePlanner.IsValidUid(seriesInstanceUid, out normalizedSeries))
        {
            return Failed(ArchiveErrorCodes.InvalidRequest, "seriesInstanceUid is not a valid DICOM UID.");
        }

        if (string.IsNullOrWhiteSpace(_adapter.RootPath))
        {
            return Failed(ArchiveErrorCodes.RemoteNotConfigured, "Remote storage root path is not configured.");
        }

        var probe = await _adapter.ProbeAsync(0, cancellationToken).ConfigureAwait(false);
        if (!probe.Available)
        {
            return Failed(
                probe.ErrorCode ?? ArchiveErrorCodes.RestoreRemoteFailed,
                probe.ErrorMessage ?? "Remote storage probe failed.");
        }

        var candidates = await _candidateSource
            .GetVerifiedCandidatesAsync(normalizedStudy, normalizedSeries, cancellationToken)
            .ConfigureAwait(false);
        var selected = RestorePlanner.Select(candidates, normalizedStudy, normalizedSeries);
        if (selected.Count == 0)
        {
            return Failed(ArchiveErrorCodes.RestoreNotFound, "No verified archive copies matched the restore selection.");
        }

        var restoreJobId = _jobIdFactory();
        var normalizedActor = string.IsNullOrWhiteSpace(actor) ? "OPERATOR" : actor.Trim();
        var items = new List<ArchiveRestoreItemResult>(selected.Count);
        var restored = 0;
        var failed = 0;

        foreach (var candidate in selected)
        {
            var now = _timeProvider.GetUtcNow();
            var state = await _commitStore.GetObjectStateAsync(candidate.ObjectId, cancellationToken).ConfigureAwait(false);
            if (state is null)
            {
                failed++;
                items.Add(FailedItem(candidate, ArchiveErrorCodes.RestoreObjectMissing, "Object metadata or storage record was not found."));
                await RecordFailureAsync(
                    candidate,
                    normalizedActor,
                    ArchiveErrorCodes.RestoreObjectMissing,
                    "Object metadata or storage record was not found.",
                    now,
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (candidate.SizeBytes != state.LocalSize
                || !string.Equals(candidate.Checksum, state.Checksum, StringComparison.OrdinalIgnoreCase))
            {
                failed++;
                const string message = "Archive copy metadata does not match the local storage object metadata.";
                items.Add(FailedItem(candidate, ArchiveErrorCodes.RestoreIntegrityFailed, message));
                await RecordFailureAsync(
                    candidate,
                    normalizedActor,
                    ArchiveErrorCodes.RestoreIntegrityFailed,
                    message,
                    now,
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            string finalPath;
            try
            {
                finalPath = _pathResolver.ResolveLocalPath(state.LocalRelativePath);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException or IOException)
            {
                failed++;
                items.Add(FailedItem(candidate, ArchiveErrorCodes.RestoreLocalFailed, exception.Message));
                await RecordFailureAsync(
                    candidate,
                    normalizedActor,
                    ArchiveErrorCodes.RestoreLocalFailed,
                    exception.Message,
                    now,
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            var tempPath = _pathResolver.BuildTempPath(restoreJobId, candidate.ObjectId);
            try
            {
                await RestorePathResolver
                    .DownloadToTempAsync(_adapter, candidate.RemotePath, tempPath, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                RestorePathResolver.TryDeleteFile(tempPath);
                _pathResolver.TryCleanupJobDirectory(restoreJobId);
                throw;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                RestorePathResolver.TryDeleteFile(tempPath);
                _pathResolver.TryCleanupJobDirectory(restoreJobId);
                failed++;
                var errorCode = exception is RemoteStorageException remote
                    ? remote.ErrorCode
                    : ArchiveErrorCodes.RestoreRemoteFailed;
                var message = $"Remote download failed: {exception.Message}";
                items.Add(FailedItem(candidate, ArchiveErrorCodes.RestoreRemoteFailed, message));
                await RecordFailureAsync(
                    candidate,
                    normalizedActor,
                    errorCode,
                    message,
                    _timeProvider.GetUtcNow(),
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            var verification = await RestoreIntegrityVerifier
                .VerifyFileAsync(tempPath, candidate.SizeBytes, candidate.Checksum, cancellationToken)
                .ConfigureAwait(false);
            if (!verification.Success)
            {
                RestorePathResolver.TryDeleteFile(tempPath);
                _pathResolver.TryCleanupJobDirectory(restoreJobId);
                failed++;
                var code = verification.ErrorCode ?? ArchiveErrorCodes.RestoreIntegrityFailed;
                var message = verification.ErrorMessage ?? "Restored file failed integrity verification.";
                items.Add(FailedItem(candidate, code, message));
                await RecordFailureAsync(
                    candidate,
                    normalizedActor,
                    code,
                    message,
                    _timeProvider.GetUtcNow(),
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            try
            {
                RestorePathResolver.MoveIntoPlace(tempPath, finalPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                RestorePathResolver.TryDeleteFile(tempPath);
                _pathResolver.TryCleanupJobDirectory(restoreJobId);
                failed++;
                var message = $"Moving restored file into place failed: {exception.Message}";
                items.Add(FailedItem(candidate, ArchiveErrorCodes.RestoreLocalFailed, message));
                await RecordFailureAsync(
                    candidate,
                    normalizedActor,
                    ArchiveErrorCodes.RestoreLocalFailed,
                    message,
                    _timeProvider.GetUtcNow(),
                    cancellationToken).ConfigureAwait(false);
                continue;
            }
            finally
            {
                _pathResolver.TryCleanupJobDirectory(restoreJobId);
            }

            var commit = await _commitStore
                .CommitRestoreAsync(
                    new RestoreCommitRequest(
                        candidate.ObjectId,
                        candidate.CopyId,
                        normalizedActor,
                        _timeProvider.GetUtcNow()),
                    cancellationToken)
                .ConfigureAwait(false);
            if (commit.Outcome is RestoreCommitOutcome.Committed or RestoreCommitOutcome.AlreadyRestored)
            {
                restored++;
                items.Add(new ArchiveRestoreItemResult(
                    candidate.ObjectId,
                    candidate.SopInstanceUid,
                    true,
                    commit.Outcome == RestoreCommitOutcome.AlreadyRestored,
                    commit.CreatedJobCount,
                    null,
                    null));
                continue;
            }

            failed++;
            var commitCode = commit.ErrorCode ?? ArchiveErrorCodes.RestoreCommitFailed;
            var commitMessage = commit.ErrorMessage ?? "Restoring object state failed.";
            items.Add(FailedItem(candidate, commitCode, commitMessage));
            await RecordFailureAsync(
                candidate,
                normalizedActor,
                commitCode,
                commitMessage,
                _timeProvider.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);
        }

        var success = failed == 0 && restored > 0;
        return new ArchiveRestoreResult(
            success,
            items.Count,
            restored,
            failed,
            items,
            success ? null : failed > 0 ? ArchiveErrorCodes.RestoreFailed : null,
            success ? null : $"{failed} object(s) failed to restore.");
    }

    private async Task RecordFailureAsync(
        RestoreSourceCandidate candidate,
        string actor,
        string errorCode,
        string message,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        await _commitStore
            .WriteRestoreAuditAsync(
                candidate.ObjectId,
                actor,
                AuditOutcome.Failure,
                occurredAt,
                errorCode,
                cancellationToken)
            .ConfigureAwait(false);
        await _commitStore
            .WriteRestoreAlertAsync(
                candidate.ObjectId,
                candidate.SopInstanceUid,
                errorCode,
                message,
                occurredAt,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static ArchiveRestoreItemResult FailedItem(
        RestoreSourceCandidate candidate,
        string errorCode,
        string message)
        => new(
            candidate.ObjectId,
            candidate.SopInstanceUid,
            false,
            false,
            0,
            errorCode,
            message);

    private static ArchiveRestoreResult Failed(string errorCode, string message)
        => new(false, 0, 0, 0, [], errorCode, message);
}
