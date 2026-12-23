using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Observability;

/// <summary>
/// 评估告警条件并按冷却窗口去重写入 alert_event，同时写入 ALERT_TRIGGERED 审计事件。
/// 存储 Critical 状态直接读取 storage_protection_event，不重复写状态变化事件。
/// </summary>
public sealed partial class AlertEvaluator
{
    private readonly IDatabaseHealthProbe _databaseProbe;
    private readonly ITransferJobAlertSignalSource _transferJobSignalSource;
    private readonly IAlertEventStore _alertStore;
    private readonly IAuditEventWriter _auditWriter;
    private readonly ObservabilityOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AlertEvaluator> _logger;
    private readonly ILicenseService? _licenseService;

    public AlertEvaluator(
        IDatabaseHealthProbe databaseProbe,
        ITransferJobAlertSignalSource transferJobSignalSource,
        IAlertEventStore alertStore,
        IAuditEventWriter auditWriter,
        ObservabilityOptions options,
        ILogger<AlertEvaluator> logger,
        TimeProvider? timeProvider = null,
        ILicenseService? licenseService = null)
    {
        _databaseProbe = databaseProbe ?? throw new ArgumentNullException(nameof(databaseProbe));
        _transferJobSignalSource = transferJobSignalSource ?? throw new ArgumentNullException(nameof(transferJobSignalSource));
        _alertStore = alertStore ?? throw new ArgumentNullException(nameof(alertStore));
        _auditWriter = auditWriter ?? throw new ArgumentNullException(nameof(auditWriter));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _licenseService = licenseService;
    }

    public async Task EvaluateAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var cooldown = TimeSpan.FromSeconds(_options.AlertCooldownSeconds);

        DatabaseHealthProbeResult probe;
        try
        {
            probe = await _databaseProbe.CheckAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogEvaluationFailed(_logger, "database_probe", exception);
            probe = new DatabaseHealthProbeResult(false, false, "DATABASE_UNREACHABLE", "Database probe failed.");
        }

        if (!probe.CanConnect)
        {
            await TryRaiseAsync(
                new AlertEventWriteRequest(
                    AlertTypes.DatabaseUnavailable,
                    AlertDedupKeys.DatabaseUnavailable,
                    AlertSeverities.Critical,
                    "Database is unreachable.",
                    now),
                cooldown,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        await EvaluateDeadLetterGrowthAsync(now, cooldown, cancellationToken).ConfigureAwait(false);
        await EvaluateLicenseAsync(now, cooldown, cancellationToken).ConfigureAwait(false);
    }

    private async Task EvaluateLicenseAsync(
        DateTimeOffset now,
        TimeSpan cooldown,
        CancellationToken cancellationToken)
    {
        if (_licenseService is null)
        {
            return;
        }

        try
        {
            var snapshot = _licenseService.GetSnapshot();
            switch (snapshot.State)
            {
                case LicenseState.Invalid:
                    await TryRaiseAsync(
                        new AlertEventWriteRequest(
                            AlertTypes.LicenseInvalid,
                            AlertDedupKeys.LicenseInvalid,
                            AlertSeverities.Critical,
                            $"License is invalid ({snapshot.ReasonCode}); commercial features are disabled while core capabilities remain active.",
                            now),
                        cooldown,
                        cancellationToken).ConfigureAwait(false);
                    return;
                case LicenseState.Expired when snapshot.InGracePeriod:
                    await TryRaiseAsync(
                        new AlertEventWriteRequest(
                            AlertTypes.LicenseExpired,
                            AlertDedupKeys.LicenseExpiredGracePeriod,
                            AlertSeverities.Warning,
                            "License has expired and is in the grace period; commercial features are read-only while core capabilities remain active.",
                            now),
                        cooldown,
                        cancellationToken).ConfigureAwait(false);
                    return;
                case LicenseState.Expired:
                    await TryRaiseAsync(
                        new AlertEventWriteRequest(
                            AlertTypes.LicenseExpired,
                            AlertDedupKeys.LicenseExpiredDisabled,
                            AlertSeverities.Critical,
                            "License expired and the grace period has ended; commercial features are disabled while core capabilities remain active.",
                            now),
                        cooldown,
                        cancellationToken).ConfigureAwait(false);
                    return;
                default:
                    return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogEvaluationFailed(_logger, "license", exception);
        }
    }

    private async Task EvaluateDeadLetterGrowthAsync(
        DateTimeOffset now,
        TimeSpan cooldown,
        CancellationToken cancellationToken)
    {
        try
        {
            var since = now - TimeSpan.FromMinutes(_options.DeadLetterGrowthWindowMinutes);
            var count = await _transferJobSignalSource
                .CountDeadLettersSinceAsync(since, cancellationToken)
                .ConfigureAwait(false);
            if (count <= _options.DeadLetterGrowthThreshold)
            {
                return;
            }

            var message = $"{count} jobs entered dead-letter within {_options.DeadLetterGrowthWindowMinutes} minutes (threshold {_options.DeadLetterGrowthThreshold}).";
            await TryRaiseAsync(
                new AlertEventWriteRequest(
                    AlertTypes.DeadLetterGrowth,
                    AlertDedupKeys.DeadLetterGrowth,
                    AlertSeverities.Warning,
                    message,
                    now),
                cooldown,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogEvaluationFailed(_logger, "dead_letter_growth", exception);
        }
    }

    private async Task TryRaiseAsync(
        AlertEventWriteRequest request,
        TimeSpan cooldown,
        CancellationToken cancellationToken)
    {
        AlertEventRecord? written;
        try
        {
            written = await _alertStore.TryWriteAsync(request, cooldown, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogEvaluationFailed(_logger, request.AlertType, exception);
            return;
        }

        if (written is null)
        {
            return;
        }

        LogAlertTriggered(_logger, written.AlertType, written.Severity, written.Message);
        try
        {
            await _auditWriter.WriteAsync(
                new AuditEntry(
                    AlertAuditActions.Actor,
                    AlertAuditActions.Triggered,
                    $"alert:{written.AlertType}",
                    written.TriggeredAt,
                    AuditOutcome.Success),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogEvaluationFailed(_logger, "audit", exception);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Alert evaluation step {Step} failed; evaluation continues on the next tick.")]
    private static partial void LogEvaluationFailed(ILogger logger, string step, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Alert triggered AlertType={AlertType} Severity={Severity} Message={Message}")]
    private static partial void LogAlertTriggered(ILogger logger, string alertType, string severity, string message);
}

/// <summary>
/// 周期执行告警评估的后台服务。
/// </summary>
public sealed partial class AlertEvaluationService : BackgroundService
{
    private readonly AlertEvaluator _evaluator;
    private readonly ObservabilityOptions _options;
    private readonly ILogger<AlertEvaluationService> _logger;

    public AlertEvaluationService(
        AlertEvaluator evaluator,
        ObservabilityOptions options,
        ILogger<AlertEvaluationService> logger)
    {
        _evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.AlertEvaluationIntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await _evaluator.EvaluateAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogAlertsLoopFailed(_logger, exception);
            }
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Alert evaluation loop failed; retrying on the next tick.")]
    private static partial void LogAlertsLoopFailed(ILogger logger, Exception exception);
}
