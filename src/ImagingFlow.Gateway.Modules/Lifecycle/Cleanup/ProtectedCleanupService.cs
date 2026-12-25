using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Lifecycle;

public static class ProtectedCleanupReasonCodes
{
    public const string NoVerifiedCopy = "NO_VERIFIED_COPY";
    public const string CopyNotVerified = "COPY_NOT_VERIFIED";
    public const string ArchiveNotVerified = "ARCHIVE_NOT_VERIFIED";
    public const string ArchiveSizeMismatch = "ARCHIVE_SIZE_MISMATCH";
    public const string ArchiveChecksumMismatch = "ARCHIVE_CHECKSUM_MISMATCH";
    public const string ArchiveCopyMismatch = "ARCHIVE_COPY_MISMATCH";
    public const string LocalPathInvalid = "LOCAL_PATH_INVALID";
    public const string LicenseRestricted = "LICENSE_RESTRICTED";
    public const string HighRiskNotAllowed = "HIGH_RISK_NOT_ALLOWED";
    public const string VolumeLockNotHeld = "VOLUME_LOCK_NOT_HELD";
    public const string DeleteFailed = "CLEANUP_DELETE_FAILED";
    public const string DeletePermissionDenied = "CLEANUP_PERMISSION_DENIED";
    public const string DeleteIoError = "CLEANUP_IO_ERROR";
    public const string DeleteFileMissing = "CLEANUP_FILE_MISSING";
}

public enum CleanupRunOutcome
{
    Disabled,
    VolumeLockNotHeld,
    NothingToClean,
    Completed,
    PartiallyFailed,
    Failed,
    Cancelled,
}

public sealed record CleanupSkippedCandidate(
    Guid ObjectId,
    string? SopInstanceUid,
    string ReasonCode,
    string ReasonMessage);

public sealed record CleanupRunResult(
    CleanupRunOutcome Outcome,
    IReadOnlyList<CleanupJobRecord> Jobs,
    int DeletedCount,
    int FailedCount,
    int SkippedCount,
    long DeletedBytes,
    IReadOnlyList<CleanupSkippedCandidate> Skipped,
    string? ErrorCode,
    string? ErrorMessage);

/// <summary>
/// 受保护清理服务：删除前持久化任务与逐对象记录，并执行 Verified-before-Cleanup 防御性门禁。
/// 门禁包含：已验证副本/状态一致、路径穿越校验、高风险模式策略与 License 有效、卷锁与 Admission Control 一致。
/// </summary>
public sealed class ProtectedCleanupService
{
    private readonly StorageOptions _storageOptions;
    private readonly IStoragePolicyStore _policyStore;
    private readonly ICleanupExecutionStore _store;
    private readonly Func<string, string> _resolveLocalPath;
    private readonly ICleanupFileDeleter _fileDeleter;
    private readonly TimeProvider _timeProvider;
    private readonly ILicenseService? _licenseService;
    private readonly IAuditEventWriter? _auditWriter;
    private readonly IAlertEventStore? _alertStore;
    private readonly IStorageAdmissionControl? _admissionControl;

    public ProtectedCleanupService(
        StorageOptions storageOptions,
        IStoragePolicyStore policyStore,
        ICleanupExecutionStore store,
        Func<string, string> resolveLocalPath,
        ICleanupFileDeleter fileDeleter,
        TimeProvider? timeProvider = null,
        ILicenseService? licenseService = null,
        IAuditEventWriter? auditWriter = null,
        IAlertEventStore? alertStore = null,
        IStorageAdmissionControl? admissionControl = null)
    {
        _storageOptions = storageOptions ?? throw new ArgumentNullException(nameof(storageOptions));
        _policyStore = policyStore ?? throw new ArgumentNullException(nameof(policyStore));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _resolveLocalPath = resolveLocalPath ?? throw new ArgumentNullException(nameof(resolveLocalPath));
        _fileDeleter = fileDeleter ?? throw new ArgumentNullException(nameof(fileDeleter));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _licenseService = licenseService;
        _auditWriter = auditWriter;
        _alertStore = alertStore;
        _admissionControl = admissionControl;
    }

    public async Task<CleanupRunResult> RunOnceAsync(CancellationToken cancellationToken)
    {
        var policy = await _policyStore.GetOrCreateAsync(cancellationToken).ConfigureAwait(false);
        if (!policy.CleanupEnabled)
        {
            return Empty(CleanupRunOutcome.Disabled, "Cleanup is disabled by storage policy.");
        }

        if (_admissionControl is not null && !_admissionControl.IsEnabled)
        {
            return Empty(
                CleanupRunOutcome.VolumeLockNotHeld,
                ProtectedCleanupReasonCodes.VolumeLockNotHeld);
        }

        var now = _timeProvider.GetUtcNow();
        var candidates = await _store.GetCandidatesAsync(cancellationToken).ConfigureAwait(false);
        var skipped = new List<CleanupSkippedCandidate>();
        var verified = new List<PreparedCandidate>();
        var highRisk = new List<PreparedCandidate>();
        var seen = new HashSet<Guid>();

        foreach (var candidate in candidates)
        {
            if (candidate.ObjectId == Guid.Empty || !seen.Add(candidate.ObjectId))
            {
                continue;
            }

            var strictVerified = HasStrictVerifiedArchive(candidate);
            var facts = new CleanupObjectFacts(
                candidate.ObjectId,
                candidate.SopInstanceUid,
                candidate.SizeBytes,
                candidate.LocalStorageStatus,
                candidate.LocalCreatedAt,
                candidate.TransferStatuses,
                strictVerified);
            var decision = RetentionEvaluator.Evaluate(facts, policy, now);
            if (!decision.IsCandidate)
            {
                continue;
            }

            if (strictVerified)
            {
                if (decision.Kind != RetentionDecisionKind.Candidate)
                {
                    continue;
                }

                if (!TryResolveLocalPath(candidate.LocalPath, out var fullPath, out var pathError))
                {
                    await RecordSkipAsync(
                        skipped,
                        candidate,
                        ProtectedCleanupReasonCodes.LocalPathInvalid,
                        pathError,
                        now,
                        cancellationToken).ConfigureAwait(false);
                    continue;
                }

                verified.Add(new PreparedCandidate(candidate, fullPath, RetentionReasonCodes.Candidate));
                continue;
            }

            if (HasVerificationEvidence(candidate))
            {
                var reason = DetermineMismatchReason(candidate, out var message);
                await RecordSkipAsync(skipped, candidate, reason, message, now, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (decision.Kind != RetentionDecisionKind.HighRiskCandidate)
            {
                // 无归档副本且策略未允许高风险清理：由 RetentionEvaluator 保留，不作为清理候选。
                if (!policy.AllowCleanupWithoutArchive)
                {
                    continue;
                }

                await RecordSkipAsync(
                    skipped,
                    candidate,
                    ProtectedCleanupReasonCodes.HighRiskNotAllowed,
                    "High-risk cleanup is not allowed by storage policy.",
                    now,
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!policy.AllowCleanupWithoutArchive)
            {
                await RecordSkipAsync(
                    skipped,
                    candidate,
                    ProtectedCleanupReasonCodes.HighRiskNotAllowed,
                    "High-risk cleanup is not allowed by storage policy.",
                    now,
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            var licenseState = _licenseService?.GetSnapshot().State ?? LicenseState.Missing;
            if (licenseState != LicenseState.Valid)
            {
                await RecordSkipAsync(
                    skipped,
                    candidate,
                    ProtectedCleanupReasonCodes.LicenseRestricted,
                    $"High-risk cleanup requires a valid license; current state is {licenseState}.",
                    now,
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!TryResolveLocalPath(candidate.LocalPath, out var highRiskFullPath, out var highRiskPathError))
            {
                await RecordSkipAsync(
                    skipped,
                    candidate,
                    ProtectedCleanupReasonCodes.LocalPathInvalid,
                    highRiskPathError,
                    now,
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            highRisk.Add(new PreparedCandidate(candidate, highRiskFullPath, RetentionReasonCodes.HighRiskNoArchive));
        }

        var jobs = new List<CleanupJobRecord>();
        var totalDeleted = 0;
        var totalFailed = 0;
        long totalDeletedBytes = 0;
        var cancelled = false;

        foreach (var (mode, group) in new[]
                 {
                     (CleanupJobMode.VerifiedCleanup, verified),
                     (CleanupJobMode.HighRiskNoArchive, highRisk),
                 })
        {
            if (group.Count == 0)
            {
                continue;
            }

            var batch = ApplyBatchLimits(group);
            if (batch.Count == 0)
            {
                continue;
            }

            var preparedRecords = batch
                .Select(item => new CleanupPreparedRecord(
                    item.Candidate.ObjectId,
                    item.Candidate.SopInstanceUid,
                    item.Candidate.LocalPath,
                    item.Candidate.SizeBytes,
                    item.Candidate.VerifiedCopyId,
                    item.Reason))
                .ToArray();
            var jobStartedAt = _timeProvider.GetUtcNow();
            var creation = await _store
                .CreateCleanupJobAsync(
                    mode,
                    preparedRecords,
                    preparedRecords.Sum(record => record.SizeBytes),
                    jobStartedAt,
                    cancellationToken)
                .ConfigureAwait(false);
            var job = creation.Job;
            var recordIds = creation.Records.ToDictionary(record => record.ObjectId, record => record.RecordId);
            var deleted = 0;
            var failed = 0;
            long deletedBytes = 0;

            foreach (var item in batch)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                var recordId = recordIds[item.Candidate.ObjectId];
                var operationTime = _timeProvider.GetUtcNow();
                try
                {
                    await _fileDeleter.DeleteAsync(item.FullPath, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    var errorCode = ClassifyDeleteFailure(exception);
                    var message = exception.Message;
                    await _store
                        .MarkRecordFailedAsync(recordId, errorCode, message, operationTime, cancellationToken)
                        .ConfigureAwait(false);
                    failed++;
                    await TryWriteAlertAsync(
                        CleanupAlertTypes.DeleteFailed,
                        $"cleanup_delete:{item.Candidate.ObjectId:D}",
                        $"{errorCode}: {message}",
                        operationTime,
                        cancellationToken).ConfigureAwait(false);
                    await TryWriteAuditAsync(
                        ArchiveAuditActions.CleanupFailed,
                        item.Candidate.ObjectId,
                        AuditOutcome.Failure,
                        operationTime,
                        cancellationToken).ConfigureAwait(false);
                    continue;
                }

                await _store
                    .MarkRecordDeletedAsync(recordId, operationTime, cancellationToken)
                    .ConfigureAwait(false);
                await _store
                    .MarkObjectDeletedAsync(item.Candidate.ObjectId, operationTime, cancellationToken)
                    .ConfigureAwait(false);
                deleted++;
                deletedBytes += item.Candidate.SizeBytes;
                await TryWriteAuditAsync(
                    ArchiveAuditActions.CleanupDeleted,
                    item.Candidate.ObjectId,
                    AuditOutcome.Success,
                    operationTime,
                    cancellationToken).ConfigureAwait(false);
            }

            var jobStatus = cancelled
                ? CleanupJobStatus.Cancelled
                : failed > 0 ? CleanupJobStatus.Failed : CleanupJobStatus.Completed;
            var finishedAt = _timeProvider.GetUtcNow();
            await _store
                .FinalizeCleanupJobAsync(job.Id, jobStatus, deleted, failed, finishedAt, cancellationToken)
                .ConfigureAwait(false);
            jobs.Add(job with
            {
                Status = jobStatus,
                DeletedCount = deleted,
                FailedCount = failed,
                FinishedAt = finishedAt,
            });
            totalDeleted += deleted;
            totalFailed += failed;
            totalDeletedBytes += deletedBytes;

            if (cancelled)
            {
                break;
            }
        }

        var outcome = DetermineOutcome(cancelled, jobs.Count, totalDeleted, totalFailed);
        return new CleanupRunResult(
            outcome,
            jobs,
            totalDeleted,
            totalFailed,
            skipped.Count,
            totalDeletedBytes,
            skipped,
            null,
            null);
    }

    private List<PreparedCandidate> ApplyBatchLimits(List<PreparedCandidate> group)
    {
        var maxObjects = Math.Max(1, _storageOptions.CleanupMaxObjectsPerBatch);
        var maxBytes = Math.Max(1, _storageOptions.CleanupMaxBytesPerBatch);
        var batch = new List<PreparedCandidate>();
        long totalBytes = 0;
        foreach (var item in group)
        {
            if (batch.Count >= maxObjects)
            {
                break;
            }

            if (batch.Count > 0 && totalBytes + item.Candidate.SizeBytes > maxBytes)
            {
                break;
            }

            batch.Add(item);
            totalBytes += item.Candidate.SizeBytes;
        }

        return batch;
    }

    private bool TryResolveLocalPath(string? relativePath, out string fullPath, out string error)
    {
        fullPath = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            error = "Local object path is empty.";
            return false;
        }

        try
        {
            fullPath = _resolveLocalPath(relativePath);
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                error = "Resolved local path is empty.";
                return false;
            }

            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException
                or InvalidOperationException
                or NotSupportedException
                or PathTooLongException
                or IOException)
        {
            error = $"Local object path '{relativePath}' is invalid: {exception.Message}";
            return false;
        }
    }

    private async Task RecordSkipAsync(
        List<CleanupSkippedCandidate> skipped,
        CleanupExecutionCandidate candidate,
        string reasonCode,
        string reasonMessage,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        skipped.Add(new CleanupSkippedCandidate(candidate.ObjectId, candidate.SopInstanceUid, reasonCode, reasonMessage));
        await TryWriteAuditAsync(
            ArchiveAuditActions.CleanupSkipped,
            candidate.ObjectId,
            AuditOutcome.Failure,
            occurredAt,
            cancellationToken).ConfigureAwait(false);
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

    private static CleanupRunOutcome DetermineOutcome(bool cancelled, int jobCount, int deleted, int failed)
    {
        if (cancelled)
        {
            return CleanupRunOutcome.Cancelled;
        }

        if (jobCount == 0)
        {
            return CleanupRunOutcome.NothingToClean;
        }

        if (failed == 0)
        {
            return CleanupRunOutcome.Completed;
        }

        return deleted > 0 ? CleanupRunOutcome.PartiallyFailed : CleanupRunOutcome.Failed;
    }

    private static CleanupRunResult Empty(CleanupRunOutcome outcome, string message)
        => new(outcome, [], 0, 0, 0, 0, [], null, message);

    private static bool HasStrictVerifiedArchive(CleanupExecutionCandidate candidate)
        => candidate.ArchiveStatus is ArchiveStatus.Archived or ArchiveStatus.Verified
            && candidate.ArchiveVerifiedAt.HasValue
            && candidate.VerifiedCopyId.HasValue
            && candidate.CopyStatus == ArchiveCopyStatus.Verified
            && candidate.CopyVerifiedAt.HasValue
            && candidate.CopySize == candidate.SizeBytes
            && candidate.CopySize == candidate.StorageSize
            && candidate.VerifiedCopySize == candidate.SizeBytes
            && candidate.StorageSize == candidate.SizeBytes
            && !string.IsNullOrWhiteSpace(candidate.StorageChecksum)
            && string.Equals(candidate.CopyChecksum, candidate.StorageChecksum, StringComparison.OrdinalIgnoreCase);

    private static bool HasVerificationEvidence(CleanupExecutionCandidate candidate)
        => candidate.VerifiedCopyId.HasValue
            || candidate.CopyStatus == ArchiveCopyStatus.Verified
            || candidate.CopyVerifiedAt.HasValue
            || candidate.ArchiveStatus is ArchiveStatus.Archived or ArchiveStatus.Verified
            || candidate.ArchiveVerifiedAt.HasValue;

    private static string DetermineMismatchReason(CleanupExecutionCandidate candidate, out string message)
    {
        if (candidate.CopyStatus != ArchiveCopyStatus.Verified
            || !candidate.CopyVerifiedAt.HasValue
            || !candidate.VerifiedCopyId.HasValue)
        {
            message = $"Archive copy is not verified (status={candidate.CopyStatus?.ToString() ?? "none"}).";
            return ProtectedCleanupReasonCodes.CopyNotVerified;
        }

        if (candidate.ArchiveStatus is not (ArchiveStatus.Archived or ArchiveStatus.Verified)
            || !candidate.ArchiveVerifiedAt.HasValue)
        {
            message = $"Storage archive status is not verified ({candidate.ArchiveStatus}).";
            return ProtectedCleanupReasonCodes.ArchiveNotVerified;
        }

        if (candidate.CopySize != candidate.SizeBytes
            || candidate.CopySize != candidate.StorageSize
            || candidate.VerifiedCopySize != candidate.SizeBytes
            || candidate.StorageSize != candidate.SizeBytes)
        {
            message = "Archive copy size does not match local storage object size.";
            return ProtectedCleanupReasonCodes.ArchiveSizeMismatch;
        }

        if (string.IsNullOrWhiteSpace(candidate.StorageChecksum)
            || !string.Equals(candidate.CopyChecksum, candidate.StorageChecksum, StringComparison.OrdinalIgnoreCase))
        {
            message = "Archive copy checksum does not match storage object checksum.";
            return ProtectedCleanupReasonCodes.ArchiveChecksumMismatch;
        }

        message = "Archive verification state is inconsistent.";
        return ProtectedCleanupReasonCodes.ArchiveCopyMismatch;
    }

    private static string ClassifyDeleteFailure(Exception exception)
        => exception switch
        {
            FileNotFoundException => ProtectedCleanupReasonCodes.DeleteFileMissing,
            UnauthorizedAccessException => ProtectedCleanupReasonCodes.DeletePermissionDenied,
            IOException => ProtectedCleanupReasonCodes.DeleteIoError,
            _ => ProtectedCleanupReasonCodes.DeleteFailed,
        };

    private sealed record PreparedCandidate(
        CleanupExecutionCandidate Candidate,
        string FullPath,
        string Reason);
}
