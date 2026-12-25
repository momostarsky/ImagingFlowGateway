using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Research.Export;

public sealed record MappingAccessResult(
    bool Success,
    bool Forbidden,
    string? ErrorCode,
    string? ErrorMessage,
    IReadOnlyList<DeidentMappingView> Entries)
{
    public static MappingAccessResult Succeeded(IReadOnlyList<DeidentMappingView> entries)
        => new(true, false, null, null, entries);

    public static MappingAccessResult Denied()
        => new(false, true, MappingErrorCodes.MappingAccessDenied, "只有授权的映射表访问角色可读取映射表。", []);

    public static MappingAccessResult Failed(string errorCode, string errorMessage)
        => new(false, false, errorCode, errorMessage, []);
}

public sealed record ReidentifyResult(
    bool Success,
    bool Forbidden,
    string? ErrorCode,
    string? ErrorMessage,
    string? SourceValue)
{
    public static ReidentifyResult Succeeded(string sourceValue)
        => new(true, false, null, null, sourceValue);

    public static ReidentifyResult Denied(string errorCode, string errorMessage)
        => new(false, true, errorCode, errorMessage, null);

    public static ReidentifyResult NotFound()
        => new(false, false, MappingErrorCodes.ReidentifyNotFound, "未找到对应映射。", null);
}

/// <summary>映射表访问与重标识边界：独立授权、默认禁用、每次访问写审计且不记录映射值。</summary>
public sealed class MappingAccessService
{
    private readonly IMappingStore _mappingStore;
    private readonly IAuditEventWriter _auditWriter;
    private readonly ResearchOptions _options;
    private readonly TimeProvider _timeProvider;

    public MappingAccessService(
        IMappingStore mappingStore,
        IAuditEventWriter auditWriter,
        ResearchOptions options,
        TimeProvider? timeProvider = null)
    {
        _mappingStore = mappingStore ?? throw new ArgumentNullException(nameof(mappingStore));
        _auditWriter = auditWriter ?? throw new ArgumentNullException(nameof(auditWriter));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool CanAccessMappings(IReadOnlyList<string> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        return roles.Any(role => _options.MappingAccessRoles.Contains(role, StringComparer.OrdinalIgnoreCase));
    }

    public async Task<MappingAccessResult> ListAsync(
        Guid exportJobId,
        DeidentEntityType? entityType,
        string actor,
        IReadOnlyList<string> roles,
        CancellationToken cancellationToken)
    {
        if (!CanAccessMappings(roles))
        {
            await AuditAsync(actor, ExportAuditActions.DeidentificationMappingAccess, exportJobId, AuditOutcome.Denied, cancellationToken)
                .ConfigureAwait(false);
            return MappingAccessResult.Denied();
        }

        var entries = await _mappingStore.ListAsync(exportJobId, entityType, cancellationToken).ConfigureAwait(false);
        await AuditAsync(actor, ExportAuditActions.DeidentificationMappingAccess, exportJobId, AuditOutcome.Success, cancellationToken)
            .ConfigureAwait(false);
        return MappingAccessResult.Succeeded(entries);
    }

    public async Task<ReidentifyResult> ReidentifyAsync(
        Guid exportJobId,
        DeidentEntityType entityType,
        string targetValue,
        string actor,
        IReadOnlyList<string> roles,
        CancellationToken cancellationToken)
    {
        if (!_options.ReidentificationEnabled)
        {
            await AuditAsync(actor, ExportAuditActions.ReidentifyRequested, exportJobId, AuditOutcome.Denied, cancellationToken)
                .ConfigureAwait(false);
            return ReidentifyResult.Denied(MappingErrorCodes.ReidentifyDisabled, "重标识功能默认禁用。");
        }

        if (!CanAccessMappings(roles))
        {
            await AuditAsync(actor, ExportAuditActions.ReidentifyRequested, exportJobId, AuditOutcome.Denied, cancellationToken)
                .ConfigureAwait(false);
            return ReidentifyResult.Denied(MappingErrorCodes.MappingAccessDenied, "无权执行重标识。");
        }

        if (string.IsNullOrWhiteSpace(targetValue))
        {
            await AuditAsync(actor, ExportAuditActions.ReidentifyRequested, exportJobId, AuditOutcome.Failure, cancellationToken)
                .ConfigureAwait(false);
            return ReidentifyResult.NotFound();
        }

        var mapping = await _mappingStore
            .FindByTargetAsync(exportJobId, entityType, targetValue.Trim(), cancellationToken)
            .ConfigureAwait(false);
        if (mapping is null)
        {
            await AuditAsync(actor, ExportAuditActions.ReidentifyRequested, exportJobId, AuditOutcome.Failure, cancellationToken)
                .ConfigureAwait(false);
            return ReidentifyResult.NotFound();
        }

        await AuditAsync(actor, ExportAuditActions.ReidentifyRequested, exportJobId, AuditOutcome.Success, cancellationToken)
            .ConfigureAwait(false);
        return ReidentifyResult.Succeeded(mapping.SourceKey);
    }

    private Task AuditAsync(
        string actor,
        string action,
        Guid exportJobId,
        AuditOutcome outcome,
        CancellationToken cancellationToken)
        => _auditWriter.WriteAsync(
            new AuditEntry(
                string.IsNullOrWhiteSpace(actor) ? "unknown" : actor,
                action,
                $"export_job:{exportJobId:D}",
                _timeProvider.GetUtcNow(),
                outcome),
            cancellationToken);
}
