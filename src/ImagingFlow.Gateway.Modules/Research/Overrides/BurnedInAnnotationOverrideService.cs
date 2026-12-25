using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Research.Deidentification;

namespace ImagingFlow.Gateway.Research.OverridePolicy;

/// <summary>
/// 像素烧录风险显式放行授权：仅 admin/operator 且二次确认可放行，成功/拒绝均写审计。
/// </summary>
public sealed class BurnedInAnnotationOverrideService
{
    private readonly IExportJobStore _exportJobStore;
    private readonly ResearchOptions _options;
    private readonly IAuditEventWriter _auditWriter;
    private readonly TimeProvider _timeProvider;

    public BurnedInAnnotationOverrideService(
        IExportJobStore exportJobStore,
        ResearchOptions options,
        IAuditEventWriter auditWriter,
        TimeProvider? timeProvider = null)
    {
        _exportJobStore = exportJobStore ?? throw new ArgumentNullException(nameof(exportJobStore));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _auditWriter = auditWriter ?? throw new ArgumentNullException(nameof(auditWriter));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<BurnedInOverrideResult> ApproveAsync(
        Guid jobId,
        string actor,
        string role,
        bool confirm,
        CancellationToken cancellationToken)
    {
        if (!_options.BurnedInOverrideEnabled)
        {
            await AuditDeniedAsync(actor, jobId, cancellationToken).ConfigureAwait(false);
            return BurnedInOverrideResult.Failed(
                ExportErrorCodes.BurnedInOverrideNotAllowed,
                "烧录风险显式放行未启用。");
        }

        if (!IsAuthorizedRole(role))
        {
            await AuditDeniedAsync(actor, jobId, cancellationToken).ConfigureAwait(false);
            return BurnedInOverrideResult.Failed(
                ExportErrorCodes.BurnedInOverrideNotAllowed,
                "仅 admin 或 operator 可放行烧录高风险项。");
        }

        if (!confirm)
        {
            await AuditDeniedAsync(actor, jobId, cancellationToken).ConfigureAwait(false);
            return BurnedInOverrideResult.Failed(
                ExportErrorCodes.BurnedInOverrideNotAllowed,
                "必须二次确认烧录高风险项。");
        }

        var job = await _exportJobStore.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            await AuditDeniedAsync(actor, jobId, cancellationToken).ConfigureAwait(false);
            return BurnedInOverrideResult.Failed(ExportErrorCodes.JobNotFound, "导出任务不存在。");
        }

        var items = await _exportJobStore.ListItemsAsync(jobId, cancellationToken).ConfigureAwait(false);
        var actionable = items.Any(item =>
            item.BurnedInRisk
            && (item.Status == ExportItemStatus.Blocked
                || (item.Status == ExportItemStatus.Failed
                    && item.ErrorCode == DeidentificationValidationErrorCodes.BurnedInBlocked)));
        if (!actionable)
        {
            await AuditDeniedAsync(actor, jobId, cancellationToken).ConfigureAwait(false);
            return BurnedInOverrideResult.Failed(
                ExportErrorCodes.BurnedInOverrideNotNeeded,
                "该导出任务不存在待放行的烧录高风险项。");
        }

        var grant = new BurnedInOverrideGrant(
            jobId,
            string.IsNullOrWhiteSpace(actor) ? "unknown" : actor,
            role,
            _timeProvider.GetUtcNow());
        await _exportJobStore.UpdateJobAsync(job with { BurnedInOverrideJson = grant.ToJson() }, cancellationToken)
            .ConfigureAwait(false);
        await _auditWriter.WriteAsync(
            new AuditEntry(
                grant.Actor,
                ExportAuditActions.BurnedInOverrideApproved,
                $"export_job:{jobId:D}",
                grant.ApprovedAt,
                AuditOutcome.Success),
            cancellationToken).ConfigureAwait(false);
        return BurnedInOverrideResult.Succeeded(grant);
    }

    private const string AdminRole = "admin";
    private const string OperatorRole = "operator";

    public static bool IsAuthorizedRole(string? role)
        => string.Equals(role, AdminRole, StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, OperatorRole, StringComparison.OrdinalIgnoreCase);

    private Task AuditDeniedAsync(string actor, Guid jobId, CancellationToken cancellationToken)
        => _auditWriter.WriteAsync(
            new AuditEntry(
                string.IsNullOrWhiteSpace(actor) ? "unknown" : actor,
                ExportAuditActions.BurnedInOverrideApproved,
                $"export_job:{jobId:D}",
                _timeProvider.GetUtcNow(),
                AuditOutcome.Denied),
            cancellationToken);
}
