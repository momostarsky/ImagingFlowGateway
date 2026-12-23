using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Diagnostics;

/// <summary>
/// 脱敏日志摘要结果：仅包含时间窗、计数、层级与错误码统计，不含原始日志消息。
/// RawFindings 仅在原始日志文件命中敏感模式时返回文件匿名标识与类别。
/// </summary>
public sealed record LogSummaryResult(
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd,
    int SourceFileCount,
    int TotalEntries,
    IReadOnlyDictionary<string, int> Levels,
    IReadOnlyDictionary<string, int> ErrorCodes,
    IReadOnlyList<DiagnosticsBlockedFinding> RawFindings);

/// <summary>
/// 汇总日志目录下的日志文件，仅输出错误码、计数与时间窗；原始日志仍经过敏感扫描。
/// </summary>
public static class LogSummaryExporter
{
    // 原始日志文本扫描直接复用 SensitiveDataScanner 静态入口。
    private static readonly TimeSpan DefaultWindow = TimeSpan.FromHours(24);
    private static readonly string[] KnownLevels =
    [
        "critical",
        "debug",
        "error",
        "info",
        "trace",
        "unknown",
        "warn",
    ];

    private static readonly Regex LevelRegex = new(
        @"(?i)\b(trace|debug|info(?:rmation)?|warn(?:ing)?|error|crit(?:ical)?|fatal)\b",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex ErrorCodeLabelRegex = new(
        @"(?i)\b(?:errorcode|error_code|code)\s*[:=]\s*([A-Z][A-Z0-9_]{2,63})\b",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex ErrorCodeFormatRegex = new(
        @"^[A-Z][A-Z0-9_]{2,63}$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(250));

    public static LogSummaryResult Export(
        string logsDirectory,
        DateTimeOffset windowEnd,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(logsDirectory);

        var windowStart = windowEnd - DefaultWindow;
        var levels = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var level in KnownLevels)
        {
            levels[level] = 0;
        }

        var errorCodes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var findings = new HashSet<DiagnosticsBlockedFinding>();
        var sourceFileCount = 0;
        var totalEntries = 0;

        if (Directory.Exists(logsDirectory))
        {
            var files = Directory
                .EnumerateFiles(logsDirectory, "*.log", SearchOption.TopDirectoryOnly)
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                .ToArray();

            for (var index = 0; index < files.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string text;
                try
                {
                    text = File.ReadAllText(files[index]);
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                sourceFileCount++;

                // 使用匿名文件标识，不暴露真实日志文件名或路径。
                var anonymousFile = string.Create(
                    CultureInfo.InvariantCulture,
                    $"logs/log-{index + 1:D3}.log");
                foreach (var finding in SensitiveDataScanner.ScanText(anonymousFile, text))
                {
                    findings.Add(finding);
                }

                foreach (var rawLine in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var line = rawLine.Trim();
                    if (line.Length == 0)
                    {
                        continue;
                    }

                    var parsed = ParseLine(line);
                    if (parsed.Timestamp is { } timestamp
                        && (timestamp < windowStart || timestamp > windowEnd))
                    {
                        continue;
                    }

                    totalEntries++;
                    levels[parsed.Level]++;
                    if (parsed.ErrorCode is not null)
                    {
                        errorCodes.TryGetValue(parsed.ErrorCode, out var count);
                        errorCodes[parsed.ErrorCode] = count + 1;
                    }
                }
            }
        }

        var sortedFindings = findings
            .OrderBy(item => item.File, StringComparer.Ordinal)
            .ThenBy(item => item.Category, StringComparer.Ordinal)
            .ToArray();

        return new LogSummaryResult(
            windowStart,
            windowEnd,
            sourceFileCount,
            totalEntries,
            levels,
            errorCodes,
            sortedFindings);
    }

    private sealed record ParsedLineEntry(string Level, string? ErrorCode, DateTimeOffset? Timestamp);

    private static ParsedLineEntry ParseLine(string line)
    {
        if (line.StartsWith('{'))
        {
            try
            {
                using var document = JsonDocument.Parse(line);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var root = document.RootElement;
                    var level = NormalizeLevel(GetFirstString(root, "level", "logLevel", "severity"));
                    var jsonErrorCode = NormalizeErrorCode(GetFirstString(root, "errorCode", "error_code", "code"));
                    return new ParsedLineEntry(level, jsonErrorCode, TryGetTimestamp(root));
                }
            }
            catch (JsonException)
            {
                // 非合法 JSON 行回退文本解析。
            }
        }

        string? levelToken = null;
        try
        {
            var levelMatch = LevelRegex.Match(line);
            if (levelMatch.Success)
            {
                levelToken = levelMatch.Groups[1].Value;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            levelToken = null;
        }

        string? errorCode = null;
        try
        {
            var errorMatch = ErrorCodeLabelRegex.Match(line);
            if (errorMatch.Success)
            {
                errorCode = NormalizeErrorCode(errorMatch.Groups[1].Value);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            errorCode = null;
        }

        return new ParsedLineEntry(NormalizeLevel(levelToken), errorCode, null);
    }

    private static string? GetFirstString(JsonElement root, params string[] names)
    {
        foreach (var property in root.EnumerateObject())
        {
            foreach (var name in names)
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.String)
                {
                    return property.Value.GetString();
                }
            }
        }

        return null;
    }

    private static DateTimeOffset? TryGetTimestamp(JsonElement root)
    {
        var text = GetFirstString(root, "timestamp", "time", "@t");
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var timestamp)
            ? timestamp
            : null;
    }

    private static string NormalizeLevel(string? raw)
    {
        return raw?.Trim().ToLowerInvariant() switch
        {
            "trace" => "trace",
            "debug" => "debug",
            "info" or "information" => "info",
            "warn" or "warning" => "warn",
            "error" => "error",
            "critical" or "crit" or "fatal" => "critical",
            _ => "unknown",
        };
    }

    private static string? NormalizeErrorCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        try
        {
            return ErrorCodeFormatRegex.IsMatch(trimmed) ? trimmed : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }
}
