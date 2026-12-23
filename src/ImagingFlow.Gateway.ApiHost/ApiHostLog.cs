using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.ApiHost;

internal static partial class ApiHostLog
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Starting {ServiceName} (instance {InstanceName}) on {ListenUrl}")]
    public static partial void Starting(
        ILogger logger,
        string serviceName,
        string instanceName,
        string listenUrl);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "首次启动已创建引导管理员账户，请在首次登录后立即修改密码。")]
    public static partial void BootstrapAdminCreated(ILogger logger);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Metrics collection failed.")]
    public static partial void MetricsCollectionFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Diagnostics bundle export failed ({ExceptionType}).")]
    public static partial void DiagnosticsBundleFailed(ILogger logger, string exceptionType);
}
