using System.Text.RegularExpressions;

namespace ImagingFlow.Gateway.Diagnostics;

/// <summary>
/// 诊断包敏感内容扫描命中类别。
/// </summary>
public static class SensitiveCategories
{
    public const string Phi = "phi_pattern";
    public const string DicomUid = "dicom_uid";
    public const string TokenOrSecret = "token_or_secret";
    public const string PrivateKey = "private_key";
    public const string ConnectionString = "connection_string";

    public static IReadOnlyList<string> All { get; } =
    [
        Phi,
        DicomUid,
        TokenOrSecret,
        PrivateKey,
        ConnectionString,
    ];
}

internal sealed record SensitiveRegexRule(string Category, Regex Pattern);

/// <summary>
/// 诊断包导出前的 PHI、UID、令牌/秘密、私钥与连接字符串特征正则。
/// </summary>
internal static class SensitivePatterns
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    internal static IReadOnlyList<SensitiveRegexRule> RegexRules { get; } =
    [
        // DICOM PN（如 DOE^JOHN^M）与 SSN。
        new(SensitiveCategories.Phi, Compile(@"\b[A-Z][A-Za-z'\-]{0,39}\^[A-Z][A-Za-z'\-]{0,39}(?:\^[A-Za-z0-9'\-]*)*\b")),
        new(SensitiveCategories.Phi, Compile(@"\b\d{3}-\d{2}-\d{4}\b")),
        new(
            SensitiveCategories.Phi,
            Compile(
                @"(?i)\b(?:patient[ _-]?(?:name|id|identifier)|medical[ _-]?record[ _-]?number|mrn|accession[ _-]?number|date[ _-]?of[ _-]?birth|birth[ _-]?date)\b\s*[:=]\s*""?[^\s"",;}\]]+")),
        // 典型 DICOM UID 根（1.2.840.10008 标准根与 2.25 UUID 根）。
        new(SensitiveCategories.DicomUid, Compile(@"\b(?:1\.2\.840\.10008(?:\.\d+)+|2\.25\.\d{8,})\b")),
        // 网关 API 令牌、Bearer 令牌与 JWT。
        new(SensitiveCategories.TokenOrSecret, Compile(@"\bifg_[A-Z0-9]{8}_[0-9a-fA-F]{64}\b")),
        new(SensitiveCategories.TokenOrSecret, Compile(@"(?i)\bbearer\s+[A-Za-z0-9\-._~+/]+=*")),
        new(
            SensitiveCategories.TokenOrSecret,
            Compile(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{4,}\b")),
        new(
            SensitiveCategories.TokenOrSecret,
            Compile(
                @"(?i)\b(?:password|passwd|pwd|secret|api[_-]?key|access[_-]?token|refresh[_-]?token|client[_-]?secret)\b\s*[:=]\s*""?[^\s"",;}\]]+")),
        // PEM 私钥块。
        new(SensitiveCategories.PrivateKey, Compile(@"-----BEGIN [A-Z ]*PRIVATE KEY-----")),
        // ADO.NET 风格连接字符串与 postgres URI。
        new(
            SensitiveCategories.ConnectionString,
            Compile(
                @"(?i)\b(?:host|server)\s*=\s*[^;\s]+;\s*[A-Za-z][A-Za-z0-9 _-]*\s*=\s*[^;\r\n]*")),
        new(
            SensitiveCategories.ConnectionString,
            Compile(@"(?i)\bpostgres(?:ql)?://[^\s/@]+:[^\s@]+@[^\s]+")),
    ];

    internal static JsonValueKindCategory? ClassifyJsonPropertyName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var normalized = new string(
            name.Where(char.IsLetterOrDigit)
                .Select(char.ToLowerInvariant)
                .ToArray());

        return normalized switch
        {
            "patientname" or "patientid" or "patientidentifier" or "patientidentifiers"
                or "mrn" or "medicalrecordnumber" or "accessionnumber" or "birthdate"
                or "dateofbirth" or "dob" or "ssn" or "socialsecuritynumber"
                => new JsonValueKindCategory(SensitiveCategories.Phi),
            "sopinstanceuid" or "studyinstanceuid" or "seriesinstanceuid" or "dicomuid"
                => new JsonValueKindCategory(SensitiveCategories.DicomUid),
            "privatekey"
                => new JsonValueKindCategory(SensitiveCategories.PrivateKey),
            "connectionstring"
                => new JsonValueKindCategory(SensitiveCategories.ConnectionString),
            "token" or "accesstoken" or "refreshtoken" or "apikey" or "password"
                or "passwordhash" or "secret" or "clientsecret" or "bootstrapadminpasswordhash"
                or "certificatepassword" or "authorization"
                => new JsonValueKindCategory(SensitiveCategories.TokenOrSecret),
            _ => null,
        };
    }

    internal sealed record JsonValueKindCategory(string Category);

    private static Regex Compile(string pattern)
        => new(pattern, RegexOptions.CultureInvariant, MatchTimeout);
}
