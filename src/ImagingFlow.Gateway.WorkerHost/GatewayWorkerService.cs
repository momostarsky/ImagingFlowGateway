using ImagingFlow.Gateway.Core.Hosting;
using Microsoft.Extensions.Hosting;

namespace ImagingFlow.Gateway.WorkerHost;

public sealed partial class GatewayWorkerService : BackgroundService
{
    private readonly ILogger<GatewayWorkerService> _logger;
    private readonly GatewayHostDescriptor _descriptor;

    public GatewayWorkerService(ILogger<GatewayWorkerService> logger, GatewayHostDescriptor descriptor)
    {
        _logger = logger;
        _descriptor = descriptor;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(_logger, _descriptor.ServiceName, _descriptor.Options.InstanceName);

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected during graceful host shutdown.
        }

        LogStopped(_logger, _descriptor.ServiceName);
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Worker host started. Service={ServiceName} Instance={InstanceName}")]
    private static partial void LogStarted(ILogger logger, string serviceName, string instanceName);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Worker host stopped. Service={ServiceName}")]
    private static partial void LogStopped(ILogger logger, string serviceName);
}
