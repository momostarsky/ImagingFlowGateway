using ImagingFlow.Gateway.Delivery;

namespace ImagingFlow.Gateway.WorkerHost;

/// <summary>
/// Polls pending transfer jobs and delivers stored objects to destination nodes.
/// </summary>
public sealed partial class TransferDeliveryHostedService : BackgroundService
{
    private readonly ILogger<TransferDeliveryHostedService> _logger;
    private readonly TransferDeliveryProcessor _processor;
    private readonly TransferDeliveryOptions _options;

    public TransferDeliveryHostedService(
        ILogger<TransferDeliveryHostedService> logger,
        TransferDeliveryProcessor processor,
        TransferDeliveryOptions options)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(_logger, _options.PollInterval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processed = await _processor.ProcessNextAsync(stoppingToken).ConfigureAwait(false);
                if (processed)
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogProcessingFailed(_logger, exception);
            }

            try
            {
                await Task.Delay(_options.PollInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        LogStopped(_logger);
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Transfer delivery worker started. PollInterval={PollInterval}")]
    private static partial void LogStarted(ILogger logger, TimeSpan pollInterval);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Transfer delivery iteration failed.")]
    private static partial void LogProcessingFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Transfer delivery worker stopped.")]
    private static partial void LogStopped(ILogger logger);
}
