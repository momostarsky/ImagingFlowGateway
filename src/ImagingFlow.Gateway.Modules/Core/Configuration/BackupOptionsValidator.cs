namespace ImagingFlow.Gateway.Core.Configuration;

/// <summary>
/// 校验 <see cref="BackupOptions"/> 的取值范围。
/// </summary>
public static class BackupOptionsValidator
{
    public const int MaxProcessTimeoutSeconds = 3600;

    public static IReadOnlyList<string> Validate(BackupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(options.BackupRootPath))
        {
            errors.Add($"{BackupOptions.SectionName}:{nameof(BackupOptions.BackupRootPath)} must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(options.PgDumpExecutablePath))
        {
            errors.Add($"{BackupOptions.SectionName}:{nameof(BackupOptions.PgDumpExecutablePath)} must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(options.PgRestoreExecutablePath))
        {
            errors.Add($"{BackupOptions.SectionName}:{nameof(BackupOptions.PgRestoreExecutablePath)} must not be empty.");
        }

        if (options.ProcessTimeoutSeconds is < 1 or > MaxProcessTimeoutSeconds)
        {
            errors.Add(
                $"{BackupOptions.SectionName}:{nameof(BackupOptions.ProcessTimeoutSeconds)} must be between 1 and {MaxProcessTimeoutSeconds}.");
        }

        return errors;
    }
}
