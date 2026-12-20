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
}
