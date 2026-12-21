using System.Net;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Core.Domain;

/// <summary>
/// Validates DICOM node configuration fields (AE Title, host, port, name and role).
/// </summary>
public static class NodeValidationRules
{
    public const int MaxNameLength = 200;
    public const int MaxAeTitleLength = 16;
    public const int MaxHostLength = 255;
    public const int MinPort = 1;
    public const int MaxPort = 65535;

    public static IReadOnlyList<string> Validate(DicomNodeRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);

        return ValidateFields(
            registration.Name,
            registration.AeTitle,
            registration.Host,
            registration.Port,
            registration.Role);
    }

    public static IReadOnlyList<string> Validate(DicomNodeUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);

        return ValidateFields(
            update.Name,
            update.AeTitle,
            update.Host,
            update.Port,
            update.Role);
    }

    public static IReadOnlyList<string> ValidateFields(
        string? name,
        string? aeTitle,
        string? host,
        int port,
        DicomNodeRole role)
    {
        var errors = new List<string>();

        var trimmedName = name?.Trim();
        if (string.IsNullOrEmpty(trimmedName))
        {
            errors.Add("Name must not be empty.");
        }
        else if (trimmedName.Length > MaxNameLength)
        {
            errors.Add($"Name must not exceed {MaxNameLength} characters.");
        }

        var trimmedAeTitle = aeTitle?.Trim();
        if (string.IsNullOrEmpty(trimmedAeTitle))
        {
            errors.Add("AeTitle must not be empty.");
        }
        else if (trimmedAeTitle.Length > MaxAeTitleLength)
        {
            errors.Add($"AeTitle must not exceed {MaxAeTitleLength} characters.");
        }
        else if (!IsValidAeTitle(trimmedAeTitle))
        {
            errors.Add("AeTitle contains invalid characters.");
        }

        if (port is < MinPort or > MaxPort)
        {
            errors.Add($"Port must be between {MinPort} and {MaxPort}.");
        }

        if (role is not (DicomNodeRole.Local or DicomNodeRole.Remote))
        {
            errors.Add("Role must be Local or Remote.");
        }

        var trimmedHost = host?.Trim();
        if (role == DicomNodeRole.Remote && string.IsNullOrEmpty(trimmedHost))
        {
            errors.Add("Host is required for remote nodes.");
        }
        else if (!string.IsNullOrEmpty(trimmedHost))
        {
            if (trimmedHost.Length > MaxHostLength)
            {
                errors.Add($"Host must not exceed {MaxHostLength} characters.");
            }
            else if (!IsValidHost(trimmedHost))
            {
                errors.Add("Host is not a valid hostname or IP address.");
            }
        }

        return errors;
    }

    public static bool IsValidAeTitle(string? aeTitle)
    {
        if (string.IsNullOrWhiteSpace(aeTitle))
        {
            return false;
        }

        var trimmed = aeTitle.Trim();
        if (trimmed.Length > MaxAeTitleLength)
        {
            return false;
        }

        foreach (var character in trimmed)
        {
            var isLetter = character is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
            var isDigit = character is >= '0' and <= '9';
            var isAllowedSymbol = character is ' ' or '_' or '-' or '.';

            if (!isLetter && !isDigit && !isAllowedSymbol)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var trimmed = host.Trim();
        if (trimmed.Length > MaxHostLength)
        {
            return false;
        }

        if (trimmed.Contains("://", StringComparison.Ordinal)
            || trimmed.Contains('/', StringComparison.Ordinal)
            || trimmed.Contains('\\', StringComparison.Ordinal)
            || trimmed.Any(char.IsWhiteSpace))
        {
            return false;
        }

        if (IPAddress.TryParse(trimmed, out _))
        {
            return true;
        }

        if (trimmed.StartsWith('.') || trimmed.EndsWith('.'))
        {
            return false;
        }

        var labels = trimmed.Split('.');
        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63)
            {
                return false;
            }

            if (label[0] == '-' || label[^1] == '-')
            {
                return false;
            }

            foreach (var character in label)
            {
                var isLetter = character is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
                var isDigit = character is >= '0' and <= '9';
                if (!isLetter && !isDigit && character != '-')
                {
                    return false;
                }
            }
        }

        return true;
    }
}
