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

        return errors;
    }
}
