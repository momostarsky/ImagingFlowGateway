using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Hosting;
using ImagingFlow.Gateway.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ImagingFlow.Gateway.UnitTests.Diagnostics;

public sealed class BundleBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 8, 30, 0, TimeSpan.Zero);

    private static readonly string[] ExpectedEntries =
    [
        "configuration.json",
        "database.json",
        "health.json",
        "license.json",
        "log-summary.json",
        "manifest.json",
        "metrics.json",
        "version.json",
    ];

    [Fact]
    public async Task BuildAsync_CleanEnvironment_CreatesZipWithManifestAndAuditsSuccess()
    {
        var dataRoot = CreateTempDirectory("bundle-clean");
        try
        {
            var logsDirectory = Directory.CreateDirectory(Path.Combine(dataRoot, "logs")).FullName;
            await File.WriteAllTextAsync(
                Path.Combine(logsDirectory, "gateway.log"),
                "{\"timestamp\":\"2026-12-23T08:29:00Z\",\"level\":\"warning\",\"errorCode\":\"GW_TIMEOUT\"}\n" +
                "2026-12-23 [error] delivery failed errorCode=GW_DELIVERY_FAILED\n");
            var audit = new RecordingAuditWriter();
            var builder = CreateBuilder(
                dataRoot,
                new Dictionary<string, string?>
                {
                    ["Gateway:EnvironmentName"] = "Test",
                    ["Api:ListenUrl"] = "http://127.0.0.1:5080",
                    ["Database:ConnectionString"] = "Host=db;Database=gateway;Username=gw;Password=super-secret",
                    ["Custom:PatientName"] = "DOE^JOHN",
                },
                audit);

            var result = await builder.BuildAsync("admin", CancellationToken.None);

            Assert.False(result.Blocked);
            Assert.Empty(result.Findings);
            var archive = Assert.IsType<DiagnosticsBundleArchive>(result.Archive);
            Assert.Equal($"diagnostics-{result.BundleId:N}.zip", archive.FileName);

            byte[] zipBytes;
            using (var stream = archive.OpenRead())
            {
                zipBytes = ReadAll(stream);
            }

            archive.Dispose();
            var tempDirectory = Path.Combine(Path.GetTempPath(), $"ifgw-diagnostics-{result.BundleId:N}");
            Assert.False(Directory.Exists(tempDirectory));
            archive.Dispose();

            using var zip = OpenZip(zipBytes);
            Assert.Equal(
                ExpectedEntries,
                zip.Entries.Select(entry => entry.FullName).OrderBy(name => name, StringComparer.Ordinal));

            foreach (var entry in zip.Entries)
            {
                var bytes = ReadEntry(entry);
                Assert.Empty(SensitiveDataScanner.ScanFileBytes(entry.FullName, bytes));
                var text = Encoding.UTF8.GetString(bytes);
                Assert.DoesNotContain("DOE^JOHN", text, StringComparison.Ordinal);
                Assert.DoesNotContain("super-secret", text, StringComparison.Ordinal);
            }

            using var manifest = JsonDocument.Parse(ReadZipText(zip, "manifest.json"));
            var root = manifest.RootElement;
            Assert.Equal(result.BundleId, root.GetProperty("bundleId").GetGuid());
            Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
            Assert.Equal(Now, root.GetProperty("generatedAt").GetDateTimeOffset());
            var manifestFiles = root.GetProperty("files").EnumerateArray().ToArray();
            Assert.Equal(7, manifestFiles.Length);
            foreach (var file in manifestFiles)
            {
                var path = file.GetProperty("path").GetString()!;
                var entry = zip.GetEntry(path);
                Assert.NotNull(entry);
                var bytes = ReadEntry(entry!);
                Assert.Equal(bytes.LongLength, file.GetProperty("sizeBytes").GetInt64());
                Assert.Equal(
                    Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                    file.GetProperty("sha256").GetString());
            }

            var logSummaryText = ReadZipText(zip, "log-summary.json");
            using var logSummary = JsonDocument.Parse(logSummaryText);
            Assert.Equal(2, logSummary.RootElement.GetProperty("totalEntries").GetInt32());
            Assert.Equal(
                1,
                logSummary.RootElement.GetProperty("errorCodes").GetProperty("GW_TIMEOUT").GetInt32());
            Assert.Equal(
                1,
                logSummary.RootElement.GetProperty("errorCodes").GetProperty("GW_DELIVERY_FAILED").GetInt32());
            Assert.DoesNotContain("delivery failed", logSummaryText, StringComparison.Ordinal);

            var configurationText = ReadZipText(zip, "configuration.json");
            using var configuration = JsonDocument.Parse(configurationText);
            var configurationKeys = configuration.RootElement
                .GetProperty("entries")
                .EnumerateArray()
                .Select(entry => entry.GetProperty("key").GetString())
                .ToArray();
            Assert.Contains("Database:ConnectionString", configurationKeys);
            Assert.DoesNotContain("Custom:PatientName", configurationKeys);
            Assert.DoesNotContain("super-secret", configurationText, StringComparison.Ordinal);

            var auditEntry = Assert.Single(audit.Entries);
            Assert.Equal("admin", auditEntry.Actor);
            Assert.Equal(DiagnosticsAuditActions.BundleExported, auditEntry.Action);
            Assert.Equal(DiagnosticsAuditActions.Resource, auditEntry.Resource);
            Assert.Equal(AuditOutcome.Success, auditEntry.Outcome);
            Assert.Equal(Now, auditEntry.Timestamp);
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    [Fact]
    public async Task BuildAsync_ConfigurationPhi_BlocksExportAndAuditsDenied()
    {
        var dataRoot = CreateTempDirectory("bundle-config-phi");
        try
        {
            var audit = new RecordingAuditWriter();
            var builder = CreateBuilder(
                dataRoot,
                new Dictionary<string, string?> { ["Gateway:EnvironmentName"] = "DOE^JOHN" },
                audit);

            var result = await builder.BuildAsync("admin", CancellationToken.None);

            Assert.True(result.Blocked);
            Assert.Null(result.Archive);
            Assert.Contains(
                result.Findings,
                item => item.File == "configuration.json" && item.Category == SensitiveCategories.Phi);
            Assert.DoesNotContain(
                "DOE^JOHN",
                string.Join("|", result.Findings.Select(item => $"{item.File}:{item.Category}")),
                StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(Path.GetTempPath(), $"ifgw-diagnostics-{result.BundleId:N}")));

            var auditEntry = Assert.Single(audit.Entries);
            Assert.Equal(DiagnosticsAuditActions.BundleBlocked, auditEntry.Action);
            Assert.Equal(DiagnosticsAuditActions.Resource, auditEntry.Resource);
            Assert.Equal(AuditOutcome.Denied, auditEntry.Outcome);
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    [Fact]
    public async Task BuildAsync_SyntheticPhiAndSecretLogs_BlocksAndUsesAnonymousLabels()
    {
        var dataRoot = CreateTempDirectory("bundle-log-phi");
        try
        {
            var logsDirectory = Directory.CreateDirectory(Path.Combine(dataRoot, "logs")).FullName;
            await File.WriteAllTextAsync(
                Path.Combine(logsDirectory, "patient-export.log"),
                "2026-12-23 [error] patientId=12345 lookup failed\n" +
                "2026-12-23 [warn] password=SuperSecret\n");
            var audit = new RecordingAuditWriter();
            var builder = CreateBuilder(dataRoot, new Dictionary<string, string?>(), audit);

            var result = await builder.BuildAsync("admin", CancellationToken.None);

            Assert.True(result.Blocked);
            Assert.Null(result.Archive);
            Assert.Contains(
                result.Findings,
                item => item.File == "logs/log-001.log" && item.Category == SensitiveCategories.Phi);
            Assert.Contains(
                result.Findings,
                item => item.File == "logs/log-001.log" && item.Category == SensitiveCategories.TokenOrSecret);
            Assert.DoesNotContain(result.Findings, item => item.File.Contains("patient-export.log", StringComparison.Ordinal));
            Assert.False(Directory.Exists(Path.Combine(Path.GetTempPath(), $"ifgw-diagnostics-{result.BundleId:N}")));

            var auditEntry = Assert.Single(audit.Entries);
            Assert.Equal(DiagnosticsAuditActions.BundleBlocked, auditEntry.Action);
            Assert.Equal(AuditOutcome.Denied, auditEntry.Outcome);
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    [Fact]
    public async Task BuildAsync_FailingSources_DegradesSafelyWithoutLeakingMessages()
    {
        var dataRoot = CreateTempDirectory("bundle-degrade");
        try
        {
            var audit = new RecordingAuditWriter();
            var builder = CreateBuilder(
                dataRoot,
                new Dictionary<string, string?>(),
                audit,
                health: new StubHealthCheckService(() => throw new InvalidOperationException("health-secret-message")),
                backup: new StubBackupDatabaseProbe(() => throw new InvalidOperationException("db-secret-message")),
                metrics: new StubMetricsDataSource(() => throw new InvalidOperationException("metrics-secret-message")),
                storage: new StubStorageVolumeStore(() => throw new InvalidOperationException("storage-secret-message")),
                cleanup: new StubCleanupProvider(() => throw new InvalidOperationException("cleanup-secret-message")));

            var result = await builder.BuildAsync("admin", CancellationToken.None);

            Assert.False(result.Blocked);
            using var archive = Assert.IsType<DiagnosticsBundleArchive>(result.Archive);
            var zipBytes = ReadAll(archive.OpenRead());
            using var zip = OpenZip(zipBytes);

            using var database = JsonDocument.Parse(ReadZipText(zip, "database.json"));
            Assert.False(database.RootElement.GetProperty("available").GetBoolean());
            Assert.False(database.RootElement.GetProperty("isEmpty").GetBoolean());

            using var health = JsonDocument.Parse(ReadZipText(zip, "health.json"));
            Assert.Equal("unknown", health.RootElement.GetProperty("status").GetString());
            Assert.Empty(health.RootElement.GetProperty("entries").EnumerateArray());

            using var metrics = JsonDocument.Parse(ReadZipText(zip, "metrics.json"));
            Assert.Equal(JsonValueKind.Null, metrics.RootElement.GetProperty("cleanupCandidates").ValueKind);
            Assert.False(metrics.RootElement.GetProperty("storage").GetProperty("available").GetBoolean());
            Assert.Equal(0d, metrics.RootElement.GetProperty("deliverySuccessRate").GetDouble());

            foreach (var entry in zip.Entries)
            {
                var text = Encoding.UTF8.GetString(ReadEntry(entry));
                Assert.DoesNotContain("secret-message", text, StringComparison.Ordinal);
            }
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    [Fact]
    public async Task BuildAsync_PopulatesSafeMetricsHealthDatabaseAndLicenseOnly()
    {
        var dataRoot = CreateTempDirectory("bundle-metrics");
        try
        {
            var audit = new RecordingAuditWriter();
            var spoolPath = Path.Combine(dataRoot, "spool");
            var healthEntries = new Dictionary<string, HealthReportEntry>(StringComparer.Ordinal)
            {
                ["database"] = new(HealthStatus.Healthy, null, TimeSpan.Zero, null, null),
                ["spool"] = new(
                    HealthStatus.Degraded,
                    "description DOE^JOHN",
                    TimeSpan.FromMilliseconds(12),
                    new InvalidOperationException("health-exception-secret"),
                    new Dictionary<string, object> { ["patient"] = "DOE^JOHN" }),
            };
            var builder = CreateBuilder(
                dataRoot,
                new Dictionary<string, string?>(),
                audit,
                health: new StubHealthCheckService(() => new HealthReport(healthEntries, TimeSpan.FromMilliseconds(20))),
                backup: new StubBackupDatabaseProbe(() => new BackupDatabaseState(false, "20261223072042_AddAlertEvents")),
                metrics: new StubMetricsDataSource(() => new ObservabilityMetricsData(
                    new Dictionary<TransferJobStatus, int>
                    {
                        [TransferJobStatus.Pending] = 2,
                        [TransferJobStatus.DeadLetter] = 1,
                    },
                    4,
                    1,
                    [1.0, 2.0],
                    new Dictionary<string, int>
                    {
                        ["CAPACITY_EXHAUSTED"] = 2,
                        ["2.25.12345678901234567890"] = 1,
                    })),
                storage: new StubStorageVolumeStore(() => new StorageVolumeSnapshot(
                    Guid.NewGuid(),
                    "/srv/secret-user/spool",
                    StorageVolumeStatus.Warning,
                    1000,
                    200,
                    300,
                    50,
                    Now,
                    Now.AddMinutes(-5))),
                cleanup: new StubCleanupProvider(() => 3),
                license: new StubLicenseService(new LicenseSnapshot(
                    LicenseState.Valid,
                    false,
                    Now.AddDays(-10),
                    Now.AddDays(30),
                    null,
                    ["batch_export_concurrency"],
                    LicenseReasonCodes.Valid)));

            var result = await builder.BuildAsync("admin", CancellationToken.None);

            Assert.False(result.Blocked);
            using var archive = Assert.IsType<DiagnosticsBundleArchive>(result.Archive);
            var zipBytes = ReadAll(archive.OpenRead());
            using var zip = OpenZip(zipBytes);

            var metricsText = ReadZipText(zip, "metrics.json");
            using var metrics = JsonDocument.Parse(metricsText);
            var metricsRoot = metrics.RootElement;
            Assert.Equal(2, metricsRoot.GetProperty("jobsByStatus").GetProperty("Pending").GetInt32());
            Assert.Equal(1, metricsRoot.GetProperty("jobsByStatus").GetProperty("DeadLetter").GetInt32());
            Assert.Equal(4, metricsRoot.GetProperty("deliveryAttemptsTotal").GetInt32());
            Assert.Equal(1, metricsRoot.GetProperty("deliveryAttemptsFailed").GetInt32());
            Assert.Equal(0.75d, metricsRoot.GetProperty("deliverySuccessRate").GetDouble());
            Assert.Equal(
                2,
                metricsRoot.GetProperty("receptionRejectedByReason").GetProperty("CAPACITY_EXHAUSTED").GetInt32());
            Assert.Equal(
                1,
                metricsRoot.GetProperty("receptionRejectedByReason").GetProperty("other").GetInt32());
            Assert.Equal(3, metricsRoot.GetProperty("cleanupCandidates").GetInt32());
            var storage = metricsRoot.GetProperty("storage");
            Assert.True(storage.GetProperty("available").GetBoolean());
            Assert.Equal("warning", storage.GetProperty("status").GetString());
            Assert.Equal(1000, storage.GetProperty("capacityBytes").GetInt64());
            Assert.Equal(200, storage.GetProperty("freeBytes").GetInt64());
            Assert.Equal(300, storage.GetProperty("spoolUsedBytes").GetInt64());
            Assert.Equal(50, storage.GetProperty("reservedBytes").GetInt64());
            Assert.DoesNotContain("/srv/secret-user/spool", metricsText, StringComparison.Ordinal);
            Assert.DoesNotContain("2.25.12345678901234567890", metricsText, StringComparison.Ordinal);

            using var database = JsonDocument.Parse(ReadZipText(zip, "database.json"));
            Assert.True(database.RootElement.GetProperty("available").GetBoolean());
            Assert.Equal("20261223072042_AddAlertEvents", database.RootElement.GetProperty("migrationVersion").GetString());

            var healthText = ReadZipText(zip, "health.json");
            using var health = JsonDocument.Parse(healthText);
            Assert.Equal("degraded", health.RootElement.GetProperty("status").GetString());
            var entries = health.RootElement.GetProperty("entries").EnumerateArray().ToArray();
            Assert.Equal(2, entries.Length);
            Assert.Equal("database", entries[0].GetProperty("name").GetString());
            Assert.Equal("healthy", entries[0].GetProperty("status").GetString());
            Assert.Equal("spool", entries[1].GetProperty("name").GetString());
            Assert.DoesNotContain("DOE^JOHN", healthText, StringComparison.Ordinal);
            Assert.DoesNotContain("health-exception-secret", healthText, StringComparison.Ordinal);

            using var license = JsonDocument.Parse(ReadZipText(zip, "license.json"));
            Assert.Equal("valid", license.RootElement.GetProperty("state").GetString());
            Assert.Equal(LicenseReasonCodes.Valid, license.RootElement.GetProperty("reasonCode").GetString());
            Assert.False(license.RootElement.GetProperty("inGracePeriod").GetBoolean());

            using var version = JsonDocument.Parse(ReadZipText(zip, "version.json"));
            Assert.Equal("Api", version.RootElement.GetProperty("hostRole").GetString());
            Assert.Equal("ImagingFlow Gateway API", version.RootElement.GetProperty("serviceName").GetString());
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    [Fact]
    public async Task BuildAsync_InvalidArguments_Throw()
    {
        var dataRoot = CreateTempDirectory("bundle-args");
        try
        {
            var audit = new RecordingAuditWriter();
            var builder = CreateBuilder(dataRoot, new Dictionary<string, string?>(), audit);
            Assert.Throws<ArgumentNullException>(() => new BundleBuilder(
                null!,
                new StubHealthCheckService(() => new HealthReport(
                    new Dictionary<string, HealthReportEntry>(StringComparer.Ordinal),
                    TimeSpan.Zero)),
                new StubLicenseService(LicenseSnapshot.Missing()),
                new StubBackupDatabaseProbe(() => new BackupDatabaseState(true, null)),
                new StubMetricsDataSource(() => new ObservabilityMetricsData(
                    new Dictionary<TransferJobStatus, int>(),
                    0,
                    0,
                    [],
                    new Dictionary<string, int>())),
                new StubStorageVolumeStore(() => null),
                new StubCleanupProvider(() => 0),
                new RecordingAuditWriter(),
                new GatewayOptions(),
                new GatewayHostDescriptor(
                    GatewayHostRole.Worker,
                    "ImagingFlow Gateway Worker",
                    new GatewayOptions(),
                    null),
                new FixedTimeProvider(Now)));

            var result = await builder.BuildAsync(" ", CancellationToken.None);
            Assert.False(result.Blocked);
            using var archive = Assert.IsType<DiagnosticsBundleArchive>(result.Archive);
            Assert.Equal("unknown", Assert.Single(audit.Entries).Actor);
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    private static BundleBuilder CreateBuilder(
        string dataRoot,
        IReadOnlyDictionary<string, string?> configurationValues,
        RecordingAuditWriter audit,
        HealthCheckService? health = null,
        IBackupDatabaseProbe? backup = null,
        IObservabilityMetricsDataSource? metrics = null,
        IStorageVolumeStore? storage = null,
        ICleanupCandidateMetricsProvider? cleanup = null,
        ILicenseService? license = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configurationValues)
            .Build();
        var options = new GatewayOptions
        {
            InstanceName = "ImagingFlow Gateway Unit Test",
            EnvironmentName = "Test",
            DataRootPath = dataRoot,
        };
        var descriptor = new GatewayHostDescriptor(
            GatewayHostRole.Api,
            "ImagingFlow Gateway API",
            options,
            new Uri("http://127.0.0.1:5080"));

        return new BundleBuilder(
            configuration,
            health ?? new StubHealthCheckService(() => new HealthReport(
                new Dictionary<string, HealthReportEntry>(StringComparer.Ordinal)
                {
                    ["database"] = new(HealthStatus.Healthy, null, TimeSpan.Zero, null, null),
                },
                TimeSpan.Zero)),
            license ?? new StubLicenseService(new LicenseSnapshot(
                LicenseState.Valid,
                false,
                Now.AddDays(-1),
                Now.AddDays(30),
                null,
                ["batch_export_concurrency"],
                LicenseReasonCodes.Valid)),
            backup ?? new StubBackupDatabaseProbe(() => new BackupDatabaseState(false, "20261223072042_AddAlertEvents")),
            metrics ?? new StubMetricsDataSource(() => new ObservabilityMetricsData(
                new Dictionary<TransferJobStatus, int> { [TransferJobStatus.Pending] = 1 },
                2,
                0,
                [0.5],
                new Dictionary<string, int>())),
            storage ?? new StubStorageVolumeStore(() => new StorageVolumeSnapshot(
                Guid.NewGuid(),
                "unused",
                StorageVolumeStatus.Normal,
                1000,
                500,
                100,
                0,
                Now,
                null)),
            cleanup ?? new StubCleanupProvider(() => 1),
            audit,
            options,
            descriptor,
            new FixedTimeProvider(Now));
    }

    private static ZipArchive OpenZip(byte[] zipBytes)
        => new(new MemoryStream(zipBytes), ZipArchiveMode.Read);

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return ReadAll(stream);
    }

    private static string ReadZipText(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        Assert.NotNull(entry);
        return Encoding.UTF8.GetString(ReadEntry(entry!));
    }

    private static string CreateTempDirectory(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingAuditWriter : IAuditEventWriter
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class StubHealthCheckService(Func<HealthReport> reportFactory) : HealthCheckService
    {
        public override Task<HealthReport> CheckHealthAsync(
            Func<HealthCheckRegistration, bool>? predicate,
            CancellationToken cancellationToken = default)
            => Task.FromResult(reportFactory());
    }

    private sealed class StubLicenseService(LicenseSnapshot snapshot) : ILicenseService
    {
        public LicenseSnapshot GetSnapshot() => snapshot;
    }

    private sealed class StubBackupDatabaseProbe(Func<BackupDatabaseState> inspect) : IBackupDatabaseProbe
    {
        public Task<BackupDatabaseState> InspectAsync(CancellationToken cancellationToken)
            => Task.FromResult(inspect());

        public Task<IReadOnlyList<BackupObjectIndexEntry>> ListObjectIndexAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<BackupObjectIndexEntry>>([]);
    }

    private sealed class StubMetricsDataSource(Func<ObservabilityMetricsData> getData) : IObservabilityMetricsDataSource
    {
        public Task<ObservabilityMetricsData> GetMetricsDataAsync(CancellationToken cancellationToken)
            => Task.FromResult(getData());
    }

    private sealed class StubStorageVolumeStore(Func<StorageVolumeSnapshot?> getSnapshot) : IStorageVolumeStore
    {
        public Task<StorageVolumeRef> EnsureVolumeAsync(string path, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task UpdateSnapshotAsync(
            Guid volumeId,
            long capacityBytes,
            long freeBytes,
            long spoolUsedBytes,
            long reservedBytes,
            StorageVolumeStatus status,
            DateTimeOffset checkedAt,
            DateTimeOffset? stateChangedAt,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<StorageVolumeSnapshot?> GetSnapshotByPathAsync(string path, CancellationToken cancellationToken)
            => Task.FromResult(getSnapshot());
    }

    private sealed class StubCleanupProvider(Func<int> getCount) : ICleanupCandidateMetricsProvider
    {
        public Task<int> GetCleanupCandidateCountAsync(DateTimeOffset now, CancellationToken cancellationToken)
            => Task.FromResult(getCount());
    }
}
