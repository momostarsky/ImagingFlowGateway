namespace ImagingFlow.Gateway.Core.Configuration;

public static class LicensingOptionsValidator
{
    public const int PublicKeyBytes = 32;

    public static IReadOnlyList<string> Validate(LicensingOptions? options)
    {
        var errors = new List<string>();
        if (options is null)
        {
            errors.Add("Licensing options are required.");
            return errors;
        }

        if (options.GracePeriodDays is < 0 or > LicensingOptions.MaxGracePeriodDays)
        {
            errors.Add(
                $"Licensing:GracePeriodDays must be between 0 and {LicensingOptions.MaxGracePeriodDays}.");
        }

        if (!string.IsNullOrWhiteSpace(options.PublicKey) && !TryDecodePublicKey(options.PublicKey, out _))
        {
            errors.Add(
                $"Licensing:PublicKey must be a Base64-encoded {PublicKeyBytes}-byte Ed25519 public key.");
        }

        return errors;
    }

    public static bool TryDecodePublicKey(string value, out byte[] publicKey)
    {
        publicKey = [];
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            var decoded = Convert.FromBase64String(value);
            if (decoded.Length != PublicKeyBytes)
            {
                return false;
            }

            publicKey = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
