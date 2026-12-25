using ImagingFlow.Gateway.Backup;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.UnitTests.Backup;

public sealed class BackupServiceTests
{
    private const string SecretPassword = "SuperSecret-Password-123";
    private const string SecretConnectionString =
        "Host=db.internal;Port=5432;Database=imagingflow;Username=gateway;Password=" + SecretPassword;

    [Fact]
    public async Task CreateBackup_WritesManifestWithHashesAndNoSecrets()
    {
        using var temp = new TempDirectory();
        var backupRoot = Path.Combine(temp.Path, "backups");
        var configuration = BuildConfiguration(temp.Path);
        var probe = new FakeDatabaseProbe
        {
            State = new BackupDatabaseState(true, "20261222_M4T4"),
        };
        BackupProcessRequest? captured = null;
        var runner = new RecordingProcessRunner(request =>
        {
            captured = request;
            var fileIndex = request.Arguments.ToList().IndexOf("--file");
            var dumpPath = request.Arguments[fileIndex + 1];
            File.WriteAllBytes(dumpPath, [1, 2, 3, 4, 5]);
            return Task.FromResult(new BackupProcessResult(0, string.Empty, string.Empty));
        });
        var service = CreateBackupService(backupRoot, configuration, probe, runner);

        var result = await service.CreateBackupAsync(CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.Backup);
        var manifestPath = Path.Combine(result.Backup!.BackupPath, BackupLayout.ManifestFileName);
        var parsedManifest = BackupManifestJson.Deserialize(await File.ReadAllTextAsync(manifestPath));
        Assert.NotNull(parsedManifest);
        Assert.Equal(BackupManifest.CurrentFormat, parsedManifest!.Format);
        Assert.Equal("20261222_M4T4", parsedManifest.MigrationVersion);
        Assert.Equal(2, parsedManifest.Files.Count);
        foreach (var file in parsedManifest.Files)
        {
            var filePath = Path.Combine(result.Backup.BackupPath, file.FileName);
            Assert.True(File.Exists(filePath), file.FileName);
            Assert.Equal(BackupFileHasher.ComputeSha256(filePath), file.Sha256);
            Assert.Equal(new FileInfo(filePath).Length, file.SizeBytes);
        }

        Assert.Contains(BackupLayout.ExcludedDataProtectionKeyRing, parsedManifest.ExcludedItems);
        Assert.Contains(BackupLayout.ExcludedDeidentMappingData, parsedManifest.ExcludedItems);
        Assert.Contains(BackupLayout.ExcludedResearchMappingKey, parsedManifest.ExcludedItems);
        var configJson = await File.ReadAllTextAsync(
            Path.Combine(result.Backup.BackupPath, BackupLayout.ConfigFileName));
        Assert.DoesNotContain(SecretPassword, configJson, StringComparison.Ordinal);
        Assert.DoesNotContain("db.internal", configJson, StringComparison.Ordinal);

        Assert.NotNull(captured);
        Assert.Equal("pg_dump", captured!.ExecutablePath);
        Assert.Contains("--format=custom", captured.Arguments);
        Assert.Contains("--exclude-table-data=public.deident_mapping", captured.Arguments);
        Assert.Equal("db.internal", captured.EnvironmentVariables["PGHOST"]);
        Assert.Equal("5432", captured.EnvironmentVariables["PGPORT"]);
        Assert.Equal("imagingflow", captured.EnvironmentVariables["PGDATABASE"]);
        Assert.Equal("gateway", captured.EnvironmentVariables["PGUSER"]);
        Assert.Equal(SecretPassword, captured.EnvironmentVariables["PGPASSWORD"]);
        Assert.DoesNotContain(captured.Arguments, argument => argument.Contains(SecretPassword, StringComparison.Ordinal));
    }

    [Fact]
    public async Task CreateBackup_DumpFailure_CleansPartialDirectory()
    {
        using var temp = new TempDirectory();
        var backupRoot = Path.Combine(temp.Path, "backups");
        var probe = new FakeDatabaseProbe();
        var runner = new RecordingProcessRunner(_ =>
            Task.FromResult(new BackupProcessResult(1, string.Empty, "boom")));
        var service = CreateBackupService(backupRoot, BuildConfiguration(temp.Path), probe, runner);

        var result = await service.CreateBackupAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(BackupErrorCodes.BackupProcessFailed, result.ErrorCode);
        Assert.True(!Directory.Exists(backupRoot) || Directory.GetDirectories(backupRoot).Length == 0);
    }

    [Fact]
    public async Task CreateBackup_Timeout_ReturnsTimeoutCode()
    {
        using var temp = new TempDirectory();
        var backupRoot = Path.Combine(temp.Path, "backups");
        var runner = new RecordingProcessRunner(_ => throw new TimeoutException("timeout"));
        var service = CreateBackupService(backupRoot, BuildConfiguration(temp.Path), new FakeDatabaseProbe(), runner);

        var result = await service.CreateBackupAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(BackupErrorCodes.BackupTimeout, result.ErrorCode);
    }

    [Fact]
    public void BackupPostgresEnvironment_MapsConnectionString()
    {
        var environment = BackupPostgresEnvironment.FromConnectionString(
            "Server=127.0.0.1;Port=6543;Database=gw;User ID=admin;Password=p@ss;Pooling=false");

        Assert.Equal("127.0.0.1", environment["PGHOST"]);
        Assert.Equal("6543", environment["PGPORT"]);
        Assert.Equal("gw", environment["PGDATABASE"]);
        Assert.Equal("admin", environment["PGUSER"]);
        Assert.Equal("p@ss", environment["PGPASSWORD"]);
    }

    private static BackupService CreateBackupService(
        string backupRoot,
        IConfiguration configuration,
        IBackupDatabaseProbe probe,
        IBackupProcessRunner runner)
    {
        var timeProvider = new FixedTimeProvider(new DateTimeOffset(2026, 12, 23, 1, 2, 3, TimeSpan.Zero));
        var exportService = new ConfigExportService(configuration, timeProvider);
        return new BackupService(
            exportService,
            probe,
            runner,
            new BackupOptions
            {
                BackupRootPath = backupRoot,
                PgDumpExecutablePath = "pg_dump",
                PgRestoreExecutablePath = "pg_restore",
                ProcessTimeoutSeconds = 5,
            },
            new DatabaseOptions { ConnectionString = SecretConnectionString },
            timeProvider,
            NullLogger<BackupService>.Instance);
    }

    private static IConfiguration BuildConfiguration(string dataRootPath) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:ConnectionString"] = SecretConnectionString,
                ["Gateway:DataRootPath"] = dataRootPath,
                ["Auth:BootstrapAdminUser"] = "admin",
                ["Auth:BootstrapAdminPasswordHash"] = "hash-secret",
            })
            .Build();

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingProcessRunner(
        Func<BackupProcessRequest, Task<BackupProcessResult>> handler) : IBackupProcessRunner
    {
        public List<BackupProcessRequest> Requests { get; } = [];

        public Task<BackupProcessResult> RunAsync(
            BackupProcessRequest request,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return handler(request);
        }
    }

    private sealed class FakeDatabaseProbe : IBackupDatabaseProbe
    {
        public BackupDatabaseState State { get; set; } = new(true, "20261222_M4T4");

        public IReadOnlyList<BackupObjectIndexEntry> Index { get; set; } = [];

        public int InspectCalls { get; private set; }

        public Task<BackupDatabaseState> InspectAsync(CancellationToken cancellationToken)
        {
            InspectCalls++;
            return Task.FromResult(State);
        }

        public Task<IReadOnlyList<BackupObjectIndexEntry>> ListObjectIndexAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(Index);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "imagingflow-t5-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }
    }
}
