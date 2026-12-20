namespace ImagingFlow.Gateway.Core.Configuration;

public static class DatabaseOptionsValidator
{
    public static IReadOnlyList<string> Validate(DatabaseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            errors.Add($"{DatabaseOptions.SectionName}:{nameof(DatabaseOptions.ConnectionString)} must not be empty.");
        }

        return errors;
    }
}
