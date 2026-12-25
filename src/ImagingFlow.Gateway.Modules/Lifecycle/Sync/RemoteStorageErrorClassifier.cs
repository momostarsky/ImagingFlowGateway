using System.Security;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Lifecycle;

/// <summary>
/// 远端存储异常分类：统一映射为可观测错误码（路径/不可达/权限/容量/超时/IO）。
/// </summary>
public static class RemoteStorageErrorClassifier
{
    public static string Classify(Exception exception, bool timedOut = false)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (timedOut)
        {
            return RemoteStorageErrorCodes.Timeout;
        }

        return exception switch
        {
            RemoteStorageException remote => remote.ErrorCode,
            OperationCanceledException => RemoteStorageErrorCodes.Timeout,
            TimeoutException => RemoteStorageErrorCodes.Timeout,
            UnauthorizedAccessException => RemoteStorageErrorCodes.PermissionDenied,
            SecurityException => RemoteStorageErrorCodes.PermissionDenied,
            FileNotFoundException => RemoteStorageErrorCodes.NotFound,
            DirectoryNotFoundException => RemoteStorageErrorCodes.Unreachable,
            IOException => RemoteStorageErrorCodes.IoError,
            _ => RemoteStorageErrorCodes.IoError,
        };
    }

    public static RemoteStorageException ToRemoteException(Exception exception, bool timedOut = false)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is RemoteStorageException remote && !timedOut)
        {
            return remote;
        }

        var code = Classify(exception, timedOut);
        return new RemoteStorageException(code, exception.Message, exception);
    }
}
