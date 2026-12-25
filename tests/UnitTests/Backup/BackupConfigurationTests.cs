using ImagingFlow.Gateway.Backup;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Configuration;

namespace UnitTests.Backup;

public sealed class BackupOptionsValidatorTests
{
    [Fact]
    public void Validate_Defaults_ReturnsNoErrors()
    {
        var errors = BackupOptionsValidator.Validate(new BackupOptions());

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_InvalidValues_ReportEachProperty()
    {
        var options = new BackupOptions
        {
            BackupRootPath = " ",
            PgDumpExecutablePath = string.Empty,
            PgRestoreExecutablePath = "\t",
            ProcessTimeoutSeconds = 0,
        };

        var errors = BackupOptionsValidator.Validate(options);

        Assert.Equal(4, errors.Count);
        Assert.All(errors, error => Assert.StartsWith("Backup:", error, StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("BackupRootPath", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("PgDumpExecutablePath", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("PgRestoreExecutablePath", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("ProcessTimeoutSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_TimeoutAboveMaximum_ReturnsError()
    {
        var options = new BackupOptions { ProcessTimeoutSeconds = BackupOptionsValidator.MaxProcessTimeoutSeconds + 1 };

        var errors = BackupOptionsValidator.Validate(options);

        Assert.Single(errors);
        Assert.Contains("ProcessTimeoutSeconds", errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_NullOptions_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => BackupOptionsValidator.Validate(null!));
    }
}

public sealed class ConfigExportServiceTests
{
    [Fact]
    public void Export_ContainsSanitizedSettings_AndNeverSecrets()
    {
        var configuration = BuildConfiguration(
            ("Gateway:InstanceName", "site-a"),
            ("Gateway:ApplicationVersion", "0.4.0"),
            ("Api:ListenUrl", "http://0.0.0.0:5080"),
            ("Database:ConnectionString", "Host=db;Password=super-secret-password"),
            ("Auth:BootstrapAdminUser", "bootstrap-admin"),
            ("Auth:BootstrapAdminPasswordHash", "pbkdf2-secret-hash"),
            ("Auth:SessionHours", "12"),
            ("Storage:WarningFreePercent", "75"),
            ("Dicom:ListenPort", "11112"),
            ("Delivery:WorkerCount", "9"),
            ("Observability:DeadLetterGrowthThreshold", "17"),
            ("Research:MappingKeyPath", "/var/secrets/mapping.key"),
            ("Backup:BackupRootPath", "/var/backups/imagingflow"));

        var snapshot = new ConfigExportService(configuration).Export();
        var json = GatewayConfigJson.Serialize(snapshot);

        Assert.Equal(GatewayConfigurationSnapshot.CurrentSchemaVersion, snapshot.SchemaVersion);
        Assert.NotNull(snapshot.ExportedAt);
        Assert.Equal("site-a", snapshot.Gateway!.InstanceName);
        Assert.Equal("http://0.0.0.0:5080", snapshot.ApiListenUrl);
        Assert.Equal(12, snapshot.Auth!.SessionHours);
        Assert.Equal(75, snapshot.Storage!.WarningFreePercent);
        Assert.Equal(11112, snapshot.Dicom!.ListenPort);
        Assert.Equal(9, snapshot.Delivery!.WorkerCount);
        Assert.Equal(17, snapshot.Observability!.DeadLetterGrowthThreshold);
        Assert.Equal("/var/backups/imagingflow", snapshot.Backup!.BackupRootPath);
        Assert.DoesNotContain("super-secret-password", json, StringComparison.Ordinal);
        Assert.DoesNotContain("pbkdf2-secret-hash", json, StringComparison.Ordinal);
        Assert.DoesNotContain("bootstrap-admin", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Host=db", json, StringComparison.Ordinal);
        Assert.DoesNotContain("/var/secrets/mapping.key", json, StringComparison.Ordinal);
        Assert.DoesNotContain("MappingKeyPath", json, StringComparison.Ordinal);
        Assert.Contains("Database:ConnectionString", snapshot.RedactedSecrets!, StringComparer.Ordinal);
        Assert.Contains("Auth:BootstrapAdminPasswordHash", snapshot.RedactedSecrets!, StringComparer.Ordinal);
        Assert.Contains(snapshot.RedactedSecrets!, secret => secret.Contains("Research mapping key", StringComparison.Ordinal));
    }

    [Fact]
    public void Export_WhenSectionsMissing_UsesDefaults()
    {
        var snapshot = new ConfigExportService(BuildConfiguration()).Export();

        Assert.Equal("ImagingFlow Gateway", snapshot.Gateway!.InstanceName);
        Assert.Equal(ConfigExportService.DefaultApiListenUrl, snapshot.ApiListenUrl);
        Assert.Equal(new ObservabilityOptions().AlertCooldownSeconds, snapshot.Observability!.AlertCooldownSeconds);
    }

    [Fact]
    public void Export_EnvironmentInventory_ContainsNamesOnly_NotValues()
    {
        const string variableValue = "sensitive-env-value-42";
        Environment.SetEnvironmentVariable("Backup__UnitTestProbe", variableValue);
        try
        {
            var snapshot = new ConfigExportService(BuildConfiguration()).Export();
            var json = GatewayConfigJson.Serialize(snapshot);

            var probe = Assert.Single(snapshot.EnvironmentVariables!, entry => entry.Name == "Backup__UnitTestProbe");
            Assert.True(probe.IsSet);
            Assert.Contains(snapshot.EnvironmentVariables!, entry => entry.Name == "Database__ConnectionString");
            Assert.DoesNotContain(variableValue, json, StringComparison.Ordinal);
            Assert.True(snapshot.EnvironmentVariables!.SequenceEqual(
                snapshot.EnvironmentVariables!.OrderBy(entry => entry.Name, StringComparer.Ordinal)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("Backup__UnitTestProbe", null);
        }
    }

    [Fact]
    public void Export_NullConfiguration_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new ConfigExportService(null!));
    }

    private static IConfiguration BuildConfiguration(params (string Key, string Value)[] values)
    {
        var builder = new ConfigurationBuilder();
        builder.AddInMemoryCollection(values.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)));
        return builder.Build();
    }
}

public sealed class ConfigImportServiceTests
{
    [Fact]
    public void Validate_ExportedSnapshot_RoundTripsWithoutSecrets()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gateway:InstanceName"] = "site-a",
                ["Backup:ProcessTimeoutSeconds"] = "90",
                ["Observability:HealthCheckTimeoutSeconds"] = "3",
                ["Auth:LockoutMinutes"] = "20",
            })
            .Build();
        var exported = new ConfigExportService(configuration).Export();
        var json = GatewayConfigJson.Serialize(exported);

        var result = ConfigImportService.Validate(json);

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
        Assert.NotNull(result.Snapshot);
        Assert.Equal("site-a", result.Snapshot.Gateway!.InstanceName);
        Assert.Equal(90, result.Snapshot.Backup!.ProcessTimeoutSeconds);
        Assert.Equal(3, result.Snapshot.Observability!.HealthCheckTimeoutSeconds);
        Assert.Equal(20, result.Snapshot.Auth!.LockoutMinutes);
        Assert.Equal(exported.EnvironmentVariables!.Count, result.Snapshot.EnvironmentVariables!.Count);
        Assert.Equal(exported.RedactedSecrets, result.Snapshot.RedactedSecrets);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_EmptyPayload_ReturnsError(string? json)
    {
        var result = ConfigImportService.Validate(json);

        Assert.False(result.IsValid);
        Assert.Null(result.Snapshot);
        Assert.Contains(result.Errors, error => error.Contains("must not be empty", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_InvalidJson_ReturnsSafeErrorWithoutEchoingSecret()
    {
        const string secret = "top-secret-value";
        var result = ConfigImportService.Validate($"{{ \"database\": {{ \"connectionString\": \"{secret}\" }}");

        Assert.False(result.IsValid);
        Assert.Null(result.Snapshot);
        Assert.Contains(result.Errors, error => error.StartsWith("Config: invalid JSON structure", StringComparison.Ordinal));
        Assert.DoesNotContain(secret, string.Join(' ', result.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_JsonNullLiteral_ReturnsError()
    {
        var result = ConfigImportService.Validate("null");

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("JSON object", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_UnknownProperty_IsRejected()
    {
        var result = ConfigImportService.Validate("""{ "schemaVersion": 1, "database": { "connectionString": "secret" } }""");

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("invalid JSON structure", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_WrongSchemaVersion_IsRejected()
    {
        var result = ConfigImportService.Validate("""{ "schemaVersion": 2 }""");

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("schemaVersion", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_InvalidListenUrl_IsRejected()
    {
        var result = ConfigImportService.Validate("""{ "schemaVersion": 1, "apiListenUrl": "ftp://example" }""");

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("Api:ListenUrl", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_InvalidObservabilityValues_ReportAllValidatorErrors()
    {
        var result = ConfigImportService.Validate(
            """{ "schemaVersion": 1, "observability": { "metricsRefreshIntervalSeconds": 0, "healthCheckTimeoutSeconds": 0 } }""");

        Assert.False(result.IsValid);
        Assert.Null(result.Snapshot);
        Assert.Contains(result.Errors, error => error.Contains("MetricsRefreshIntervalSeconds", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains("HealthCheckTimeoutSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_NullSections_AreRejected()
    {
        var result = ConfigImportService.Validate(
            """
            {
              "schemaVersion": 1,
              "gateway": null,
              "auth": null,
              "storage": null,
              "dicom": null,
              "delivery": null,
              "observability": null,
              "backup": null,
              "environmentVariables": null
            }
            """);

        Assert.False(result.IsValid);
        Assert.Equal(8, result.Errors.Count);
        Assert.Contains(result.Errors, error => error.Contains("gateway", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains("environmentVariables", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_DuplicateEnvironmentVariables_AreRejected()
    {
        var result = ConfigImportService.Validate(
            """
            {
              "schemaVersion": 1,
              "environmentVariables": [
                { "name": "Database__ConnectionString", "isSet": true },
                { "name": "Database__ConnectionString", "isSet": true }
              ]
            }
            """);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("duplicate name", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_NormalizesEnvironmentVariableOrder_AndMissingRedactionList()
    {
        var result = ConfigImportService.Validate(
            """
            {
              "schemaVersion": 1,
              "environmentVariables": [
                { "name": "Z__Last", "isSet": true },
                { "name": "A__First", "isSet": false }
              ],
              "redactedSecrets": null
            }
            """);

        Assert.True(result.IsValid);
        Assert.Equal(["A__First", "Z__Last"], result.Snapshot!.EnvironmentVariables!.Select(entry => entry.Name));
        Assert.Empty(result.Snapshot.RedactedSecrets!);
    }
}
