using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ImagingFlow.Gateway.Licensing;

public static class LicensingConfiguration
{
    public static IServiceCollection AddGatewayLicensing(
        this IServiceCollection services,
        LicensingOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        var errors = LicensingOptionsValidator.Validate(options);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid Licensing configuration: {string.Join(" ", errors)}");
        }

        services.TryAddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<LicenseService>();
        services.TryAddSingleton<ILicenseService>(
            provider => provider.GetRequiredService<LicenseService>());
        services.TryAddSingleton<FeatureGate>();
        services.TryAddSingleton<IFeatureGate>(
            provider => provider.GetRequiredService<FeatureGate>());
        return services;
    }
}
