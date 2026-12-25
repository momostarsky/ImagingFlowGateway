using System.Buffers;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Lifecycle;

public sealed record ChunkedTransferResult(
    bool Completed,
    bool Interrupted,
    long ResumeOffset,
    long BytesTransferred,
    string? ErrorCode,
    string? ErrorMessage);

/// <summary>
/// 分块传输器：从本地文件指定偏移读取并按 chunk 写入远端；每个 chunk 写完后检查停止信号，
/// 支持窗口结束/关机后安全中断并保留续传偏移。
/// </summary>
public sealed class ChunkedTransfer
{
    private readonly int _chunkSizeBytes;

    public ChunkedTransfer(int chunkSizeBytes)
    {
        if (chunkSizeBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSizeBytes), "Chunk size must be greater than zero.");
        }

        _chunkSizeBytes = chunkSizeBytes;
    }

    public async Task<ChunkedTransferResult> TransferAsync(
        string localFullPath,
        string remotePath,
        long expectedTotalSize,
        long startOffset,
        IRemoteStorageAdapter adapter,
        Func<bool>? stopAfterChunk,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localFullPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        ArgumentNullException.ThrowIfNull(adapter);

        if (startOffset < 0 || expectedTotalSize < 0 || startOffset > expectedTotalSize)
        {
            return new ChunkedTransferResult(
                false,
                false,
                0,
                0,
                ArchiveAttemptErrorCodes.ResumeOffsetInvalid,
                $"Start offset {startOffset} is invalid for size {expectedTotalSize}.");
        }

        FileInfo info;
        try
        {
            info = new FileInfo(localFullPath);
            if (!info.Exists)
            {
                return new ChunkedTransferResult(
                    false,
                    false,
                    startOffset,
                    0,
                    ArchiveAttemptErrorCodes.LocalFileMissing,
                    $"Local object file '{localFullPath}' was not found.");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ChunkedTransferResult(
                false,
                false,
                startOffset,
                0,
                ArchiveAttemptErrorCodes.LocalFileMissing,
                exception.Message);
        }

        if (info.Length != expectedTotalSize)
        {
            return new ChunkedTransferResult(
                false,
                false,
                startOffset,
                0,
                ArchiveAttemptErrorCodes.LocalFileSizeMismatch,
                $"Local file size {info.Length} does not match expected size {expectedTotalSize}.");
        }

        if (startOffset == expectedTotalSize)
        {
            return new ChunkedTransferResult(true, false, startOffset, 0, null, null);
        }

        var buffer = ArrayPool<byte>.Shared.Rent(_chunkSizeBytes);
        try
        {
            await using var stream = new FileStream(
                localFullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            stream.Seek(startOffset, SeekOrigin.Begin);
            var offset = startOffset;

            while (offset < expectedTotalSize)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return new ChunkedTransferResult(
                        false,
                        true,
                        offset,
                        offset - startOffset,
                        ArchiveAttemptErrorCodes.Shutdown,
                        "Transfer interrupted by shutdown request.");
                }

                var toRead = (int)Math.Min(_chunkSizeBytes, expectedTotalSize - offset);
                var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return new ChunkedTransferResult(
                        false,
                        false,
                        offset,
                        offset - startOffset,
                        ArchiveAttemptErrorCodes.LocalFileSizeMismatch,
                        "Local file ended before reaching expected size.");
                }

                try
                {
                    await adapter
                        .WriteChunkAsync(remotePath, offset, buffer.AsMemory(0, read), cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return new ChunkedTransferResult(
                        false,
                        true,
                        offset,
                        offset - startOffset,
                        ArchiveAttemptErrorCodes.Shutdown,
                        "Transfer interrupted while writing chunk.");
                }
                catch (RemoteStorageException exception)
                {
                    return new ChunkedTransferResult(
                        false,
                        false,
                        offset,
                        offset - startOffset,
                        exception.ErrorCode,
                        exception.Message);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return new ChunkedTransferResult(
                        false,
                        false,
                        offset,
                        offset - startOffset,
                        RemoteStorageErrorClassifier.Classify(exception),
                        exception.Message);
                }

                offset += read;
                if (stopAfterChunk is not null && stopAfterChunk())
                {
                    return new ChunkedTransferResult(
                        false,
                        true,
                        offset,
                        offset - startOffset,
                        null,
                        "Transfer interrupted after chunk boundary.");
                }
            }

            return new ChunkedTransferResult(true, false, offset, offset - startOffset, null, null);
        }
        catch (OperationCanceledException)
        {
            return new ChunkedTransferResult(
                false,
                true,
                startOffset,
                0,
                ArchiveAttemptErrorCodes.Shutdown,
                "Transfer interrupted by shutdown request.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ChunkedTransferResult(
                false,
                false,
                startOffset,
                0,
                RemoteStorageErrorClassifier.Classify(exception),
                exception.Message);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
