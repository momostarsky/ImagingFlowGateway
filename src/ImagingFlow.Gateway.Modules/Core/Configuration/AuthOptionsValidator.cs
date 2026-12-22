namespace ImagingFlow.Gateway.Core.Configuration;

public static class AuthOptionsValidator
{
    public static IReadOnlyList<string> Validate(AuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();

        if (options.SessionHours < 1 || options.SessionHours > 720)
        {
            errors.Add($"{AuthOptions.SectionName}:{nameof(AuthOptions.SessionHours)} must be between 1 and 720.");
        }

        if (string.IsNullOrWhiteSpace(options.CookieName))
        {
            errors.Add($"{AuthOptions.SectionName}:{nameof(AuthOptions.CookieName)} must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(options.KeyRingRelativePath))
        {
            errors.Add($"{AuthOptions.SectionName}:{nameof(AuthOptions.KeyRingRelativePath)} must not be empty.");
        }
        else if (Path.IsPathRooted(options.KeyRingRelativePath))
        {
            errors.Add($"{AuthOptions.SectionName}:{nameof(AuthOptions.KeyRingRelativePath)} must be a relative path.");
        }

        if (options.LockoutMaxAttempts < 1 || options.LockoutMaxAttempts > 100)
        {
            errors.Add($"{AuthOptions.SectionName}:{nameof(AuthOptions.LockoutMaxAttempts)} must be between 1 and 100.");
        }

        if (options.LockoutMinutes < 1 || options.LockoutMinutes > 1440)
        {
            errors.Add($"{AuthOptions.SectionName}:{nameof(AuthOptions.LockoutMinutes)} must be between 1 and 1440.");
        }

        var hasBootstrapUser = !string.IsNullOrWhiteSpace(options.BootstrapAdminUser);
        var hasBootstrapHash = !string.IsNullOrWhiteSpace(options.BootstrapAdminPasswordHash);
        if (hasBootstrapUser != hasBootstrapHash)
        {
            errors.Add(
                $"{AuthOptions.SectionName}:{nameof(AuthOptions.BootstrapAdminUser)} and {nameof(AuthOptions.BootstrapAdminPasswordHash)} must be configured together.");
        }

        return errors;
    }
}
