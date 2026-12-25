namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>
/// 远端存储适配器错误码。
/// </summary>
public static class RemoteStorageErrorCodes
{
    public const string InvalidPath = "REMOTE_PATH_INVALID";
    public const string Unreachable = "REMOTE_STORAGE_UNREACHABLE";
    public const string PermissionDenied = "REMOTE_PERMISSION_DENIED";
    public const string CapacityInsufficient = "REMOTE_CAPACITY_INSUFFICIENT";
    public const string IoError = "REMOTE_IO_ERROR";
    public const string Timeout = "REMOTE_TIMEOUT";
    public const string NotFound = "REMOTE_FILE_NOT_FOUND";
}

public enum RemoteStorageProbeStatus
{
    Available,
    InvalidPath,
    Unreachable,
    PermissionDenied,
    InsufficientCapacity,
    IoError,
}

public sealed record RemoteStorageProbeResult(
    bool Available,
    RemoteStorageProbeStatus Status,
    string? ErrorCode,
    string? ErrorMessage,
    long CapacityBytes,
    long FreeBytes);

/// <summary>
/// 远端存储操作失败（携带可分类错误码）。
/// </summary>
public sealed class RemoteStorageException : IOException
{
    public RemoteStorageException(string errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

/// <summary>
/// 挂载文件系统远端存储适配器：分块写入、读取、大小/存在检查、删除与探测。
/// </summary>
public interface IRemoteStorageAdapter
{
    string RootPath { get; }

    Task<RemoteStorageProbeResult> ProbeAsync(long requiredBytes, CancellationToken cancellationToken);

    Task WriteChunkAsync(string remotePath, long offset, ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    Task<Stream> ReadAsync(string remotePath, long offset, CancellationToken cancellationToken);

    Task<long> GetSizeAsync(string remotePath, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(string remotePath, CancellationToken cancellationToken);

    Task DeleteAsync(string remotePath, CancellationToken cancellationToken);
}
