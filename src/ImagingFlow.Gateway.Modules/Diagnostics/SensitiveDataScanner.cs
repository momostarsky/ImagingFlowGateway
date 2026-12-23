using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Diagnostics;

/// <summary>
/// 诊断包敏感内容扫描器：对文本执行正则扫描与结构化 JSON 属性扫描。
/// 命中项仅返回文件标识与类别，不回显原始敏感值。
/// </summary>
public static class SensitiveDataScanner
{
    public static IReadOnlyList<DiagnosticsBlockedFinding> ScanText(string file, string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        ArgumentNullException.ThrowIfNull(text);

        var findings = new HashSet<DiagnosticsBlockedFinding>();
        foreach (var rule in SensitivePatterns.RegexRules)
        {
            try
            {
                if (rule.Pattern.IsMatch(text))
                {
                    findings.Add(new DiagnosticsBlockedFinding(file, rule.Category));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // 超时按命中处理（Fail-Closed）。
                findings.Add(new DiagnosticsBlockedFinding(file, rule.Category));
            }
        }

        ScanJsonProperties(file, text, findings);
        return Sort(findings);
    }

    public static IReadOnlyList<DiagnosticsBlockedFinding> ScanFileBytes(string file, ReadOnlyMemory<byte> content)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        var text = Encoding.UTF8.GetString(content.Span);
        return ScanText(file, text);
    }

    public static IReadOnlyList<DiagnosticsBlockedFinding> ScanFile(string file, string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        ArgumentException.ThrowIfNullOrEmpty(path);

        var bytes = File.ReadAllBytes(path);
        return ScanFileBytes(file, bytes);
    }

    public static IReadOnlyList<DiagnosticsBlockedFinding> Merge(
        IEnumerable<IReadOnlyList<DiagnosticsBlockedFinding>> findingSets)
    {
        ArgumentNullException.ThrowIfNull(findingSets);

        var merged = new HashSet<DiagnosticsBlockedFinding>();
        foreach (var set in findingSets)
        {
            if (set is null)
            {
                continue;
            }

            foreach (var finding in set)
            {
                if (finding is not null)
                {
                    merged.Add(finding);
                }
            }
        }

        return Sort(merged);
    }

    private static void ScanJsonProperties(
        string file,
        string text,
        HashSet<DiagnosticsBlockedFinding> findings)
    {
        var trimmed = text.TrimStart();
        if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            CollectJsonFindings(file, document.RootElement, findings);
        }
        catch (JsonException)
        {
            // 非合法 JSON 时仅依赖正则扫描结果。
        }
    }

    private static void CollectJsonFindings(
        string file,
        JsonElement element,
        HashSet<DiagnosticsBlockedFinding> findings)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var category = SensitivePatterns.ClassifyJsonPropertyName(property.Name);
                    if (category is not null)
                    {
                        findings.Add(new DiagnosticsBlockedFinding(file, category.Category));
                    }

                    CollectJsonFindings(file, property.Value, findings);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectJsonFindings(file, item, findings);
                }

                break;
        }
    }

    private static DiagnosticsBlockedFinding[] Sort(
        IEnumerable<DiagnosticsBlockedFinding> findings)
    {
        return findings
            .OrderBy(item => item.File, StringComparer.Ordinal)
            .ThenBy(item => item.Category, StringComparer.Ordinal)
            .ToArray();
    }
}
