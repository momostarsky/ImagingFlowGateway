using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Security.Tls;

/// <summary>
/// 将 TLS 事件写入审计与告警存储，日志仅包含结构化元数据，不包含私钥或完整证书内容。
/// </summary>
public sealed partial class TlsEventReporter : ITlsEventReporter
{
    private const string Actor = "system";
    private const string UnknownResource = "unknown";

    private readonly IAuditEventWriter _auditWriter;
    private readonly IAlertEventStore _alertStore;
    private readonly TlsOptions _options;
    private readonly ILogger<TlsEventReporter> _logger;
    private readonly TimeProvider _timeProvider;

    public TlsEventReporter(
        IAuditEventWriter auditWriter,
        IAlertEventStore alertStore,
        TlsOptions options,
        ILogger<TlsEventReporter> logger,
        TimeProvider? timeProvider = null)
    {
        _auditWriter = auditWriter ?? throw new ArgumentNullException(nameof(auditWriter));
        _alertStore = alertStore ?? throw new ArgumentNullException(nameof(alertStore));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task ReportHandshakeFailureAsync(
        string stage,
        string? remoteAddress,
        string failureCode,
        string failureMessage,
        CancellationToken cancellationToken = default)
        => WriteAsync(
            "TLS_HANDSHAKE_FAILED",
            remoteAddress,
            AuditOutcome.Failure,
            AlertTypes.TlsHandshakeFailed,
            AlertSeverities.Warning,
            $"TLS handshake failed at stage '{stage}' with code '{failureCode}': {failureMessage}",
            cancellationToken);

    public Task ReportCertificateRejectedAsync(
        TlsPeerRole peerRole,
        string? remoteAddress,
        string failureCode,
        string failureMessage,
        CancellationToken cancellationToken = default)
        => WriteAsync(
            "TLS_CERTIFICATE_REJECTED",
            remoteAddress,
            AuditOutcome.Denied,
            AlertTypes.TlsCertificateRejected,
            AlertSeverities.Warning,
            $"TLS {peerRole} certificate rejected with code '{failureCode}': {failureMessage}",
            cancellationToken);

    public Task ReportWhitelistMatchedAsync(
        TlsPeerRole peerRole,
        string? remoteAddress,
        CancellationToken cancellationToken = default)
        => WriteAsync(
            "TLS_CERTIFICATE_WHITELISTED",
            remoteAddress,
            AuditOutcome.Success,
            AlertTypes.TlsWhitelistMatched,
            AlertSeverities.Warning,
            $"TLS {peerRole} certificate matched the controlled whitelist.",
            cancellationToken);

    public Task ReportRotationSucceededAsync(
        string subject,
        DateTimeOffset notAfter,
        CancellationToken cancellationToken = default)
        => WriteAsync(
            "TLS_CERTIFICATE_ROTATED",
            subject,
            AuditOutcome.Success,
            alertType: null,
            severity: null,
            message: null,
            cancellationToken);

    public Task ReportRotationFailedAsync(
        string failureCode,
        string failureMessage,
        CancellationToken cancellationToken = default)
        => WriteAsync(
            "TLS_CERTIFICATE_ROTATION_FAILED",
            "security:tls",
            AuditOutcome.Failure,
            AlertTypes.TlsCertificateRotationFailed,
            AlertSeverities.Critical,
            $"TLS certificate rotation failed with code '{failureCode}': {failureMessage}",
            cancellationToken);

    private async Task WriteAsync(
        string action,
        string? resource,
        AuditOutcome outcome,
        string? alertType,
        string? severity,
        string? message,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var normalizedResource = string.IsNullOrWhiteSpace(resource) ? UnknownResource : resource;
        try
        {
            await _auditWriter.WriteAsync(
                new AuditEntry(Actor, action, normalizedResource, now, outcome),
                cancellationToken).ConfigureAwait(false);

            if (alertType is not null && severity is not null && message is not null)
            {
                await _alertStore.TryWriteAsync(
                    new AlertEventWriteRequest(alertType, alertType, severity, message, now),
                    TimeSpan.FromSeconds(_options.AlertCooldownSeconds),
                    cancellationToken).ConfigureAwait(false);
            }

            LogSecurityEvent(_logger, action, normalizedResource, outcome, alertType);
        }
        catch (Exception exception)
        {
            LogPersistFailed(_logger, exception, action, normalizedResource);
        }
    }

    [LoggerMessage(
        EventId = 5401,
        Level = LogLevel.Information,
        Message = "TLS security event {Action} resource={Resource} outcome={Outcome} alertType={AlertType}.")]
    private static partial void LogSecurityEvent(
        ILogger logger,
        string action,
        string resource,
        AuditOutcome outcome,
        string? alertType);

    [LoggerMessage(
        EventId = 5402,
        Level = LogLevel.Warning,
        Message = "Failed to persist TLS security event {Action} for resource {Resource}.")]
    private static partial void LogPersistFailed(
        ILogger logger,
        Exception exception,
        string action,
        string resource);
}
