using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Security.Tls;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.UnitTests.Security.Tls;

public sealed class TlsEventReporterTests
{
    [Fact]
    public async Task ReportMethods_WriteAuditAndAlertsWithExpectedOutcomes()
    {
        var auditWriter = new RecordingAuditWriter();
        var alertStore = new RecordingAlertStore();
        var timeProvider = new UnitTestTimeProvider(
            DateTimeOffset.Parse("2026-12-23T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var reporter = new TlsEventReporter(
            auditWriter,
            alertStore,
            new TlsOptions { Enabled = true, AlertCooldownSeconds = 12 },
            NullLogger<TlsEventReporter>.Instance,
            timeProvider);

        await reporter.ReportHandshakeFailureAsync("accept", "10.0.0.1", "TLS_X", "failure");
        await reporter.ReportCertificateRejectedAsync(TlsPeerRole.Client, null, "TLS_Y", "rejected");
        await reporter.ReportWhitelistMatchedAsync(TlsPeerRole.Server, "10.0.0.2");
        await reporter.ReportRotationSucceededAsync("CN=gateway", timeProvider.GetUtcNow());
        await reporter.ReportRotationFailedAsync("TLS_Z", "rotation failed");

        Assert.Equal(5, auditWriter.Entries.Count);
        Assert.All(auditWriter.Entries, entry => Assert.Equal("system", entry.Actor));
        Assert.Equal(4, alertStore.Requests.Count);
        Assert.Contains(auditWriter.Entries, entry => entry.Action == "TLS_HANDSHAKE_FAILED" && entry.Outcome == AuditOutcome.Failure);
        Assert.Contains(auditWriter.Entries, entry => entry.Action == "TLS_CERTIFICATE_REJECTED" && entry.Outcome == AuditOutcome.Denied);
        Assert.Contains(auditWriter.Entries, entry => entry.Action == "TLS_CERTIFICATE_WHITELISTED" && entry.Outcome == AuditOutcome.Success);
        Assert.Contains(auditWriter.Entries, entry => entry.Action == "TLS_CERTIFICATE_ROTATED" && entry.Resource == "CN=gateway");
        Assert.Contains(auditWriter.Entries, entry => entry.Action == "TLS_CERTIFICATE_ROTATION_FAILED" && entry.Outcome == AuditOutcome.Failure);
        Assert.Contains(auditWriter.Entries, entry => entry.Resource == "unknown");
        Assert.All(alertStore.Cooldowns, cooldown => Assert.Equal(TimeSpan.FromSeconds(12), cooldown));
        Assert.Contains(alertStore.Requests, request => request.AlertType == AlertTypes.TlsHandshakeFailed && request.Severity == AlertSeverities.Warning);
        Assert.Contains(alertStore.Requests, request => request.AlertType == AlertTypes.TlsCertificateRejected && request.Severity == AlertSeverities.Warning);
        Assert.Contains(alertStore.Requests, request => request.AlertType == AlertTypes.TlsWhitelistMatched && request.Severity == AlertSeverities.Warning);
        Assert.Contains(alertStore.Requests, request => request.AlertType == AlertTypes.TlsCertificateRotationFailed && request.Severity == AlertSeverities.Critical);
    }

    [Fact]
    public async Task ReportMethods_PersistenceFailure_IsSwallowed()
    {
        var reporter = new TlsEventReporter(
            new RecordingAuditWriter { ThrowOnWrite = true },
            new RecordingAlertStore(),
            new TlsOptions { Enabled = true },
            NullLogger<TlsEventReporter>.Instance);

        await reporter.ReportHandshakeFailureAsync("initiate", "peer", "TLS_X", "failure");
        await reporter.ReportRotationSucceededAsync("CN=gateway", DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task AlertStoreFailure_IsSwallowed()
    {
        var auditWriter = new RecordingAuditWriter();
        var reporter = new TlsEventReporter(
            auditWriter,
            new RecordingAlertStore { ThrowOnWrite = true },
            new TlsOptions { Enabled = true },
            NullLogger<TlsEventReporter>.Instance);

        await reporter.ReportHandshakeFailureAsync("initiate", "peer", "TLS_X", "failure");

        Assert.Single(auditWriter.Entries);
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        var options = new TlsOptions();
        var logger = NullLogger<TlsEventReporter>.Instance;
        Assert.Throws<ArgumentNullException>(() => new TlsEventReporter(null!, new RecordingAlertStore(), options, logger));
        Assert.Throws<ArgumentNullException>(() => new TlsEventReporter(new RecordingAuditWriter(), null!, options, logger));
        Assert.Throws<ArgumentNullException>(() => new TlsEventReporter(new RecordingAuditWriter(), new RecordingAlertStore(), null!, logger));
        Assert.Throws<ArgumentNullException>(() => new TlsEventReporter(new RecordingAuditWriter(), new RecordingAlertStore(), options, null!));
    }

    private sealed class RecordingAuditWriter : IAuditEventWriter
    {
        public List<AuditEntry> Entries { get; } = [];

        public bool ThrowOnWrite { get; init; }

        public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("audit failure");
            }

            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingAlertStore : IAlertEventStore
    {
        public List<AlertEventWriteRequest> Requests { get; } = [];

        public List<TimeSpan> Cooldowns { get; } = [];

        public bool ThrowOnWrite { get; init; }

        public Task<AlertEventRecord?> TryWriteAsync(
            AlertEventWriteRequest request,
            TimeSpan cooldown,
            CancellationToken cancellationToken)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("alert failure");
            }

            Requests.Add(request);
            Cooldowns.Add(cooldown);
            return Task.FromResult<AlertEventRecord?>(null);
        }

        public Task<AlertEventQueryResult> QueryAsync(AlertEventQuery query, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}

public sealed class TlsCertificateProviderTests
{
    [Fact]
    public async Task Constructor_Disabled_LeavesMaterialEmptyAndReloadFails()
    {
        using var provider = new TlsCertificateProvider(
            new TlsOptions { Enabled = false },
            new RecordingTlsEventReporter(),
            NullLogger<TlsCertificateProvider>.Instance);

        Assert.False(provider.IsEnabled);
        Assert.Null(provider.GetCurrentMaterial());
        var result = await provider.ReloadAsync();
        Assert.False(result.Success);
        Assert.Equal("TLS_DISABLED", result.FailureCode);
    }

    [Fact]
    public void Constructor_InvalidCertificate_Throws()
    {
        using var directory = new TemporaryDirectory();
        var options = new TlsOptions { Enabled = true, CertificatePath = directory.File("missing.pfx") };

        Assert.Throws<InvalidOperationException>(() => new TlsCertificateProvider(
            options,
            new RecordingTlsEventReporter(),
            NullLogger<TlsCertificateProvider>.Instance));
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        var options = new TlsOptions { Enabled = false };
        var reporter = new RecordingTlsEventReporter();
        var logger = NullLogger<TlsCertificateProvider>.Instance;
        Assert.Throws<ArgumentNullException>(() => new TlsCertificateProvider(null!, reporter, logger));
        Assert.Throws<ArgumentNullException>(() => new TlsCertificateProvider(options, null!, logger));
        Assert.Throws<ArgumentNullException>(() => new TlsCertificateProvider(options, reporter, null!));
    }

    [Fact]
    public async Task ReloadAsync_UnchangedAndRotatedAndFailed_PreserveOldMaterialUntilDispose()
    {
        using var directory = new TemporaryDirectory();
        using var root = TlsTestCertificates.CreateRoot();
        using var first = TlsTestCertificates.CreateLeaf(
            root,
            TlsTestCertificates.AddDefaultSan,
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(30));
        using var second = TlsTestCertificates.CreateLeaf(
            root,
            TlsTestCertificates.AddDefaultSan,
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(40));
        var certPath = directory.File("server.pfx");
        var caPath = directory.File("ca.pem");
        TlsTestCertificates.WritePfx(first, certPath);
        TlsTestCertificates.WriteCertificatePem(root, caPath);
        var reporter = new RecordingTlsEventReporter();
        var timeProvider = new UnitTestTimeProvider(DateTimeOffset.UtcNow);
        var options = new TlsOptions
        {
            Enabled = true,
            CertificatePath = certPath,
            CertificatePassword = TlsTestCertificates.Password,
            TrustedCaPath = caPath,
            AllowedThumbprints = [first.Thumbprint.ToLowerInvariant().Insert(2, ":")],
            CheckCertificateRevocation = true,
        };
        using var provider = new TlsCertificateProvider(
            options,
            reporter,
            NullLogger<TlsCertificateProvider>.Instance,
            new TlsCertificateLoader(timeProvider));

        var originalMaterial = provider.GetCurrentMaterial();
        Assert.NotNull(originalMaterial);
        var originalThumbprint = originalMaterial!.Certificate.Thumbprint;
        Assert.Contains(originalThumbprint, originalMaterial.AllowedThumbprints);
        Assert.Equal(System.Security.Cryptography.X509Certificates.X509RevocationMode.Online, originalMaterial.RevocationMode);

        var unchanged = await provider.ReloadAsync();
        Assert.True(unchanged.Success);
        Assert.False(unchanged.Changed);

        TlsTestCertificates.WritePfx(second, certPath);
        var rotated = await provider.ReloadAsync();
        Assert.True(rotated.Success);
        Assert.True(rotated.Changed);
        Assert.Equal(second.Thumbprint, provider.GetCurrentMaterial()!.Certificate.Thumbprint);
        Assert.Equal(originalThumbprint, originalMaterial.Certificate.Thumbprint);
        Assert.Single(reporter.RotationSuccesses);

        File.WriteAllText(certPath, "invalid certificate bytes");
        var failed = await provider.ReloadAsync();
        Assert.False(failed.Success);
        Assert.Equal("TLS_CERTIFICATE_LOAD_FAILED", failed.FailureCode);
        Assert.Equal(second.Thumbprint, provider.GetCurrentMaterial()!.Certificate.Thumbprint);
        Assert.Single(reporter.RotationFailures);

        File.Delete(certPath);
        var missing = await provider.ReloadAsync();
        Assert.False(missing.Success);
        Assert.Equal("TLS_CERTIFICATE_FILE_UNAVAILABLE", missing.FailureCode);

        provider.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await provider.ReloadAsync());
    }

    [Fact]
    public async Task ReloadAsync_UnchangedButExpiredActiveCertificate_Fails()
    {
        using var directory = new TemporaryDirectory();
        using var root = TlsTestCertificates.CreateRoot();
        using var certificate = TlsTestCertificates.CreateLeaf(
            root,
            TlsTestCertificates.AddDefaultSan,
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(5));
        var certPath = directory.File("server.pfx");
        TlsTestCertificates.WritePfx(certificate, certPath);
        var reporter = new RecordingTlsEventReporter();
        var timeProvider = new UnitTestTimeProvider(DateTimeOffset.UtcNow);
        var options = new TlsOptions
        {
            Enabled = true,
            CertificatePath = certPath,
            CertificatePassword = TlsTestCertificates.Password,
        };
        using var provider = new TlsCertificateProvider(
            options,
            reporter,
            NullLogger<TlsCertificateProvider>.Instance,
            new TlsCertificateLoader(timeProvider));

        timeProvider.Advance(TimeSpan.FromDays(10));
        var result = await provider.ReloadAsync();

        Assert.False(result.Success);
        Assert.Equal("TLS_CERTIFICATE_EXPIRED", result.FailureCode);
        Assert.Single(reporter.RotationFailures);
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        using var directory = new TemporaryDirectory();
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var certPath = directory.File("server.pfx");
            TlsTestCertificates.WritePfx(certificate, certPath);
            var provider = new TlsCertificateProvider(
                new TlsOptions
                {
                    Enabled = true,
                    CertificatePath = certPath,
                    CertificatePassword = TlsTestCertificates.Password,
                },
                new RecordingTlsEventReporter(),
                NullLogger<TlsCertificateProvider>.Instance,
                new TlsCertificateLoader(handshakeProbe: (_, _) => true));

            provider.Dispose();
            provider.Dispose();

            Assert.Null(provider.GetCurrentMaterial());
        }
    }
}

public sealed class TlsCertificateRotationServiceTests
{
    [Fact]
    public async Task ExecuteAsync_WatchesFileAndTimer_RotatesCertificateAndStops()
    {
        using var directory = new TemporaryDirectory();
        using var root = TlsTestCertificates.CreateRoot();
        using var first = TlsTestCertificates.CreateLeaf(
            root,
            TlsTestCertificates.AddDefaultSan);
        using var second = TlsTestCertificates.CreateLeaf(
            root,
            TlsTestCertificates.AddDefaultSan,
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(50));
        var certPath = directory.File("server.pfx");
        TlsTestCertificates.WritePfx(first, certPath);
        var reporter = new RecordingTlsEventReporter();
        var options = new TlsOptions
        {
            Enabled = true,
            CertificatePath = certPath,
            CertificatePassword = TlsTestCertificates.Password,
            CertificateRotationCheckIntervalSeconds = 1,
        };
        using var provider = new TlsCertificateProvider(
            options,
            reporter,
            NullLogger<TlsCertificateProvider>.Instance,
            new TlsCertificateLoader(handshakeProbe: (_, _) => true));
        var service = new TlsCertificateRotationService(
            provider,
            options,
            NullLogger<TlsCertificateRotationService>.Instance);

        await service.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(1300);
            TlsTestCertificates.WritePfx(second, certPath);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline
                && !string.Equals(provider.GetCurrentMaterial()!.Certificate.Thumbprint, second.Thumbprint, StringComparison.Ordinal))
            {
                await Task.Delay(100);
            }

            Assert.Equal(second.Thumbprint, provider.GetCurrentMaterial()!.Certificate.Thumbprint);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ExecuteAsync_Disabled_CompletesImmediately()
    {
        using var provider = new TlsCertificateProvider(
            new TlsOptions { Enabled = false },
            new RecordingTlsEventReporter(),
            NullLogger<TlsCertificateProvider>.Instance);
        var service = new TlsCertificateRotationService(
            provider,
            new TlsOptions { Enabled = false },
            NullLogger<TlsCertificateRotationService>.Instance);

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        var provider = new TlsCertificateProvider(
            new TlsOptions { Enabled = false },
            new RecordingTlsEventReporter(),
            NullLogger<TlsCertificateProvider>.Instance);
        var options = new TlsOptions();
        var logger = NullLogger<TlsCertificateRotationService>.Instance;

        Assert.Throws<ArgumentNullException>(() => new TlsCertificateRotationService(null!, options, logger));
        Assert.Throws<ArgumentNullException>(() => new TlsCertificateRotationService(provider, null!, logger));
        Assert.Throws<ArgumentNullException>(() => new TlsCertificateRotationService(provider, options, null!));
        provider.Dispose();
    }
}

public sealed class TlsConfigurationTests
{
    [Fact]
    public void BindTlsOptions_ValidSection_BindsAndValidates()
    {
        using var directory = new TemporaryDirectory();
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var certPath = directory.File("server.pfx");
            TlsTestCertificates.WritePfx(certificate, certPath);
            var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Security:Tls:Enabled"] = "true",
                    ["Security:Tls:CertificatePath"] = certPath,
                    ["Security:Tls:CertificatePassword"] = TlsTestCertificates.Password,
                    ["Security:Tls:Protocols:0"] = "Tls12",
                    ["Security:Tls:AllowedThumbprints:0"] = certificate.Thumbprint,
                    ["Security:Tls:CertificateRotationCheckIntervalSeconds"] = "5",
                })
                .Build();

            var options = TlsConfiguration.BindTlsOptions(configuration);

            Assert.True(options.Enabled);
            Assert.Equal(certPath, options.CertificatePath);
            Assert.Equal(["Tls12"], options.Protocols);
            Assert.Equal([certificate.Thumbprint], options.AllowedThumbprints);
            Assert.Equal(5, options.CertificateRotationCheckIntervalSeconds);
        }
    }

    [Fact]
    public void BindTlsOptions_InvalidSection_Throws()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Security:Tls:Enabled"] = "true",
                ["Security:Tls:CertificatePath"] = "/missing/certificate.pfx",
            })
            .Build();

        Assert.Throws<InvalidOperationException>(() => TlsConfiguration.BindTlsOptions(configuration));
    }

    [Fact]
    public async Task AddSecurityTls_RegistersServicesAndHostedRotationWhenRequested()
    {
        using var directory = new TemporaryDirectory();
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var certPath = directory.File("server.pfx");
            TlsTestCertificates.WritePfx(certificate, certPath);
            var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Security:Tls:Enabled"] = "true",
                    ["Security:Tls:CertificatePath"] = certPath,
                    ["Security:Tls:CertificatePassword"] = TlsTestCertificates.Password,
                    ["Security:Tls:CertificateRotationCheckIntervalSeconds"] = "60",
                })
                .Build();
            var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
            services.AddSingleton<IAuditEventWriter>(new NoOpAuditWriter());
            services.AddSingleton<IAlertEventStore>(new NoOpAlertStore());
            services.AddLogging();

            var returned = services.AddSecurityTls(configuration);

            Assert.Same(services, returned);
            Assert.Contains(
                services,
                descriptor => descriptor.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
                    && descriptor.ImplementationType == typeof(TlsCertificateRotationService));
            using var provider = services.BuildServiceProvider();
            Assert.IsType<TlsCertificateProvider>(provider.GetRequiredService<ITlsCertificateProvider>());
            Assert.IsType<TlsCertificateProvider>(provider.GetRequiredService<TlsCertificateProvider>());
            Assert.IsType<TlsEventReporter>(provider.GetRequiredService<ITlsEventReporter>());
            Assert.IsType<TlsCertificateValidator>(provider.GetRequiredService<ITlsCertificateValidator>());
            Assert.NotNull(provider.GetRequiredService<TlsOptions>());
        }
    }

    [Fact]
    public void AddSecurityTls_WithoutRotationService_DoesNotRegisterHostedService()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Security:Tls:Enabled"] = "false",
            })
            .Build();
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();

        services.AddSecurityTls(configuration, includeRotationService: false);

        Assert.DoesNotContain(
            services,
            descriptor => descriptor.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService));
        Assert.Throws<ArgumentNullException>(() => TlsConfiguration.AddSecurityTls(null!, configuration));
        Assert.Throws<ArgumentNullException>(() => TlsConfiguration.BindTlsOptions(null!));
    }

    private sealed class NoOpAuditWriter : IAuditEventWriter
    {
        public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NoOpAlertStore : IAlertEventStore
    {
        public Task<AlertEventRecord?> TryWriteAsync(
            AlertEventWriteRequest request,
            TimeSpan cooldown,
            CancellationToken cancellationToken)
            => Task.FromResult<AlertEventRecord?>(null);

        public Task<AlertEventQueryResult> QueryAsync(AlertEventQuery query, CancellationToken cancellationToken)
            => Task.FromResult(new AlertEventQueryResult([], 0));
    }
}
