namespace ImagingFlow.Gateway.Security.Tls;

/// <summary>
/// 校验 Security:Tls 配置的合法性。
/// </summary>
public static class TlsOptionsValidator
{
    public const int MinRotationIntervalSeconds = 1;
    public const int MaxRotationIntervalSeconds = 86400;
    public const int MaxAlertCooldownSeconds = 86400;

    public static IReadOnlyList<string> Validate(TlsOptions? options)
    {
        if (options is null)
        {
            return ["TLS options must not be null."];
        }

        if (!options.Enabled)
        {
            return [];
        }

        var errors = new List<string>();

        ValidateFile(options.CertificatePath, "CertificatePath", required: true, errors);
        if (!string.IsNullOrWhiteSpace(options.TrustedCaPath))
        {
            ValidateFile(options.TrustedCaPath, "TrustedCaPath", required: false, errors);
        }

        if (options.RequireClientCertificate
            && string.IsNullOrWhiteSpace(options.TrustedCaPath)
            && (options.AllowedThumbprints is null || options.AllowedThumbprints.Length == 0))
        {
            errors.Add("TrustedCaPath or AllowedThumbprints is required when RequireClientCertificate is enabled.");
        }

        ValidateProtocols(options.Protocols, errors);
        ValidateThumbprints(options.AllowedThumbprints, errors);

        if (options.CertificateRotationCheckIntervalSeconds is < MinRotationIntervalSeconds or > MaxRotationIntervalSeconds)
        {
            errors.Add(
                $"CertificateRotationCheckIntervalSeconds must be between {MinRotationIntervalSeconds} and {MaxRotationIntervalSeconds}.");
        }

        if (options.AlertCooldownSeconds is < 0 or > MaxAlertCooldownSeconds)
        {
            errors.Add($"AlertCooldownSeconds must be between 0 and {MaxAlertCooldownSeconds}.");
        }

        return errors;
    }

    private static void ValidateFile(string? path, string fieldName, bool required, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            if (required)
            {
                errors.Add($"{fieldName} is required when TLS is enabled.");
            }

            return;
        }

        try
        {
            var fullPath = Path.GetFullPath(path.Trim());
            if (!File.Exists(fullPath))
            {
                errors.Add($"{fieldName} file does not exist.");
            }
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errors.Add($"{fieldName} is not a valid file path.");
        }
    }

    private static void ValidateProtocols(string[]? protocols, List<string> errors)
    {
        if (protocols is null || protocols.Length == 0)
        {
            errors.Add("Protocols must include TLS 1.2 or TLS 1.3.");
            return;
        }

        foreach (var protocol in protocols)
        {
            var normalized = protocol?.Trim();
            if (!TlsProtocolParser.IsAllowed(normalized))
            {
                errors.Add("Protocols only allows Tls12 and Tls13.");
            }
        }
    }

    private static void ValidateThumbprints(string[]? thumbprints, List<string> errors)
    {
        if (thumbprints is null)
        {
            return;
        }

        foreach (var thumbprint in thumbprints)
        {
            if (!TlsThumbprint.IsValid(thumbprint))
            {
                errors.Add("AllowedThumbprints entries must be 40-character SHA-1 or 64-character SHA-256 hex strings.");
            }
        }
    }
}
