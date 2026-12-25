using System.Security;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Lifecycle;

/// <summary>
/// 挂载文件系统远端适配器：在 <see cref="RootPath"/> 下执行探测、分块写、读、删除。
/// 所有路径写前校验，拒绝绝对路径与目录穿越。
/// </summary>
public sealed class MountedFileSystemRemoteAdapter : IRemoteStorageAdapter
{
    private readonly TimeSpan? _operationTimeout;

    public MountedFileSystemRemoteAdapter(string? rootPath, TimeSpan? operationTimeout = null)
    {
        RootPath = rootPath?.Trim() ?? string.Empty;
        _operationTimeout = operationTimeout;
    }

    public string RootPath { get; }

    public async Task<RemoteStorageProbeResult> ProbeAsync(long requiredBytes, CancellationToken cancellationToken)
    {
        if (requiredBytes < 0)
        {
            requiredBytes = 0;
        }

        if (string.IsNullOrWhiteSpace(RootPath) || !Path.IsPathRooted(RootPath))
        {
            return ProbeFailure(
                RemoteStorageProbeStatus.InvalidPath,
                RemoteStorageErrorCodes.InvalidPath,
                "Remote root path is not configured or is not an absolute path.");
        }

        string rootFull;
        try
        {
            rootFull = Path.GetFullPath(RootPath);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ProbeFailure(RemoteStorageProbeStatus.InvalidPath, RemoteStorageErrorCodes.InvalidPath, exception.Message);
        }

        if (!Directory.Exists(rootFull))
        {
            return ProbeFailure(
                RemoteStorageProbeStatus.Unreachable,
                RemoteStorageErrorCodes.Unreachable,
                $"Remote root directory '{rootFull}' does not exist.");
        }

        var probePath = Path.Combine(rootFull, $".imagingflow-probe-{Guid.NewGuid():N}");
        try
        {
            await using (var stream = new FileStream(
                             probePath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             1,
                             FileOptions.Asynchronous | FileOptions.DeleteOnClose))
            {
                await stream.WriteAsync(new byte[] { 0x01 }, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (UnauthorizedAccessException exception)
        {
            return ProbeFailure(RemoteStorageProbeStatus.PermissionDenied, RemoteStorageErrorCodes.PermissionDenied, exception.Message);
        }
        catch (SecurityException exception)
        {
            return ProbeFailure(RemoteStorageProbeStatus.PermissionDenied, RemoteStorageErrorCodes.PermissionDenied, exception.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or NotSupportedException)
        {
            return ProbeFailure(RemoteStorageProbeStatus.IoError, RemoteStorageErrorCodes.IoError, exception.Message);
        }
        finally
        {
            TryDeleteQuietly(probePath);
        }

        long capacityBytes;
        long freeBytes;
        try
        {
            var drive = ResolveDrive(rootFull);
            capacityBytes = drive.TotalSize;
            freeBytes = drive.AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or SecurityException)
        {
            return ProbeFailure(RemoteStorageProbeStatus.IoError, RemoteStorageErrorCodes.IoError, exception.Message);
        }

        if (requiredBytes > freeBytes)
        {
            return new RemoteStorageProbeResult(
                false,
                RemoteStorageProbeStatus.InsufficientCapacity,
                RemoteStorageErrorCodes.CapacityInsufficient,
                $"Remote storage free space ({freeBytes} bytes) is below required capacity ({requiredBytes} bytes).",
                capacityBytes,
                freeBytes);
        }

        return new RemoteStorageProbeResult(true, RemoteStorageProbeStatus.Available, null, null, capacityBytes, freeBytes);
    }

    public Task WriteChunkAsync(
        string remotePath,
        long offset,
        ReadOnlyMemory<byte> data,
        CancellationToken cancellationToken)
    {
        if (offset < 0)
        {
            throw new RemoteStorageException(RemoteStorageErrorCodes.InvalidPath, "Offset must not be negative.");
        }

        var fullPath = ResolveOrThrow(remotePath);
        return ExecuteAsync(
            async token =>
            {
                var directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var mode = offset == 0 ? FileMode.Create : FileMode.Open;
                await using var stream = new FileStream(
                    fullPath,
                    mode,
                    FileAccess.Write,
                    FileShare.Read,
                    64 * 1024,
                    FileOptions.Asynchronous);
                if (offset > 0)
                {
                    stream.Seek(offset, SeekOrigin.Begin);
                }

                if (!data.IsEmpty)
                {
                    await stream.WriteAsync(data, token).ConfigureAwait(false);
                }

                await stream.FlushAsync(token).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
                return true;
            },
            cancellationToken);
    }

    public Task<Stream> ReadAsync(string remotePath, long offset, CancellationToken cancellationToken)
    {
        if (offset < 0)
        {
            throw new RemoteStorageException(RemoteStorageErrorCodes.InvalidPath, "Offset must not be negative.");
        }

        var fullPath = ResolveOrThrow(remotePath);
        return ExecuteAsync<Stream>(
            async token =>
            {
                var stream = new FileStream(
                    fullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    64 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (offset > 0)
                {
                    if (offset > stream.Length)
                    {
                        await stream.DisposeAsync().ConfigureAwait(false);
                        throw new RemoteStorageException(
                            RemoteStorageErrorCodes.IoError,
                            $"Offset {offset} exceeds remote file size {stream.Length}.");
                    }

                    stream.Seek(offset, SeekOrigin.Begin);
                }

                token.ThrowIfCancellationRequested();
                return stream;
            },
            cancellationToken);
    }

    public Task<long> GetSizeAsync(string remotePath, CancellationToken cancellationToken)
    {
        var fullPath = ResolveOrThrow(remotePath);
        return ExecuteAsync(
            _ =>
            {
                var info = new FileInfo(fullPath);
                if (!info.Exists)
                {
                    throw new FileNotFoundException("Remote file was not found.", fullPath);
                }

                return Task.FromResult(info.Length);
            },
            cancellationToken);
    }

    public Task<bool> ExistsAsync(string remotePath, CancellationToken cancellationToken)
    {
        var fullPath = ResolveOrThrow(remotePath);
        return ExecuteAsync(_ => Task.FromResult(File.Exists(fullPath)), cancellationToken);
    }

    public Task DeleteAsync(string remotePath, CancellationToken cancellationToken)
    {
        var fullPath = ResolveOrThrow(remotePath);
        return ExecuteAsync(
            _ =>
            {
                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }

                return Task.FromResult(true);
            },
            cancellationToken);
    }

    private string ResolveOrThrow(string remotePath)
    {
        if (string.IsNullOrWhiteSpace(RootPath) || !Path.IsPathRooted(RootPath))
        {
            throw new RemoteStorageException(
                RemoteStorageErrorCodes.InvalidPath,
                "Remote root path is not configured or is not an absolute path.");
        }

        if (!RemotePathBuilder.TryResolveUnderRoot(RootPath, remotePath, out var fullPath, out var error))
        {
            throw new RemoteStorageException(RemoteStorageErrorCodes.InvalidPath, error);
        }

        return fullPath;
    }

    private async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        using var timeoutCts = _operationTimeout.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        if (timeoutCts is not null)
        {
            timeoutCts.CancelAfter(_operationTimeout!.Value);
        }

        var token = timeoutCts?.Token ?? cancellationToken;
        try
        {
            return await action(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (
            timeoutCts is not null
            && timeoutCts.IsCancellationRequested
            && !cancellationToken.IsCancellationRequested)
        {
            throw new RemoteStorageException(RemoteStorageErrorCodes.Timeout, "Remote storage operation timed out.", exception);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (RemoteStorageException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw RemoteStorageErrorClassifier.ToRemoteException(exception);
        }
    }

    private static DriveInfo ResolveDrive(string rootFull)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        DriveInfo? best = null;
        var bestLength = -1;
        foreach (var drive in DriveInfo.GetDrives())
        {
            var root = drive.RootDirectory.FullName;
            if (!rootFull.StartsWith(root, comparison))
            {
                continue;
            }

            if (root.Length > bestLength)
            {
                best = drive;
                bestLength = root.Length;
            }
        }

        if (best is not null)
        {
            return best;
        }

        var fallback = Path.GetPathRoot(rootFull);
        if (string.IsNullOrEmpty(fallback))
        {
            throw new IOException("Unable to resolve remote storage volume.");
        }

        return new DriveInfo(fallback);
    }

    private static RemoteStorageProbeResult ProbeFailure(
        RemoteStorageProbeStatus status,
        string errorCode,
        string message)
        => new(false, status, errorCode, message, 0, 0);

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
