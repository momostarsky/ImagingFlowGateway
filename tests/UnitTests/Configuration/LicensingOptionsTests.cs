using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Infrastructure.Hosting;
using Microsoft.Extensions.Configuration;

namespace ImagingFlow.Gateway.UnitTests.Configuration;

public sealed class LicensingOptionsTests
{
    [Fact]
    public void Validator_Defaults_ReturnsNoErrors()
    {
        var options = new LicensingOptions();

        Assert.Empty(LicensingOptionsValidator.Validate(options));
        Assert.Equal(30, options.GracePeriodDays);
        Assert.Null(options.LicenseFilePath);
        Assert.Null(options.PublicKey);
    }

    [Fact]
    public void Validator_NullOptions_ReturnsError()
    {
        var errors = LicensingOptionsValidator.Validate(null);

        Assert.Single(errors);
        Assert.Contains("required", errors[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(365)]
    public void Validator_GracePeriodBoundaryValues_AreAccepted(int gracePeriodDays)
    {
        var options = new LicensingOptions { GracePeriodDays = gracePeriodDays };

        Assert.Empty(LicensingOptionsValidator.Validate(options));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(366)]
    public void Validator_GracePeriodOutOfRange_ReturnsError(int gracePeriodDays)
    {
        var options = new LicensingOptions { GracePeriodDays = gracePeriodDays };

        var errors = LicensingOptionsValidator.Validate(options);

        var error = Assert.Single(errors);
        Assert.Contains("Licensing:GracePeriodDays", error, StringComparison.Ordinal);
        Assert.Contains("0 and 365", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Validator_PublicKeyOverride_AcceptsValidAndRejectsInvalidEncodings()
    {
        var validKey = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
        Assert.Empty(LicensingOptionsValidator.Validate(new LicensingOptions { PublicKey = validKey }));
        Assert.Empty(LicensingOptionsValidator.Validate(new LicensingOptions { PublicKey = " " }));

        var invalidKeys = new[]
        {
            "not-base64",
            Convert.ToBase64String(new byte[31]),
            Convert.ToBase64String(new byte[33]),
            Convert.ToBase64String(Enumerable.Repeat((byte)1, 16).ToArray()),
        };
        foreach (var invalidKey in invalidKeys)
        {
            var errors = LicensingOptionsValidator.Validate(new LicensingOptions { PublicKey = invalidKey });
            var error = Assert.Single(errors);
            Assert.Contains("Licensing:PublicKey", error, StringComparison.Ordinal);
            Assert.Contains("32-byte", error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TryDecodePublicKey_HandlesBlankMalformedAndValidInputs()
    {
        Assert.False(LicensingOptionsValidator.TryDecodePublicKey(null!, out _));
        Assert.False(LicensingOptionsValidator.TryDecodePublicKey("  ", out _));
        Assert.False(LicensingOptionsValidator.TryDecodePublicKey("not-base64", out _));
        Assert.False(LicensingOptionsValidator.TryDecodePublicKey(Convert.ToBase64String(new byte[31]), out _));

        var validKey = Convert.ToBase64String(Enumerable.Repeat((byte)9, 32).ToArray());
        Assert.True(LicensingOptionsValidator.TryDecodePublicKey(validKey, out var decoded));
        Assert.Equal(32, decoded.Length);
        Assert.Equal(32, LicensingOptionsValidator.PublicKeyBytes);
    }

    [Fact]
    public void BindLicensingOptions_BindsSectionValues()
    {
        var validKey = Convert.ToBase64String(Enumerable.Repeat((byte)3, 32).ToArray());
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Licensing:LicenseFilePath"] = "/var/lib/imagingflow/license.json",
                ["Licensing:PublicKey"] = validKey,
                ["Licensing:GracePeriodDays"] = "45",
            })
            .Build();

        var options = GatewayHostConfiguration.BindLicensingOptions(configuration);

        Assert.Equal("/var/lib/imagingflow/license.json", options.LicenseFilePath);
        Assert.Equal(validKey, options.PublicKey);
        Assert.Equal(45, options.GracePeriodDays);
    }

    [Fact]
    public void BindLicensingOptions_MissingSection_ReturnsDefaults()
    {
        var configuration = new ConfigurationBuilder().Build();

        var options = GatewayHostConfiguration.BindLicensingOptions(configuration);

        Assert.Null(options.LicenseFilePath);
        Assert.Null(options.PublicKey);
        Assert.Equal(LicensingOptions.DefaultGracePeriodDays, options.GracePeriodDays);
    }

    [Fact]
    public void BindLicensingOptions_InvalidValues_ThrowReadableError()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Licensing:GracePeriodDays"] = "-5",
                ["Licensing:PublicKey"] = "bad-key",
            })
            .Build();

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.BindLicensingOptions(configuration));

        Assert.Contains("Invalid Licensing configuration", exception.Message, StringComparison.Ordinal);
        Assert.Contains("GracePeriodDays", exception.Message, StringComparison.Ordinal);
        Assert.Contains("PublicKey", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BindLicensingOptions_NullConfiguration_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => GatewayHostConfiguration.BindLicensingOptions(null!));
    }
}
