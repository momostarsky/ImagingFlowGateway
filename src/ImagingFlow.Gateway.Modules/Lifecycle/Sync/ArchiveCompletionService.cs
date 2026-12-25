using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Lifecycle;

public sealed record ArchiveCompletionRequest(
    Guid ObjectId,
    Guid VolumeId,
    string LocalFullPath,
    string RemotePath,
    long ExpectedSize,
    string ExpectedChecksum,
    int AttemptCount,
    DateTimeOffset VerifiedAt);

public sealed record ArchiveCompletionResult(
    bool Verified,
    string? ErrorCode,
    string? ErrorMessage,
    string? RemoteSha256,
    ArchiveCommitOutcome? CommitOutcome,
    Guid? CopyId);

/// <summary>
/// 归档完成服务：仅在远端大小与 SHA-256 校验通过后提交 archive_copy=Verified 与 storage_object.archive_status。
/// </summary>
public sealed class ArchiveCompletionService
{
    private readonly IArchiveJobRepository _repository;
    private readonly IRemoteStorageAdapter _adapter;

    public ArchiveCompletionService(
        IArchiveJobRepository repository,
        IRemoteStorageAdapter adapter)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
    }

    public async Task<ArchiveCompletionResult> CompleteAsync(
        ArchiveCompletionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var verification = await RemoteIntegrityVerifier
            .VerifyAsync(
                request.LocalFullPath,
                request.RemotePath,
                request.ExpectedSize,
                request.ExpectedChecksum,
                _adapter,
                cancellationToken)
            .ConfigureAwait(false);
        if (!verification.Success)
        {
            return new ArchiveCompletionResult(
                false,
                verification.ErrorCode,
                verification.ErrorMessage,
                verification.RemoteSha256,
                null,
                null);
        }

        var commit = await _repository
            .CommitVerifiedCopyAsync(
                new ArchiveVerifiedCopy(
                    request.ObjectId,
                    request.VolumeId,
                    request.RemotePath,
                    request.ExpectedSize,
                    request.ExpectedChecksum,
                    verification.RemoteSize,
                    request.VerifiedAt,
                    request.AttemptCount),
                cancellationToken)
            .ConfigureAwait(false);
        var ok = commit.Outcome is ArchiveCommitOutcome.Committed or ArchiveCommitOutcome.AlreadyVerified;
        return new ArchiveCompletionResult(
            ok,
            ok ? null : commit.ErrorCode ?? ArchiveAttemptErrorCodes.StateConflict,
            ok ? null : commit.ErrorMessage,
            verification.RemoteSha256,
            commit.Outcome,
            commit.CopyId);
    }
}
