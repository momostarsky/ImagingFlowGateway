using ImagingFlow.Gateway.Core.Hosting;
using ImagingFlow.Gateway.Infrastructure.Hosting;
using Microsoft.Extensions.Configuration;

namespace ImagingFlow.Gateway.UnitTests.Configuration;

public sealed class EnvironmentConfigurationTests
{
    private static readonly string[] EnvironmentKeys =
    [
        "Gateway__InstanceName",
        "Gateway__EnvironmentName",
        "Gateway__DataRootPath",
        "Api__ListenUrl",
        "Database__ConnectionString",
        "Dicom__ListenIpAddress",
        "Dicom__ListenPort",
        "Dicom__AeTitle",
        "Dicom__MaxObjectSizeBytes",
        "Dicom__MaxClientsAllowed",
        "Dicom__MaxConcurrentStores",
        "Dicom__DeliveryPollIntervalSeconds",
        "Dicom__DeliveryMaxAttempts",
        "Dicom__DeliveryRequestTimeoutSeconds",
        "Dicom__Compatibility__PermissiveParsingEnabled",
        "Dicom__Compatibility__AllowedCallingAeTitles__0",
        "Dicom__Compatibility__AllowedTransferSyntaxUids__0",
        "Delivery__WorkerCount",
        "Delivery__LeaseDurationSeconds",
        "Delivery__LeaseRenewSeconds",
        "Delivery__BaseRetryDelaySeconds",
        "Delivery__MaxRetryDelaySeconds",
        "Delivery__RetryJitterRatio",
    ];

    [Fact]
    public void EnvironmentVariables_BindGatewayApiAndDatabaseOptions()
    {
        using var scope = new EnvironmentScope(
            ("Gateway__InstanceName", "docker-gateway"),
            ("Gateway__EnvironmentName", "Development"),
            ("Gateway__DataRootPath", "/var/lib/imagingflow"),
            ("Api__ListenUrl", "http://0.0.0.0:5080"),
            ("Database__ConnectionString", "Host=postgres;Port=5432;Database=imagingflow_gateway;Username=imagingflow;Password=secret"));

        var configuration = BuildEnvironmentConfiguration();

        var descriptor = GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Api, configuration);
        var databaseOptions = GatewayHostConfiguration.BindDatabaseOptions(configuration);

        Assert.Equal("docker-gateway", descriptor.Options.InstanceName);
        Assert.Equal("Development", descriptor.Options.EnvironmentName);
        Assert.Equal("/var/lib/imagingflow", descriptor.Options.DataRootPath);
        Assert.Equal(new Uri("http://0.0.0.0:5080"), descriptor.ListenUrl);
        Assert.Equal(
            "Host=postgres;Port=5432;Database=imagingflow_gateway;Username=imagingflow;Password=secret",
            databaseOptions.ConnectionString);
    }

    [Fact]
    public void EnvironmentVariables_WorkerDescriptor_IgnoresApiListenUrl()
    {
        using var scope = new EnvironmentScope(
            ("Gateway__InstanceName", "docker-worker"),
            ("Api__ListenUrl", "not-a-url"));

        var configuration = BuildEnvironmentConfiguration();

        var descriptor = GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Worker, configuration);

        Assert.Equal(GatewayHostRole.Worker, descriptor.Role);
        Assert.Equal("docker-worker", descriptor.Options.InstanceName);
        Assert.Null(descriptor.ListenUrl);
    }

    [Fact]
    public void EnvironmentVariables_InvalidGatewayInstanceName_Throws()
    {
        using var scope = new EnvironmentScope(("Gateway__InstanceName", " "));

        var configuration = BuildEnvironmentConfiguration();

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Api, configuration));

        Assert.Contains("Gateway:InstanceName", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnvironmentVariables_InvalidApiListenUrl_Throws()
    {
        using var scope = new EnvironmentScope(("Api__ListenUrl", "ftp://gateway.example.test"));

        var configuration = BuildEnvironmentConfiguration();

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Api, configuration));

        Assert.Contains("Api:ListenUrl", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnvironmentVariables_BlankDatabaseConnectionString_Throws()
    {
        using var scope = new EnvironmentScope(("Database__ConnectionString", " "));

        var configuration = BuildEnvironmentConfiguration();

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.BindDatabaseOptions(configuration));

        Assert.Contains("Database:ConnectionString", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnvironmentVariables_BindDicomOptions()
    {
        using var scope = new EnvironmentScope(
            ("Dicom__ListenIpAddress", "127.0.0.1"),
            ("Dicom__ListenPort", "11113"),
            ("Dicom__AeTitle", "SITE_A"),
            ("Dicom__MaxObjectSizeBytes", "1048576"),
            ("Dicom__MaxClientsAllowed", "4"),
            ("Dicom__MaxConcurrentStores", "2"),
            ("Dicom__DeliveryPollIntervalSeconds", "1"),
            ("Dicom__DeliveryMaxAttempts", "3"),
            ("Dicom__DeliveryRequestTimeoutSeconds", "10"),
            ("Dicom__Compatibility__PermissiveParsingEnabled", "true"),
            ("Dicom__Compatibility__AllowedCallingAeTitles__0", "LEGACY_SCU"),
            ("Dicom__Compatibility__AllowedTransferSyntaxUids__0", "1.2.840.10008.1.2.1.99"));

        var configuration = BuildEnvironmentConfiguration();

        var options = GatewayHostConfiguration.BindDicomOptions(configuration);

        Assert.Equal("127.0.0.1", options.ListenIpAddress);
        Assert.Equal(11113, options.ListenPort);
        Assert.Equal("SITE_A", options.AeTitle);
        Assert.Equal(1048576, options.MaxObjectSizeBytes);
        Assert.Equal(4, options.MaxClientsAllowed);
        Assert.Equal(2, options.MaxConcurrentStores);
        Assert.Equal(1, options.DeliveryPollIntervalSeconds);
        Assert.Equal(3, options.DeliveryMaxAttempts);
        Assert.Equal(10, options.DeliveryRequestTimeoutSeconds);
        Assert.True(options.Compatibility.PermissiveParsingEnabled);
        Assert.Equal(["LEGACY_SCU"], options.Compatibility.AllowedCallingAeTitles);
        Assert.Equal(["1.2.840.10008.1.2.1.99"], options.Compatibility.AllowedTransferSyntaxUids);
    }

    [Fact]
    public void EnvironmentVariables_InvalidDicomListenPort_Throws()
    {
        using var scope = new EnvironmentScope(("Dicom__ListenPort", "70000"));

        var configuration = BuildEnvironmentConfiguration();

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.BindDicomOptions(configuration));

        Assert.Contains("Dicom:ListenPort", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnvironmentVariables_BindDeliveryOptions()
    {
        using var scope = new EnvironmentScope(
            ("Delivery__WorkerCount", "3"),
            ("Delivery__LeaseDurationSeconds", "45"),
            ("Delivery__LeaseRenewSeconds", "15"),
            ("Delivery__BaseRetryDelaySeconds", "2"),
            ("Delivery__MaxRetryDelaySeconds", "30"),
            ("Delivery__RetryJitterRatio", "0.1"));

        var configuration = BuildEnvironmentConfiguration();

        var options = GatewayHostConfiguration.BindDeliveryOptions(configuration);

        Assert.Equal(3, options.WorkerCount);
        Assert.Equal(45, options.LeaseDurationSeconds);
        Assert.Equal(15, options.LeaseRenewSeconds);
        Assert.Equal(2, options.BaseRetryDelaySeconds);
        Assert.Equal(30, options.MaxRetryDelaySeconds);
        Assert.Equal(0.1, options.RetryJitterRatio);
    }

    [Fact]
    public void EnvironmentVariables_InvalidDeliveryLeaseRenew_Throws()
    {
        using var scope = new EnvironmentScope(
            ("Delivery__LeaseDurationSeconds", "30"),
            ("Delivery__LeaseRenewSeconds", "30"));

        var configuration = BuildEnvironmentConfiguration();

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.BindDeliveryOptions(configuration));

        Assert.Contains("Delivery:LeaseRenewSeconds", exception.Message, StringComparison.Ordinal);
    }

    private static IConfiguration BuildEnvironmentConfiguration()
    {
        return new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .Build();
    }

    private sealed class EnvironmentScope : IDisposable
    {
        private readonly Dictionary<string, string?> _previousValues = new(StringComparer.Ordinal);

        public EnvironmentScope(params (string Key, string? Value)[] values)
        {
            foreach (var key in EnvironmentKeys)
            {
                _previousValues[key] = Environment.GetEnvironmentVariable(key);
                Environment.SetEnvironmentVariable(key, null);
            }

            foreach (var (key, value) in values)
            {
                Environment.SetEnvironmentVariable(key, value);
            }
        }

        public void Dispose()
        {
            foreach (var (key, value) in _previousValues)
            {
                Environment.SetEnvironmentVariable(key, value);
            }
        }
    }
}
