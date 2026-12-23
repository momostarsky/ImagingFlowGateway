using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Licensing;
using Microsoft.Extensions.DependencyInjection;

namespace ImagingFlow.Gateway.UnitTests.Licensing;

public sealed class LicensingConfigurationTests
{
    [Fact]
    public void AddGatewayLicensing_RegistersSingletonsAndAliases()
    {
        var services = new ServiceCollection();
        var options = new LicensingOptions { GracePeriodDays = 45 };

        var returned = services.AddGatewayLicensing(options);
        services.AddGatewayLicensing(options);

        Assert.Same(services, returned);
        using var provider = services.BuildServiceProvider();
        Assert.Same(options, provider.GetRequiredService<LicensingOptions>());
        var licenseService = provider.GetRequiredService<LicenseService>();
        Assert.Same(licenseService, provider.GetRequiredService<ILicenseService>());
        var featureGate = provider.GetRequiredService<FeatureGate>();
        Assert.Same(featureGate, provider.GetRequiredService<IFeatureGate>());
        Assert.NotNull(provider.GetRequiredService<TimeProvider>());
        Assert.Equal(LicenseState.Missing, provider.GetRequiredService<ILicenseService>().GetSnapshot().State);
        Assert.Equal(1, services.Count(descriptor => descriptor.ServiceType == typeof(ILicenseService)));
        Assert.Equal(1, services.Count(descriptor => descriptor.ServiceType == typeof(IFeatureGate)));
    }

    [Fact]
    public void AddGatewayLicensing_InvalidOptions_ThrowsReadableError()
    {
        var services = new ServiceCollection();
        var options = new LicensingOptions
        {
            GracePeriodDays = LicensingOptions.MaxGracePeriodDays + 1,
            PublicKey = "not-base64",
        };

        var exception = Assert.Throws<InvalidOperationException>(
            () => services.AddGatewayLicensing(options));

        Assert.Contains("Invalid Licensing configuration", exception.Message, StringComparison.Ordinal);
        Assert.Contains("GracePeriodDays", exception.Message, StringComparison.Ordinal);
        Assert.Contains("PublicKey", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddGatewayLicensing_NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(
            () => LicensingConfiguration.AddGatewayLicensing(null!, new LicensingOptions()));
        Assert.Throws<ArgumentNullException>(
            () => new ServiceCollection().AddGatewayLicensing(null!));
    }
}
