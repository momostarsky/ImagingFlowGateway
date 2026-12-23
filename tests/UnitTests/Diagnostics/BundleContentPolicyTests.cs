using ImagingFlow.Gateway.Diagnostics;
using Microsoft.Extensions.Configuration;

namespace ImagingFlow.Gateway.UnitTests.Diagnostics;

public sealed class BundleContentPolicyTests
{
    [Fact]
    public void IsAllowedContentFile_OnlyAllowsWhitelistedContentFiles()
    {
        Assert.All(
            BundleContentPolicy.AllowedContentFiles,
            file => Assert.True(BundleContentPolicy.IsAllowedContentFile(file)));
        Assert.False(BundleContentPolicy.IsAllowedContentFile("manifest.json"));
        Assert.False(BundleContentPolicy.IsAllowedContentFile("custom.txt"));
        Assert.False(BundleContentPolicy.IsAllowedContentFile("../configuration.json"));
        Assert.False(BundleContentPolicy.IsAllowedContentFile(null));
        Assert.False(BundleContentPolicy.IsAllowedContentFile(string.Empty));
    }

    [Fact]
    public void CollectConfigurationEntries_FiltersUnknownKeysAndSensitiveValues()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gateway:InstanceName"] = "ImagingFlow Gateway",
                ["Gateway:EnvironmentName"] = "Production",
                ["Gateway:DataRootPath"] = "/var/lib/imagingflow",
                ["Api:ListenUrl"] = "https://0.0.0.0:5443/secret-path",
                ["Database:ConnectionString"] = "Host=db;Database=gateway;Username=gw;Password=secret",
                ["Storage:CleanupEnabled"] = "true",
                ["Storage:RetentionDays"] = "90",
                ["Storage:WarningFreePercent"] = "not-a-number",
                ["Security:Https:CertificatePassword"] = "certificate-secret",
                ["Auth:BootstrapAdminPasswordHash"] = "pbkdf2-hash",
                ["Custom:PatientName"] = "DOE^JOHN",
                ["Custom:Secret"] = "hidden",
            })
            .Build();

        var entries = BundleContentPolicy.CollectConfigurationEntries(configuration);

        Assert.DoesNotContain(entries, entry => entry.Key.StartsWith("Custom:", StringComparison.Ordinal));

        var instanceName = Assert.Single(entries, entry => entry.Key == "Gateway:InstanceName");
        Assert.True(instanceName.IsSet);
        Assert.Equal("ImagingFlow Gateway", instanceName.Value);

        var environmentName = Assert.Single(entries, entry => entry.Key == "Gateway:EnvironmentName");
        Assert.True(environmentName.IsSet);
        Assert.Equal("Production", environmentName.Value);

        var dataRoot = Assert.Single(entries, entry => entry.Key == "Gateway:DataRootPath");
        Assert.True(dataRoot.IsSet);
        Assert.Null(dataRoot.Value);

        var listenUrl = Assert.Single(entries, entry => entry.Key == "Api:ListenUrl");
        Assert.True(listenUrl.IsSet);
        Assert.Equal("https", listenUrl.Value);

        var connectionString = Assert.Single(entries, entry => entry.Key == "Database:ConnectionString");
        Assert.True(connectionString.IsSet);
        Assert.Null(connectionString.Value);

        var certificatePassword = Assert.Single(entries, entry => entry.Key == "Security:Https:CertificatePassword");
        Assert.True(certificatePassword.IsSet);
        Assert.Null(certificatePassword.Value);

        var passwordHash = Assert.Single(entries, entry => entry.Key == "Auth:BootstrapAdminPasswordHash");
        Assert.True(passwordHash.IsSet);
        Assert.Null(passwordHash.Value);

        var cleanupEnabled = Assert.Single(entries, entry => entry.Key == "Storage:CleanupEnabled");
        Assert.Equal("true", cleanupEnabled.Value);

        var retentionDays = Assert.Single(entries, entry => entry.Key == "Storage:RetentionDays");
        Assert.Equal("90", retentionDays.Value);

        var invalidPercent = Assert.Single(entries, entry => entry.Key == "Storage:WarningFreePercent");
        Assert.True(invalidPercent.IsSet);
        Assert.Null(invalidPercent.Value);

        var backupRoot = Assert.Single(entries, entry => entry.Key == "Backup:BackupRootPath");
        Assert.False(backupRoot.IsSet);
        Assert.Null(backupRoot.Value);
    }

    [Theory]
    [InlineData("http://127.0.0.1:5080", "http")]
    [InlineData("https://gateway.example:5443/path", "https")]
    [InlineData("ftp://gateway.example", null)]
    [InlineData("not-a-url", null)]
    public void CollectConfigurationEntries_ListenUrlOutputsOnlyScheme(string value, string? expectedScheme)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Api:ListenUrl"] = value })
            .Build();

        var entry = Assert.Single(
            BundleContentPolicy.CollectConfigurationEntries(configuration),
            item => item.Key == "Api:ListenUrl");

        Assert.True(entry.IsSet);
        Assert.Equal(expectedScheme, entry.Value);
    }

    [Fact]
    public void CollectConfigurationEntries_NullConfiguration_Throws()
    {
        Assert.Throws<ArgumentNullException>(
            () => BundleContentPolicy.CollectConfigurationEntries(null!));
    }
}
