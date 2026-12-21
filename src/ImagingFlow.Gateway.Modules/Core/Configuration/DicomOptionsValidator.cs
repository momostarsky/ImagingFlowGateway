using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Configuration;

public static class DicomOptionsValidator
{
    public const int MaxAeTitleLength = 16;

    public static IReadOnlyList<string> Validate(DicomOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(options.ListenIpAddress))
        {
            errors.Add("Dicom:ListenIpAddress must not be empty.");
        }

        if (options.ListenPort is < 1 or > 65535)
        {
            errors.Add("Dicom:ListenPort must be between 1 and 65535.");
        }

        if (string.IsNullOrWhiteSpace(options.AeTitle))
        {
            errors.Add("Dicom:AeTitle must not be empty.");
        }
        else if (options.AeTitle.Length > MaxAeTitleLength)
        {
            errors.Add($"Dicom:AeTitle must not exceed {MaxAeTitleLength} characters.");
        }

        if (options.MaxObjectSizeBytes <= 0)
        {
            errors.Add("Dicom:MaxObjectSizeBytes must be greater than zero.");
        }

        if (options.MaxClientsAllowed <= 0)
        {
            errors.Add("Dicom:MaxClientsAllowed must be greater than zero.");
        }

        if (options.MaxConcurrentStores <= 0)
        {
            errors.Add("Dicom:MaxConcurrentStores must be greater than zero.");
        }

        if (options.DeliveryPollIntervalSeconds <= 0)
        {
            errors.Add("Dicom:DeliveryPollIntervalSeconds must be greater than zero.");
        }

        if (options.DeliveryMaxAttempts <= 0)
        {
            errors.Add("Dicom:DeliveryMaxAttempts must be greater than zero.");
        }

        if (options.DeliveryRequestTimeoutSeconds <= 0)
        {
            errors.Add("Dicom:DeliveryRequestTimeoutSeconds must be greater than zero.");
        }

        ValidateCompatibility(options.Compatibility, errors);

        return errors;
    }

    private static void ValidateCompatibility(DicomCompatibilityOptions? compatibility, List<string> errors)
    {
        if (compatibility is null)
        {
            errors.Add("Dicom:Compatibility must not be null.");
            return;
        }

        var allowedCallers = compatibility.AllowedCallingAeTitles ?? [];
        var allowedTransferSyntaxes = compatibility.AllowedTransferSyntaxUids ?? [];

        if (compatibility.PermissiveParsingEnabled && allowedCallers.Count == 0)
        {
            errors.Add("Dicom:Compatibility:AllowedCallingAeTitles must contain at least one Calling AE Title when permissive parsing is enabled.");
        }

        foreach (var caller in allowedCallers)
        {
            if (string.IsNullOrWhiteSpace(caller))
            {
                errors.Add("Dicom:Compatibility:AllowedCallingAeTitles must not contain empty entries.");
                continue;
            }

            if (caller.Trim().Length > MaxAeTitleLength)
            {
                errors.Add($"Dicom:Compatibility:AllowedCallingAeTitles entries must not exceed {MaxAeTitleLength} characters.");
            }
        }

        foreach (var transferSyntaxUid in allowedTransferSyntaxes)
        {
            if (!DicomUidRules.IsValid(transferSyntaxUid))
            {
                errors.Add($"Dicom:Compatibility:AllowedTransferSyntaxUids contains an invalid UID: '{transferSyntaxUid}'.");
            }
        }
    }
}
