namespace ImagingFlow.Gateway.Core.Configuration;

public static class GatewayOptionsValidator
{
    public static IReadOnlyList<string> Validate(GatewayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(options.InstanceName))
        {
            errors.Add($"{GatewayOptions.SectionName}:{nameof(GatewayOptions.InstanceName)} must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(options.EnvironmentName))
        {
            errors.Add($"{GatewayOptions.SectionName}:{nameof(GatewayOptions.EnvironmentName)} must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(options.DataRootPath))
        {
            errors.Add($"{GatewayOptions.SectionName}:{nameof(GatewayOptions.DataRootPath)} must not be empty.");
        }

        return errors;
    }
}
