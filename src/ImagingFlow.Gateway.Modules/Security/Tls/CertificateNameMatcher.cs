using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace ImagingFlow.Gateway.Security.Tls;

/// <summary>
/// 校验对端证书 SAN（DNS/IP）与目标主机名是否匹配。
/// </summary>
public static class CertificateNameMatcher
{
    public static bool Matches(X509Certificate2 certificate, string? targetName)
    {
        if (certificate is null || string.IsNullOrWhiteSpace(targetName))
        {
            return false;
        }

        var target = targetName.Trim();
        var isIp = IPAddress.TryParse(target, out var targetIp);
        var alternativeName = certificate.Extensions
            .OfType<X509SubjectAlternativeNameExtension>()
            .FirstOrDefault();

        if (alternativeName is not null)
        {
            return isIp
                ? MatchesIp(alternativeName, targetIp!)
                : alternativeName.EnumerateDnsNames().Any(pattern => MatchesDnsPattern(pattern, target));
        }

        if (isIp)
        {
            return false;
        }

        var commonName = certificate.GetNameInfo(X509NameType.SimpleName, false);
        return MatchesDnsPattern(commonName, target);
    }

    private static bool MatchesIp(X509SubjectAlternativeNameExtension extension, IPAddress targetIp)
    {
        foreach (var address in extension.EnumerateIPAddresses())
        {
            if (address.Equals(targetIp))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesDnsPattern(string? pattern, string host)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }

        var normalizedPattern = pattern.Trim().TrimEnd('.');
        var normalizedHost = host.Trim().TrimEnd('.');
        if (!normalizedPattern.StartsWith("*.", StringComparison.Ordinal))
        {
            return string.Equals(normalizedPattern, normalizedHost, StringComparison.OrdinalIgnoreCase);
        }

        var suffix = normalizedPattern[1..];
        if (!normalizedHost.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var prefixLength = normalizedHost.Length - suffix.Length;
        return prefixLength > 0 && !normalizedHost[..prefixLength].Contains('.');
    }
}
