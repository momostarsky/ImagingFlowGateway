using System.Globalization;
using System.Text.RegularExpressions;

namespace ImagingFlow.Gateway.Research.Deidentification;

/// <summary>AS 年龄泛化：≥90 岁统一为 090Y，<90 保留标准三位格式。</summary>
public static partial class AgeGeneralizer
{
    public const string CappedAge = "090Y";

    [GeneratedRegex("^(\\d{1,5})([DWMYdwmy])$", RegexOptions.CultureInvariant)]
    private static partial Regex AgePattern();

    public static string Generalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        var match = AgePattern().Match(trimmed);
        if (!match.Success)
        {
            return string.Empty;
        }

        var amount = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var unit = char.ToUpperInvariant(match.Groups[2].Value[0]);
        var capped = unit switch
        {
            'Y' => amount >= 90,
            'M' => amount >= 90 * 12,
            'W' => amount >= 90 * 52,
            'D' => amount >= 90 * 365,
            _ => false,
        };
        if (capped)
        {
            return CappedAge;
        }

        return $"{amount:D3}{unit}";
    }
}
