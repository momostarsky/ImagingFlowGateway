using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Api;

public static class DiagnosticsApiContract
{
    public const string Path = "/api/v1/diagnostics/bundle";
    public const string ContentType = "application/zip";
}

public static class DiagnosticsApiErrorCodes
{
    public const string BundleBlocked = "DIAGNOSTICS_BUNDLE_BLOCKED";
    public const string Unavailable = "DIAGNOSTICS_BUNDLE_UNAVAILABLE";
}

/// <summary>
/// 诊断包阻断命中项：仅返回文件标识与类别，不回显原始敏感值。
/// </summary>
public sealed record DiagnosticsBlockedFindingResponse(string File, string Category);

public sealed record DiagnosticsBundleBlockedResponse(
    string Code,
    string Message,
    IReadOnlyList<DiagnosticsBlockedFindingResponse> Findings);

public static class DiagnosticsApiMapper
{
    public const string BlockedMessage =
        "The diagnostics bundle was blocked because sensitive content was detected.";

    public static DiagnosticsBundleBlockedResponse ToBlockedResponse(
        IReadOnlyList<DiagnosticsBlockedFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);

        var mapped = findings
            .Select(finding => new DiagnosticsBlockedFindingResponse(finding.File, finding.Category))
            .ToArray();

        return new DiagnosticsBundleBlockedResponse(
            DiagnosticsApiErrorCodes.BundleBlocked,
            BlockedMessage,
            mapped);
    }
}
