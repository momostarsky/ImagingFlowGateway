using System.Security.Authentication;

namespace ImagingFlow.Gateway.Security.Tls;

/// <summary>
/// 仅允许 TLS 1.2 与 TLS 1.3 协议令牌的解析器。
/// </summary>
public static class TlsProtocolParser
{
    public static bool IsAllowed(string? value)
        => TryParse(value, out _);

    public static bool TryParse(string? value, out SslProtocols protocol)
    {
        protocol = SslProtocols.None;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var token = value.Trim();
        if (string.Equals(token, "Tls12", StringComparison.OrdinalIgnoreCase)
            || string.Equals(token, "TLS1.2", StringComparison.OrdinalIgnoreCase))
        {
            protocol = SslProtocols.Tls12;
            return true;
        }

        if (string.Equals(token, "Tls13", StringComparison.OrdinalIgnoreCase)
            || string.Equals(token, "TLS1.3", StringComparison.OrdinalIgnoreCase))
        {
            protocol = SslProtocols.Tls13;
            return true;
        }

        return false;
    }

    public static SslProtocols Combine(IEnumerable<string>? values)
    {
        var combined = SslProtocols.None;
        if (values is null)
        {
            return combined;
        }

        foreach (var value in values)
        {
            if (TryParse(value, out var protocol))
            {
                combined |= protocol;
            }
        }

        return combined;
    }
}
