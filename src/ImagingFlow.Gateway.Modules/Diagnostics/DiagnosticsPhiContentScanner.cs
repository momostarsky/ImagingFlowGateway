using System.Text.RegularExpressions;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Diagnostics;

/// <summary>
/// 导出清单/报告 PHI 扫描适配器：复用诊断包敏感内容规则，但允许清单中受控的 2.25.* 匿名 UID。
/// 命中任何其他敏感模式即返回类别，由导出服务 Fail-Closed 阻断交付。
/// </summary>
public sealed partial class DiagnosticsPhiContentScanner : IPhiContentScanner
{
    [GeneratedRegex(@"\b(?:1\.2\.840\.10008(?:\.\d+)+|2\.25\.\d{8,})\b", RegexOptions.CultureInvariant)]
    private static partial Regex DicomUidPattern();

    public IReadOnlyList<string> Scan(string contentName, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentName);
        ArgumentNullException.ThrowIfNull(content);

        var findings = SensitiveDataScanner.ScanText(contentName, content);
        if (findings.Count == 0)
        {
            return [];
        }

        var uidMatches = DicomUidPattern().Matches(content);
        var containsNonAnonymousUid = false;
        foreach (Match match in uidMatches)
        {
            if (!match.Value.StartsWith("2.25.", StringComparison.Ordinal))
            {
                containsNonAnonymousUid = true;
                break;
            }
        }

        return findings
            .Where(finding => finding.Category != SensitiveCategories.DicomUid || containsNonAnonymousUid)
            .Select(finding => finding.Category)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }
}
