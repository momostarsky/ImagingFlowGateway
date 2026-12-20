using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Hosting;
using ImagingFlow.Gateway.Infrastructure.Hosting;
using Microsoft.Extensions.Configuration;

namespace ImagingFlow.Gateway.UnitTests.Configuration;

public sealed class GatewayHostConfigurationTests
{
    [Fact]
    public void GatewayOptionsValidator_ReturnsNoErrors_ForDefaults()
    {
        var errors = GatewayOptionsValidator.Validate(new GatewayOptions());

        Assert.Empty(errors);
    }

    [Fact]
    public void GatewayOptionsValidator_ReturnsAllErrors_ForBlankValues()
    {
        var options = new GatewayOptions
        {
            InstanceName = " ",
            EnvironmentName = string.Empty,
            DataRootPath = "\t",
        };

        var errors = GatewayOptionsValidator.Validate(options);

        Assert.Equal(3, errors.Count);
        Assert.Contains(errors, error => error.Contains("InstanceName", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("EnvironmentName", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("DataRootPath", StringComparison.Ordinal));
    }

    [Fact]
    public void GatewayOptionsValidator_ThrowsForNullOptions()
    {
        Assert.Throws<ArgumentNullException>(() => GatewayOptionsValidator.Validate(null!));
    }

    [Fact]
    public void BindGatewayOptions_UsesDefaults_WhenSectionMissing()
    {
        var configuration = BuildConfiguration();

        var options = GatewayHostConfiguration.BindGatewayOptions(configuration);

        Assert.Equal("ImagingFlow Gateway", options.InstanceName);
        Assert.Equal("Production", options.EnvironmentName);
        Assert.Equal("./data", options.DataRootPath);
    }

    [Fact]
    public void BindGatewayOptions_BindsConfiguredValues()
    {
        var configuration = BuildConfiguration(
            ("Gateway:InstanceName", "site-a-gateway"),
            ("Gateway:EnvironmentName", "Staging"),
            ("Gateway:DataRootPath", "/var/lib/imagingflow"));

        var options = GatewayHostConfiguration.BindGatewayOptions(configuration);

        Assert.Equal("site-a-gateway", options.InstanceName);
        Assert.Equal("Staging", options.EnvironmentName);
        Assert.Equal("/var/lib/imagingflow", options.DataRootPath);
    }

    [Fact]
    public void BindGatewayOptions_Throws_WhenConfigurationInvalid()
    {
        var configuration = BuildConfiguration(
            ("Gateway:InstanceName", " "),
            ("Gateway:DataRootPath", string.Empty));

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.BindGatewayOptions(configuration));

        Assert.Contains("Gateway:InstanceName", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Gateway:DataRootPath", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BindGatewayOptions_ThrowsForNullConfiguration()
    {
        Assert.Throws<ArgumentNullException>(
            () => GatewayHostConfiguration.BindGatewayOptions(null!));
    }

    [Theory]
    [InlineData("http://127.0.0.1:5080")]
    [InlineData("https://gateway.example.test")]
    public void CreateHostDescriptor_Api_UsesConfiguredListenUrl(string listenUrl)
    {
        var configuration = BuildConfiguration(("Api:ListenUrl", listenUrl));

        var descriptor = GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Api, configuration);

        Assert.Equal(GatewayHostRole.Api, descriptor.Role);
        Assert.Equal("ImagingFlow Gateway API", descriptor.ServiceName);
        Assert.Equal(new Uri(listenUrl), descriptor.ListenUrl);
    }

    [Fact]
    public void CreateHostDescriptor_Api_UsesDefaultListenUrl_WhenMissing()
    {
        var configuration = BuildConfiguration();

        var descriptor = GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Api, configuration);

        Assert.Equal(new Uri(GatewayHostConfiguration.DefaultApiListenUrl), descriptor.ListenUrl);
    }

    [Theory]
    [InlineData("ftp://gateway.example.test")]
    [InlineData("not-a-url")]
    [InlineData("/relative/path")]
    public void CreateHostDescriptor_Api_RejectsInvalidListenUrl(string listenUrl)
    {
        var configuration = BuildConfiguration(("Api:ListenUrl", listenUrl));

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Api, configuration));

        Assert.Contains("Api:ListenUrl", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateHostDescriptor_Worker_ReturnsWorkerDescriptor_WithoutListenUrl()
    {
        var configuration = BuildConfiguration(
            ("Gateway:InstanceName", "worker-a"),
            ("Api:ListenUrl", "not-used-for-worker"));

        var descriptor = GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Worker, configuration);

        Assert.Equal(GatewayHostRole.Worker, descriptor.Role);
        Assert.Equal("ImagingFlow Gateway Worker", descriptor.ServiceName);
        Assert.Equal("worker-a", descriptor.Options.InstanceName);
        Assert.Null(descriptor.ListenUrl);
    }

    [Fact]
    public void CreateHostDescriptor_RejectsUnknownRole()
    {
        var configuration = BuildConfiguration();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => GatewayHostConfiguration.CreateHostDescriptor((GatewayHostRole)999, configuration));
    }

    private static IConfiguration BuildConfiguration(params (string Key, string Value)[] values)
    {
        var pairs = values.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value));
        return new ConfigurationBuilder()
            .AddInMemoryCollection(pairs)
            .Build();
    }
}
