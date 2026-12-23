namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>
/// 诊断包敏感内容扫描命中项，仅记录文件标识与命中类别，不回显原始敏感值。
/// </summary>
public sealed record DiagnosticsBlockedFinding(string File, string Category);

public static class DiagnosticsAuditActions
{
    public const string Resource = "diagnostics:bundle";
    public const string BundleExported = "DIAGNOSTICS_BUNDLE_EXPORTED";
    public const string BundleBlocked = "DIAGNOSTICS_BUNDLE_BLOCKED";
}
