using System.Security.Cryptography;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Lifecycle;

public sealed record RestoreIntegrityResult(
    bool Success,
    long SizeBytes,
    string? ActualSha256,
    string? ErrorCode,
    string? ErrorMessage);

/// <summary>
/// 恢复文件完整性校验：大小与 SHA-256 必须与归档副本一致，失败不得落入本地对象路径。
/// </summary>
public sealed class RestoreIntegrityVerifier
{
    public static async Task<RestoreIntegrityResult> VerifyFileAsync(
        string filePath,
        long expectedSize,
        string expectedChecksum,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (expectedSize < 0)
        {
            return new RestoreIntegrityResult(
                false,
                0,
                null,
                ArchiveErrorCodes.RestoreIntegrityFailed,
                "Expected size must not be negative.");
        }

        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
            {
                return new RestoreIntegrityResult(
                    false,
                    0,
                    null,
                    ArchiveErrorCodes.RestoreFileMissing,
                    $"Restored file '{filePath}' was not found.");
            }

            if (info.Length != expectedSize)
            {
                return new RestoreIntegrityResult(
                    false,
                    info.Length,
                    null,
                    ArchiveErrorCodes.RestoreSizeMismatch,
                    $"Restored file size {info.Length} does not match expected size {expectedSize}.");
            }

            await using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            long total = 0;
            while (true)
            {
                var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
                hasher.AppendData(buffer, 0, read);
            }

            var actualHash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            if (total != expectedSize)
            {
                return new RestoreIntegrityResult(
                    false,
                    total,
                    actualHash,
                    ArchiveErrorCodes.RestoreSizeMismatch,
                    $"Restored bytes read {total} does not match expected size {expectedSize}.");
            }

            var expectedNormalized = (expectedChecksum ?? string.Empty).Trim().ToLowerInvariant();
            if (!string.Equals(actualHash, expectedNormalized, StringComparison.Ordinal))
            {
                return new RestoreIntegrityResult(
                    false,
                    total,
                    actualHash,
                    ArchiveErrorCodes.RestoreChecksumMismatch,
                    $"Restored SHA-256 '{actualHash}' does not match expected '{expectedNormalized}'.");
            }

            return new RestoreIntegrityResult(true, total, actualHash, null, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new RestoreIntegrityResult(
                false,
                0,
                null,
                ArchiveErrorCodes.RestoreIntegrityFailed,
                exception.Message);
        }
    }
}
