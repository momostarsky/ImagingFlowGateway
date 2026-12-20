namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Validates DICOM UIDs according to PS3.5 (digits and dots, at most 64 characters,
/// no leading/trailing/consecutive dots, and no leading zeros in multi-digit components).
/// </summary>
public static class DicomUidValidator
{
    public const int MaxLength = 64;

    public static bool IsValid(string? uid)
    {
        if (string.IsNullOrEmpty(uid) || uid.Length > MaxLength)
        {
            return false;
        }

        if (uid[0] == '.' || uid[^1] == '.')
        {
            return false;
        }

        var components = uid.Split('.');
        if (components.Length == 0 || components[0] == "0")
        {
            return false;
        }

        foreach (var component in components)
        {
            if (component.Length == 0)
            {
                return false;
            }

            if (component.Length > 1 && component[0] == '0')
            {
                return false;
            }

            foreach (var character in component)
            {
                if (character is < '0' or > '9')
                {
                    return false;
                }
            }
        }

        return true;
    }

    public static void ThrowIfInvalid(string? uid, string? parameterName = null)
    {
        if (!IsValid(uid))
        {
            throw new ArgumentException($"Invalid DICOM UID: '{uid}'.", parameterName);
        }
    }
}
