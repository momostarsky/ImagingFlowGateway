using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Delivery;
using ImagingFlow.Gateway.Jobs;

namespace ImagingFlow.Gateway.WorkerHost;

/// <summary>
/// Runs multiple delivery worker loops with atomic leasing, periodic lease renewal, and expired lease reclamation.
/// </summary>
public sealed partial class QueueSchedulerHostedService : BackgroundService
{
    private readonly ILogger<QueueSchedulerHostedService> _logger;
    private readonly QueueScheduler _scheduler;
    private readonly TransferDeliveryProcessor _processor;

    public QueueSchedulerHostedService(
        ILogger<QueueSchedulerHostedService> logger,
        QueueScheduler scheduler,
        TransferDeliveryProcessor processor)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var instanceId = QueueWorkerIdentity.CreateInstanceId();
        LogSchedulerStarted(
            _logger,
            instanceId,
            _scheduler.WorkerCount,
            _scheduler.LeaseDuration,
            _scheduler.LeaseRenewInterval);

        await ReclaimOnceAsync(stoppingToken).ConfigureAwait(false);

        using var reclaimCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var reclaimTask = RunReclaimLoopAsync(reclaimCts.Token);

        var workers = new Task[_scheduler.WorkerCount];
        for (var index = 0; index < workers.Length; index++)
        {
            var workerId = QueueWorkerIdentity.CreateWorkerId(instanceId, index);
            workers[index] = RunWorkerLoopAsync(workerId, stoppingToken);
        }

        try
        {
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        finally
        {
            await reclaimCts.CancelAsync().ConfigureAwait(false);
            try
            {
                await reclaimTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Reclaim loop cancellation is expected during graceful shutdown.
            }

            LogSchedulerStopped(_logger);
        }
    }

    private async Task RunReclaimLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_scheduler.LeaseRenewInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            await ReclaimOnceAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ReclaimOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            var reclaimed = await _scheduler.ReclaimExpiredAsync(cancellationToken).ConfigureAwait(false);
            if (reclaimed.Count > 0)
            {
                LogReclaimed(_logger, reclaimed.Count);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogReclaimFailed(_logger, exception);
        }
    }

    private async Task RunWorkerLoopAsync(string workerId, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var lease = await _scheduler.TryClaimNextAsync(workerId, stoppingToken).ConfigureAwait(false);
                if (lease is not null)
                {
                    await ProcessLeaseAsync(lease, stoppingToken).ConfigureAwait(false);
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogWorkerIterationFailed(_logger, workerId, exception);
            }

            try
            {
                await Task.Delay(_scheduler.PollInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task ProcessLeaseAsync(JobLeaseClaim lease, CancellationToken stoppingToken)
    {
        using var leaseLostCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var heartbeatTask = RunHeartbeatAsync(lease, leaseLostCts, stoppingToken);
        try
        {
            await _processor.ProcessClaimedAsync(lease.Job, leaseLostCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (leaseLostCts.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
        {
            LogLeaseLost(_logger, lease.Job.JobId, lease.LeaseOwner);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown cancels in-flight processing.
        }
        finally
        {
            leaseLostCts.Cancel();
            try
            {
                await heartbeatTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Heartbeat cancellation is expected when processing completes.
            }
        }
    }

    private async Task RunHeartbeatAsync(
        JobLeaseClaim lease,
        CancellationTokenSource leaseLostCts,
        CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_scheduler.LeaseRenewInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            bool renewed;
            try
            {
                renewed = await _scheduler
                    .TryRenewAsync(lease.Job.JobId, lease.LeaseOwner, stoppingToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                LogLeaseRenewFailed(_logger, lease.Job.JobId, lease.LeaseOwner, exception);
                continue;
            }

            if (!renewed)
            {
                LogLeaseLost(_logger, lease.Job.JobId, lease.LeaseOwner);
                await leaseLostCts.CancelAsync().ConfigureAwait(false);
                return;
            }

            LogLeaseRenewed(_logger, lease.Job.JobId, lease.LeaseOwner);
        }
    }

    [LoggerMessage(
        EventId = 3201,
        Level = LogLevel.Information,
        Message = "Queue scheduler started. InstanceId={InstanceId} WorkerCount={WorkerCount} LeaseDuration={LeaseDuration} LeaseRenewInterval={LeaseRenewInterval}")]
    private static partial void LogSchedulerStarted(
        ILogger logger,
        string instanceId,
        int workerCount,
        TimeSpan leaseDuration,
        TimeSpan leaseRenewInterval);

    [LoggerMessage(
        EventId = 3202,
        Level = LogLevel.Information,
        Message = "Queue scheduler reclaimed {ReclaimedCount} expired job lease(s).")]
    private static partial void LogReclaimed(ILogger logger, int reclaimedCount);

    [LoggerMessage(
        EventId = 3203,
        Level = LogLevel.Error,
        Message = "Queue scheduler reclaim scan failed.")]
    private static partial void LogReclaimFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 3204,
        Level = LogLevel.Error,
        Message = "Queue worker iteration failed. WorkerId={WorkerId}")]
    private static partial void LogWorkerIterationFailed(ILogger logger, string workerId, Exception exception);

    [LoggerMessage(
        EventId = 3205,
        Level = LogLevel.Debug,
        Message = "Queue worker renewed job lease. JobId={JobId} LeaseOwner={LeaseOwner}")]
    private static partial void LogLeaseRenewed(ILogger logger, Guid jobId, string leaseOwner);

    [LoggerMessage(
        EventId = 3206,
        Level = LogLevel.Warning,
        Message = "Queue worker lost job lease. JobId={JobId} LeaseOwner={LeaseOwner}")]
    private static partial void LogLeaseLost(ILogger logger, Guid jobId, string leaseOwner);

    [LoggerMessage(
        EventId = 3207,
        Level = LogLevel.Warning,
        Message = "Queue worker lease renewal failed. JobId={JobId} LeaseOwner={LeaseOwner}")]
    private static partial void LogLeaseRenewFailed(ILogger logger, Guid jobId, string leaseOwner, Exception exception);

    [LoggerMessage(
        EventId = 3208,
        Level = LogLevel.Information,
        Message = "Queue scheduler stopped.")]
    private static partial void LogSchedulerStopped(ILogger logger);
}
