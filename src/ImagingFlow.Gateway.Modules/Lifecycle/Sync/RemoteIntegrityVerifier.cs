using System.Security.Cryptography;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Lifecycle;

public sealed record ArchiveVerificationResult(
    bool Success,
    long LocalSize,
    long RemoteSize,
    string? RemoteSha256,
    string? ErrorCode,
    string? ErrorMessage);

/// <summary>
/// 远端副本完整性校验：远端大小必须等于本地对象大小，远端 SHA-256 必须等于 storage_object.checksum。
/// </summary>
public sealed class RemoteIntegrityVerifier
{
    public static async Task<ArchiveVerificationResult> VerifyAsync(
        string localFullPath,
        string remotePath,
        long expectedSize,
        string expectedSha256,
        IRemoteStorageAdapter adapter,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localFullPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        ArgumentNullException.ThrowIfNull(adapter);

        long localSize;
        try
        {
            var info = new FileInfo(localFullPath);
            if (!info.Exists)
            {
                return new ArchiveVerificationResult(
                    false,
                    0,
                    0,
                    null,
                    ArchiveAttemptErrorCodes.LocalFileMissing,
                    $"Local object file '{localFullPath}' was not found.");
            }

            localSize = info.Length;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ArchiveVerificationResult(
                false,
                0,
                0,
                null,
                ArchiveAttemptErrorCodes.LocalFileMissing,
                exception.Message);
        }

        if (localSize != expectedSize)
        {
            return new ArchiveVerificationResult(
                false,
                localSize,
                0,
                null,
                ArchiveAttemptErrorCodes.SizeMismatch,
                $"Local file size {localSize} does not match expected size {expectedSize}.");
        }

        long remoteSize;
        try
        {
            remoteSize = await adapter.GetSizeAsync(remotePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ArchiveVerificationResult(
                false,
                localSize,
                0,
                null,
                RemoteStorageErrorClassifier.Classify(exception),
                exception.Message);
        }

        if (remoteSize != localSize)
        {
            return new ArchiveVerificationResult(
                false,
                localSize,
                remoteSize,
                null,
                ArchiveAttemptErrorCodes.SizeMismatch,
                $"Remote size {remoteSize} does not match local size {localSize}.");
        }

        try
        {
            await using var stream = await adapter.ReadAsync(remotePath, 0, cancellationToken).ConfigureAwait(false);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            long totalRead = 0;
            while (true)
            {
                var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
                hasher.AppendData(buffer, 0, read);
            }

            if (totalRead != localSize)
            {
                return new ArchiveVerificationResult(
                    false,
                    localSize,
                    totalRead,
                    null,
                    ArchiveAttemptErrorCodes.SizeMismatch,
                    $"Remote bytes read {totalRead} does not match local size {localSize}.");
            }

            var actualHash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            var expectedNorm = (expectedSha256 ?? string.Empty).Trim().ToLowerInvariant();
            if (!string.Equals(actualHash, expectedNorm, StringComparison.Ordinal))
            {
                return new ArchiveVerificationResult(
                    false,
                    localSize,
                    remoteSize,
                    actualHash,
                    ArchiveAttemptErrorCodes.ChecksumMismatch,
                    $"Remote SHA-256 '{actualHash}' does not match expected '{expectedNorm}'.");
            }

            return new ArchiveVerificationResult(true, localSize, remoteSize, actualHash, null, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (RemoteStorageException exception)
        {
            return new ArchiveVerificationResult(
                false,
                localSize,
                remoteSize,
                null,
                exception.ErrorCode,
                exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ArchiveVerificationResult(
                false,
                localSize,
                remoteSize,
                null,
                ArchiveAttemptErrorCodes.RemoteReadFailed,
                exception.Message);
        }
    }
}
