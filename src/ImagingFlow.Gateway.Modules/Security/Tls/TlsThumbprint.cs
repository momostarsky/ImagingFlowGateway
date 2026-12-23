namespace ImagingFlow.Gateway.Security.Tls;

/// <summary>
/// 证书指纹规范化与格式校验。
/// </summary>
public static class TlsThumbprint
{
    public static string Normalize(string? value)
    {
        if (value is null)
        {
            return string.Empty;
        }

        return value
            .Trim()
            .Replace(":", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();
    }

    public static bool IsValid(string? value)
    {
        var normalized = Normalize(value);
        if (normalized.Length is not (40 or 64))
        {
            return false;
        }

        foreach (var character in normalized)
        {
            if (!Uri.IsHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }
}
