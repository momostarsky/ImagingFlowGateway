namespace ImagingFlow.Gateway.Core.Configuration;

public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    public string? BootstrapAdminUser { get; set; }

    public string? BootstrapAdminPasswordHash { get; set; }

    public int SessionHours { get; set; } = 8;

    public string CookieName { get; set; } = "imagingflow.session";

    public string KeyRingRelativePath { get; set; } = "keys";

    public int LockoutMaxAttempts { get; set; } = 5;

    public int LockoutMinutes { get; set; } = 15;
}
