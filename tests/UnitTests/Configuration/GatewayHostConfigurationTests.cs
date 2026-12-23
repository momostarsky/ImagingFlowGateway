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
    public void BindDatabaseOptions_Throws_WhenSectionMissing()
    {
        var configuration = BuildConfiguration();

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.BindDatabaseOptions(configuration));

        Assert.Contains("Database:ConnectionString", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BindDatabaseOptions_BindsConfiguredConnectionString()
    {
        var configuration = BuildConfiguration(
            ("Database:ConnectionString", "Host=postgres;Port=5432;Database=imagingflow_gateway;Username=imagingflow;Password=secret"));

        var options = GatewayHostConfiguration.BindDatabaseOptions(configuration);

        Assert.Equal(
            "Host=postgres;Port=5432;Database=imagingflow_gateway;Username=imagingflow;Password=secret",
            options.ConnectionString);
    }

    [Fact]
    public void BindDatabaseOptions_Throws_WhenConnectionStringBlank()
    {
        var configuration = BuildConfiguration(("Database:ConnectionString", " "));

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.BindDatabaseOptions(configuration));

        Assert.Contains("Database:ConnectionString", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BindDatabaseOptions_ThrowsForNullConfiguration()
    {
        Assert.Throws<ArgumentNullException>(
            () => GatewayHostConfiguration.BindDatabaseOptions(null!));
    }

    [Fact]
    public void BindDicomOptions_UsesDefaults_WhenSectionMissing()
    {
        var configuration = BuildConfiguration();

        var options = GatewayHostConfiguration.BindDicomOptions(configuration);

        Assert.Equal("0.0.0.0", options.ListenIpAddress);
        Assert.Equal(11112, options.ListenPort);
        Assert.Equal("IMAGINGFLOW", options.AeTitle);
        Assert.Equal(512L * 1024 * 1024, options.MaxObjectSizeBytes);
        Assert.Equal(16, options.MaxClientsAllowed);
        Assert.Equal(8, options.MaxConcurrentStores);
        Assert.Equal(2, options.DeliveryPollIntervalSeconds);
        Assert.Equal(5, options.DeliveryMaxAttempts);
        Assert.Equal(30, options.DeliveryRequestTimeoutSeconds);
        Assert.False(options.Compatibility.PermissiveParsingEnabled);
        Assert.Empty(options.Compatibility.AllowedCallingAeTitles);
        Assert.Empty(options.Compatibility.AllowedTransferSyntaxUids);
    }

    [Fact]
    public void BindDicomOptions_BindsConfiguredValues()
    {
        var configuration = BuildConfiguration(
            ("Dicom:ListenIpAddress", "127.0.0.1"),
            ("Dicom:ListenPort", "11113"),
            ("Dicom:AeTitle", "SITE_A"),
            ("Dicom:MaxObjectSizeBytes", "1048576"),
            ("Dicom:MaxClientsAllowed", "4"),
            ("Dicom:MaxConcurrentStores", "2"),
            ("Dicom:DeliveryPollIntervalSeconds", "1"),
            ("Dicom:DeliveryMaxAttempts", "3"),
            ("Dicom:DeliveryRequestTimeoutSeconds", "10"),
            ("Dicom:Compatibility:PermissiveParsingEnabled", "true"),
            ("Dicom:Compatibility:AllowedCallingAeTitles:0", "LEGACY_SCU"),
            ("Dicom:Compatibility:AllowedTransferSyntaxUids:0", "1.2.840.10008.1.2.1.99"));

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
    public void BindDicomOptions_Throws_WhenConfigurationInvalid()
    {
        var configuration = BuildConfiguration(
            ("Dicom:ListenPort", "70000"),
            ("Dicom:AeTitle", " "));

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.BindDicomOptions(configuration));

        Assert.Contains("Dicom:ListenPort", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Dicom:AeTitle", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BindDicomOptions_ThrowsForNullConfiguration()
    {
        Assert.Throws<ArgumentNullException>(
            () => GatewayHostConfiguration.BindDicomOptions(null!));
    }

    [Fact]
    public void BindDeliveryOptions_UsesDefaults_WhenSectionMissing()
    {
        var configuration = BuildConfiguration();

        var options = GatewayHostConfiguration.BindDeliveryOptions(configuration);

        Assert.Equal(2, options.WorkerCount);
        Assert.Equal(60, options.LeaseDurationSeconds);
        Assert.Equal(20, options.LeaseRenewSeconds);
        Assert.Equal(5, options.BaseRetryDelaySeconds);
        Assert.Equal(300, options.MaxRetryDelaySeconds);
        Assert.Equal(0.2, options.RetryJitterRatio);
    }

    [Fact]
    public void BindDeliveryOptions_BindsConfiguredValues()
    {
        var configuration = BuildConfiguration(
            ("Delivery:WorkerCount", "4"),
            ("Delivery:LeaseDurationSeconds", "90"),
            ("Delivery:LeaseRenewSeconds", "30"),
            ("Delivery:BaseRetryDelaySeconds", "2"),
            ("Delivery:MaxRetryDelaySeconds", "30"),
            ("Delivery:RetryJitterRatio", "0.1"));

        var options = GatewayHostConfiguration.BindDeliveryOptions(configuration);

        Assert.Equal(4, options.WorkerCount);
        Assert.Equal(90, options.LeaseDurationSeconds);
        Assert.Equal(30, options.LeaseRenewSeconds);
        Assert.Equal(2, options.BaseRetryDelaySeconds);
        Assert.Equal(30, options.MaxRetryDelaySeconds);
        Assert.Equal(0.1, options.RetryJitterRatio);
    }

    [Fact]
    public void BindDeliveryOptions_Throws_WhenConfigurationInvalid()
    {
        var configuration = BuildConfiguration(
            ("Delivery:WorkerCount", "0"),
            ("Delivery:LeaseRenewSeconds", "120"));

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.BindDeliveryOptions(configuration));

        Assert.Contains("Invalid Delivery configuration", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Delivery:WorkerCount", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Delivery:LeaseRenewSeconds", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BindDeliveryOptions_ThrowsForNullConfiguration()
    {
        Assert.Throws<ArgumentNullException>(
            () => GatewayHostConfiguration.BindDeliveryOptions(null!));
    }

    [Fact]
    public void CreateHostDescriptor_RejectsUnknownRole()
    {
        var configuration = BuildConfiguration();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => GatewayHostConfiguration.CreateHostDescriptor((GatewayHostRole)999, configuration));
    }

    [Fact]
    public void BindAuthOptions_UsesDefaults_WhenSectionMissing()
    {
        var configuration = BuildConfiguration();

        var options = GatewayHostConfiguration.BindAuthOptions(configuration);

        Assert.Equal(8, options.SessionHours);
        Assert.Equal("imagingflow.session", options.CookieName);
        Assert.Equal("keys", options.KeyRingRelativePath);
        Assert.Equal(5, options.LockoutMaxAttempts);
        Assert.Equal(15, options.LockoutMinutes);
        Assert.Null(options.BootstrapAdminUser);
    }

    [Fact]
    public void BindAuthOptions_BindsConfiguredValues()
    {
        var configuration = BuildConfiguration(
            ("Auth:BootstrapAdminUser", "admin"),
            ("Auth:BootstrapAdminPasswordHash", "PBKDF2$SHA256$10000$c2FsdA==$aGFzaA=="),
            ("Auth:SessionHours", "12"),
            ("Auth:CookieName", "custom.session"),
            ("Auth:KeyRingRelativePath", "custom-keys"),
            ("Auth:LockoutMaxAttempts", "3"),
            ("Auth:LockoutMinutes", "30"));

        var options = GatewayHostConfiguration.BindAuthOptions(configuration);

        Assert.Equal("admin", options.BootstrapAdminUser);
        Assert.Equal("PBKDF2$SHA256$10000$c2FsdA==$aGFzaA==", options.BootstrapAdminPasswordHash);
        Assert.Equal(12, options.SessionHours);
        Assert.Equal("custom.session", options.CookieName);
        Assert.Equal("custom-keys", options.KeyRingRelativePath);
        Assert.Equal(3, options.LockoutMaxAttempts);
        Assert.Equal(30, options.LockoutMinutes);
    }

    [Fact]
    public void BindAuthOptions_Throws_WhenConfigurationInvalid()
    {
        var configuration = BuildConfiguration(
            ("Auth:SessionHours", "0"),
            ("Auth:BootstrapAdminUser", "admin"));

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.BindAuthOptions(configuration));

        Assert.Contains("Auth:SessionHours", exception.Message, StringComparison.Ordinal);
        Assert.Contains("BootstrapAdminUser", exception.Message, StringComparison.Ordinal);
        Assert.Contains("BootstrapAdminPasswordHash", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BindAuthOptions_ThrowsForNullConfiguration()
    {
        Assert.Throws<ArgumentNullException>(
            () => GatewayHostConfiguration.BindAuthOptions(null!));
    }

    [Fact]
    public void BindObservabilityOptions_UsesDefaults_WhenSectionMissing()
    {
        var configuration = BuildConfiguration();

        var options = GatewayHostConfiguration.BindObservabilityOptions(configuration);

        Assert.True(options.MetricsEndpointEnabled);
        Assert.Equal(15, options.MetricsRefreshIntervalSeconds);
        Assert.Equal(30, options.AlertEvaluationIntervalSeconds);
        Assert.Equal(300, options.AlertCooldownSeconds);
        Assert.Equal(10, options.DeadLetterGrowthThreshold);
        Assert.Equal(15, options.DeadLetterGrowthWindowMinutes);
        Assert.Equal(10, options.DicomListenerHeartbeatIntervalSeconds);
        Assert.Equal(30, options.DicomListenerHeartbeatTimeoutSeconds);
        Assert.Equal(5, options.HealthCheckTimeoutSeconds);
    }

    [Fact]
    public void BindObservabilityOptions_BindsConfiguredValues()
    {
        var configuration = BuildConfiguration(
            ("Observability:MetricsEndpointEnabled", "false"),
            ("Observability:MetricsRefreshIntervalSeconds", "20"),
            ("Observability:AlertEvaluationIntervalSeconds", "45"),
            ("Observability:AlertCooldownSeconds", "0"),
            ("Observability:DeadLetterGrowthThreshold", "5"),
            ("Observability:DeadLetterGrowthWindowMinutes", "10"),
            ("Observability:DicomListenerHeartbeatIntervalSeconds", "4"),
            ("Observability:DicomListenerHeartbeatTimeoutSeconds", "20"),
            ("Observability:HealthCheckTimeoutSeconds", "3"));

        var options = GatewayHostConfiguration.BindObservabilityOptions(configuration);

        Assert.False(options.MetricsEndpointEnabled);
        Assert.Equal(20, options.MetricsRefreshIntervalSeconds);
        Assert.Equal(45, options.AlertEvaluationIntervalSeconds);
        Assert.Equal(0, options.AlertCooldownSeconds);
        Assert.Equal(5, options.DeadLetterGrowthThreshold);
        Assert.Equal(10, options.DeadLetterGrowthWindowMinutes);
        Assert.Equal(4, options.DicomListenerHeartbeatIntervalSeconds);
        Assert.Equal(20, options.DicomListenerHeartbeatTimeoutSeconds);
        Assert.Equal(3, options.HealthCheckTimeoutSeconds);
    }

    [Fact]
    public void BindObservabilityOptions_Throws_WhenConfigurationInvalid()
    {
        var configuration = BuildConfiguration(
            ("Observability:MetricsRefreshIntervalSeconds", "0"),
            ("Observability:AlertEvaluationIntervalSeconds", "0"));

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.BindObservabilityOptions(configuration));

        Assert.Contains("Observability:MetricsRefreshIntervalSeconds", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Observability:AlertEvaluationIntervalSeconds", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BindObservabilityOptions_ThrowsForNullConfiguration()
    {
        Assert.Throws<ArgumentNullException>(
            () => GatewayHostConfiguration.BindObservabilityOptions(null!));
    }

    [Fact]
    public void BindStorageOptions_UsesDefaults_WhenSectionMissing()
    {
        var options = GatewayHostConfiguration.BindStorageOptions(BuildConfiguration());

        Assert.Equal(10, options.MonitorIntervalSeconds);
        Assert.Equal(20, options.WarningFreePercent);
        Assert.Equal(10, options.CriticalFreePercent);
        Assert.Equal(268_435_456, options.EmergencyReserveBytes);
        Assert.Equal(16_777_216, options.InitialReservationBytes);
        Assert.Equal(16_777_216, options.ReservationIncrementBytes);
        Assert.Equal(4_194_304, options.ReceiveGuardChunkBytes);
        Assert.Equal(90, options.RetentionDays);
    }

    [Fact]
    public void BindStorageOptions_BindsConfiguredValues()
    {
        var configuration = BuildConfiguration(
            ("Storage:MonitorIntervalSeconds", "15"),
            ("Storage:WarningFreePercent", "25"),
            ("Storage:CriticalFreePercent", "15"),
            ("Storage:MinimumFreeSpaceBytes", "1048576"),
            ("Storage:EmergencyReserveBytes", "2097152"),
            ("Storage:RecoveryHysteresisPercent", "5"),
            ("Storage:RecoveryBufferBytes", "4096"),
            ("Storage:InitialReservationBytes", "1048576"),
            ("Storage:ReservationIncrementBytes", "1048576"),
            ("Storage:ReceiveGuardChunkBytes", "262144"),
            ("Storage:RetentionDays", "30"),
            ("Storage:CleanupEnabled", "true"),
            ("Storage:AllowCleanupWithoutArchive", "true"));

        var options = GatewayHostConfiguration.BindStorageOptions(configuration);

        Assert.Equal(15, options.MonitorIntervalSeconds);
        Assert.Equal(25, options.WarningFreePercent);
        Assert.Equal(15, options.CriticalFreePercent);
        Assert.Equal(1_048_576, options.MinimumFreeSpaceBytes);
        Assert.Equal(2_097_152, options.EmergencyReserveBytes);
        Assert.Equal(5, options.RecoveryHysteresisPercent);
        Assert.Equal(4096, options.RecoveryBufferBytes);
        Assert.Equal(1_048_576, options.InitialReservationBytes);
        Assert.Equal(1_048_576, options.ReservationIncrementBytes);
        Assert.Equal(262_144, options.ReceiveGuardChunkBytes);
        Assert.Equal(30, options.RetentionDays);
        Assert.True(options.CleanupEnabled);
        Assert.True(options.AllowCleanupWithoutArchive);
    }

    [Fact]
    public void BindStorageOptions_Throws_WhenConfigurationInvalid()
    {
        var configuration = BuildConfiguration(
            ("Storage:MonitorIntervalSeconds", "0"),
            ("Storage:WarningFreePercent", "10"),
            ("Storage:CriticalFreePercent", "20"));

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.BindStorageOptions(configuration));

        Assert.Contains("Storage:MonitorIntervalSeconds", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Storage:WarningFreePercent", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BindStorageOptions_ThrowsForNullConfiguration()
    {
        Assert.Throws<ArgumentNullException>(
            () => GatewayHostConfiguration.BindStorageOptions(null!));
    }

    [Fact]
    public void BindBackupOptions_UsesDefaults_WhenSectionMissing()
    {
        var options = GatewayHostConfiguration.BindBackupOptions(BuildConfiguration());

        Assert.Equal("./backups", options.BackupRootPath);
        Assert.Equal("pg_dump", options.PgDumpExecutablePath);
        Assert.Equal("pg_restore", options.PgRestoreExecutablePath);
        Assert.Equal(600, options.ProcessTimeoutSeconds);
    }

    [Fact]
    public void BindBackupOptions_BindsConfiguredValues()
    {
        var configuration = BuildConfiguration(
            ("Backup:BackupRootPath", "/var/backups/imagingflow"),
            ("Backup:PgDumpExecutablePath", "/usr/bin/pg_dump"),
            ("Backup:PgRestoreExecutablePath", "/usr/bin/pg_restore"),
            ("Backup:ProcessTimeoutSeconds", "120"));

        var options = GatewayHostConfiguration.BindBackupOptions(configuration);

        Assert.Equal("/var/backups/imagingflow", options.BackupRootPath);
        Assert.Equal("/usr/bin/pg_dump", options.PgDumpExecutablePath);
        Assert.Equal("/usr/bin/pg_restore", options.PgRestoreExecutablePath);
        Assert.Equal(120, options.ProcessTimeoutSeconds);
    }

    [Fact]
    public void BindBackupOptions_Throws_WhenConfigurationInvalid()
    {
        var configuration = BuildConfiguration(
            ("Backup:BackupRootPath", " "),
            ("Backup:PgDumpExecutablePath", string.Empty),
            ("Backup:ProcessTimeoutSeconds", "0"));

        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayHostConfiguration.BindBackupOptions(configuration));

        Assert.Contains("Backup:BackupRootPath", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Backup:PgDumpExecutablePath", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Backup:ProcessTimeoutSeconds", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BindBackupOptions_ThrowsForNullConfiguration()
    {
        Assert.Throws<ArgumentNullException>(
            () => GatewayHostConfiguration.BindBackupOptions(null!));
    }

    private static IConfiguration BuildConfiguration(params (string Key, string Value)[] values)
    {
        var pairs = values.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value));
        return new ConfigurationBuilder()
            .AddInMemoryCollection(pairs)
            .Build();
    }
}
