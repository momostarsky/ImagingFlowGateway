using System.Text;
using ImagingFlow.Gateway.Backup;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.UnitTests.Backup;

public sealed class RestoreServiceTests
{
    private const string SecretPassword = "RestoreSecret-Password";
    private const string ConnectionString =
        "Host=db.internal;Port=5432;Database=imagingflow;Username=gateway;Password=" + SecretPassword;
    private const string BackupMigration = "20261222_M4T4";
    private const string TargetMigration = "20261221_M4T3";

    [Fact]
    public async Task Restore_EmptyTargetValidBackup_ReportsConsistent()
    {
        using var temp = new TempDirectory();
        var (dataRoot, backupPath) = await PrepareBackupAsync(temp.Path);
        var relativePath = "spool/objects/ab/cd/object.dcm";
        WriteSpoolFile(dataRoot, relativePath, "dicom-bytes");
        var probe = new FakeDatabaseProbe
        {
            State = new BackupDatabaseState(true, TargetMigration),
            Index = [new BackupObjectIndexEntry(Guid.NewGuid(), relativePath, ShaFor(dataRoot, relativePath))],
        };
        var runner = new RecordingRunner(_ => Task.FromResult(new BackupProcessResult(0, string.Empty, string.Empty)));
        var service = CreateService(dataRoot, probe, runner);

        var result = await service.RestoreAsync(new RestoreRequest(backupPath, false), CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var report = result.Report!;
        Assert.Empty(report.MissingFiles);
        Assert.Empty(report.ExtraFiles);
        Assert.Empty(report.ChecksumMismatches);
        Assert.Equal(TargetMigration, report.TargetMigrationBefore);
        Assert.Equal(BackupMigration, report.BackupMigrationVersion);
        Assert.Single(runner.Requests);
        var request = runner.Requests[0];
        Assert.Equal("pg_restore", request.ExecutablePath);
        Assert.Contains("--clean", request.Arguments);
        Assert.Contains("--if-exists", request.Arguments);
        Assert.Contains("--exit-on-error", request.Arguments);
        Assert.Contains("imagingflow", request.Arguments);
        Assert.Equal(SecretPassword, request.EnvironmentVariables["PGPASSWORD"]);
        Assert.DoesNotContain(request.Arguments, arg => arg.Contains(SecretPassword, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Restore_ReportsMissingExtraAndChecksumMismatchWithoutDeleting()
    {
        using var temp = new TempDirectory();
        var (dataRoot, backupPath) = await PrepareBackupAsync(temp.Path);
        var missingPath = "spool/objects/00/00/missing.dcm";
        var mismatchPath = "spool/objects/11/11/mismatch.dcm";
        var extraPath = "spool/objects/22/22/extra.dcm";
        WriteSpoolFile(dataRoot, mismatchPath, "actual");
        WriteSpoolFile(dataRoot, extraPath, "orphan");
        var probe = new FakeDatabaseProbe
        {
            State = new BackupDatabaseState(true, TargetMigration),
            Index =
            [
                new BackupObjectIndexEntry(Guid.NewGuid(), missingPath, new string('a', 64)),
                new BackupObjectIndexEntry(Guid.NewGuid(), mismatchPath, new string('b', 64)),
            ],
        };
        var runner = new RecordingRunner(_ => Task.FromResult(new BackupProcessResult(0, string.Empty, string.Empty)));
        var service = CreateService(dataRoot, probe, runner);

        var result = await service.RestoreAsync(new RestoreRequest(backupPath, false), CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal([missingPath], result.Report!.MissingFiles);
        Assert.Equal([extraPath], result.Report.ExtraFiles);
        Assert.Equal([mismatchPath], result.Report.ChecksumMismatches);
        Assert.True(File.Exists(Path.Combine(dataRoot, extraPath)));
    }

    [Fact]
    public async Task Restore_NonEmptyTargetWithoutForce_IsRejected()
    {
        using var temp = new TempDirectory();
        var (dataRoot, backupPath) = await PrepareBackupAsync(temp.Path);
        var probe = new FakeDatabaseProbe
        {
            State = new BackupDatabaseState(false, TargetMigration),
        };
        var runner = new RecordingRunner(_ => throw new InvalidOperationException("不得执行恢复"));
        var service = CreateService(dataRoot, probe, runner);

        var result = await service.RestoreAsync(new RestoreRequest(backupPath, false), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(BackupErrorCodes.RestoreTargetNotEmpty, result.ErrorCode);
        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task Restore_NonEmptyTargetWithForce_Succeeds()
    {
        using var temp = new TempDirectory();
        var (dataRoot, backupPath) = await PrepareBackupAsync(temp.Path);
        var probe = new FakeDatabaseProbe
        {
            State = new BackupDatabaseState(false, TargetMigration),
        };
        var runner = new RecordingRunner(_ => Task.FromResult(new BackupProcessResult(0, string.Empty, string.Empty)));
        var service = CreateService(dataRoot, probe, runner);

        var result = await service.RestoreAsync(new RestoreRequest(backupPath, true), CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.True(result.Report!.Force);
        Assert.Single(runner.Requests);
    }

    [Fact]
    public async Task Restore_TargetMigrationNewer_IsRejectedEvenWithForce()
    {
        using var temp = new TempDirectory();
        var (dataRoot, backupPath) = await PrepareBackupAsync(temp.Path);
        var probe = new FakeDatabaseProbe
        {
            State = new BackupDatabaseState(true, "20261223_M4T5"),
        };
        var runner = new RecordingRunner(_ => throw new InvalidOperationException("不得执行恢复"));
        var service = CreateService(dataRoot, probe, runner);

        var result = await service.RestoreAsync(new RestoreRequest(backupPath, true), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(BackupErrorCodes.RestoreMigrationIncompatible, result.ErrorCode);
        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task Restore_MissingSpoolPath_IsRejected()
    {
        using var temp = new TempDirectory();
        var (dataRoot, backupPath) = await PrepareBackupAsync(temp.Path);
        Directory.Delete(Path.Combine(dataRoot, "spool"), recursive: true);
        var probe = new FakeDatabaseProbe
        {
            State = new BackupDatabaseState(true, TargetMigration),
        };
        var runner = new RecordingRunner(_ => throw new InvalidOperationException("不得执行恢复"));
        var service = CreateService(dataRoot, probe, runner);

        var result = await service.RestoreAsync(new RestoreRequest(backupPath, false), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(BackupErrorCodes.RestoreSpoolNotWritable, result.ErrorCode);
        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task Restore_TamperedBackupFile_HashCheckFails()
    {
        using var temp = new TempDirectory();
        var (dataRoot, backupPath) = await PrepareBackupAsync(temp.Path);
        await File.AppendAllTextAsync(
            Path.Combine(backupPath, BackupLayout.DatabaseFileName),
            "tampered");
        var probe = new FakeDatabaseProbe
        {
            State = new BackupDatabaseState(true, TargetMigration),
        };
        var runner = new RecordingRunner(_ => throw new InvalidOperationException("不得执行恢复"));
        var service = CreateService(dataRoot, probe, runner);

        var result = await service.RestoreAsync(new RestoreRequest(backupPath, false), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(BackupErrorCodes.RestoreIntegrityFailed, result.ErrorCode);
        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task Restore_MissingBackupDirectory_IsRejected()
    {
        using var temp = new TempDirectory();
        var dataRoot = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(Path.Combine(dataRoot, "spool"));
        var probe = new FakeDatabaseProbe();
        var runner = new RecordingRunner(_ => Task.FromResult(new BackupProcessResult(0, string.Empty, string.Empty)));
        var service = CreateService(dataRoot, probe, runner);

        var result = await service.RestoreAsync(
            new RestoreRequest(Path.Combine(temp.Path, "not-exists"), false),
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(BackupErrorCodes.RestoreBackupNotFound, result.ErrorCode);
    }

    [Fact]
    public async Task Restore_InvalidManifest_IsRejected()
    {
        using var temp = new TempDirectory();
        var (dataRoot, backupPath) = await PrepareBackupAsync(temp.Path);
        await File.WriteAllTextAsync(
            Path.Combine(backupPath, BackupLayout.ManifestFileName),
            "{\"format\":\"imagingflow.backup.v1\",\"unknown\":true}");
        var probe = new FakeDatabaseProbe();
        var runner = new RecordingRunner(_ => Task.FromResult(new BackupProcessResult(0, string.Empty, string.Empty)));
        var service = CreateService(dataRoot, probe, runner);

        var result = await service.RestoreAsync(new RestoreRequest(backupPath, false), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(BackupErrorCodes.RestoreManifestInvalid, result.ErrorCode);
    }

    [Fact]
    public async Task Restore_ProcessFailure_ReturnsProcessFailed()
    {
        using var temp = new TempDirectory();
        var (dataRoot, backupPath) = await PrepareBackupAsync(temp.Path);
        var probe = new FakeDatabaseProbe
        {
            State = new BackupDatabaseState(true, TargetMigration),
        };
        var runner = new RecordingRunner(_ =>
            Task.FromResult(new BackupProcessResult(1, string.Empty, "restore failed")));
        var service = CreateService(dataRoot, probe, runner);

        var result = await service.RestoreAsync(new RestoreRequest(backupPath, false), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(BackupErrorCodes.RestoreProcessFailed, result.ErrorCode);
    }

    [Theory]
    [InlineData(null, "20261222_M4T4", false)]
    [InlineData("20261222_M4T4", "20261222_M4T4", false)]
    [InlineData("20261221_M4T3", "20261222_M4T4", false)]
    [InlineData("20261223_M4T5", "20261222_M4T4", true)]
    [InlineData("20261223_M4T5", null, true)]
    public void IsMigrationIncompatible_ComparesOrdinalVersion(
        string? target,
        string? backup,
        bool expected)
    {
        Assert.Equal(expected, RestoreService.IsMigrationIncompatible(target, backup));
    }

    private static RestoreService CreateService(
        string dataRoot,
        IBackupDatabaseProbe probe,
        IBackupProcessRunner runner) =>
        new(
            probe,
            runner,
            new BackupOptions
            {
                BackupRootPath = Path.Combine(dataRoot, "backups"),
                PgDumpExecutablePath = "pg_dump",
                PgRestoreExecutablePath = "pg_restore",
                ProcessTimeoutSeconds = 5,
            },
            new DatabaseOptions { ConnectionString = ConnectionString },
            new GatewayOptions { DataRootPath = dataRoot },
            NullLogger<RestoreService>.Instance);

    private static async Task<(string DataRoot, string BackupPath)> PrepareBackupAsync(string tempRoot)
    {
        var dataRoot = Path.Combine(tempRoot, "data");
        Directory.CreateDirectory(Path.Combine(dataRoot, "spool", "objects"));
        var backupRoot = Path.Combine(tempRoot, "backups");
        var backupPath = Path.Combine(backupRoot, "20261223T000000Z-abc");
        Directory.CreateDirectory(backupPath);
        await File.WriteAllTextAsync(
            Path.Combine(backupPath, BackupLayout.DatabaseFileName),
            "PGDMP-fake-database-dump");
        await File.WriteAllTextAsync(
            Path.Combine(backupPath, BackupLayout.ConfigFileName),
            "{\"schemaVersion\":1}");
        var manifest = new BackupManifest
        {
            CreatedAt = new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero),
            ApplicationVersion = "1.0.0",
            MigrationVersion = BackupMigration,
            Files =
            [
                BuildEntry(backupPath, BackupLayout.DatabaseFileName),
                BuildEntry(backupPath, BackupLayout.ConfigFileName),
            ],
            ExcludedItems = BackupLayout.ExcludedItems.ToList(),
        };
        await File.WriteAllTextAsync(
            Path.Combine(backupPath, BackupLayout.ManifestFileName),
            BackupManifestJson.Serialize(manifest));

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:ConnectionString"] = ConnectionString,
                ["Gateway:DataRootPath"] = dataRoot,
            })
            .Build();
        var export = new ConfigExportService(configuration);
        Assert.NotEmpty(export.Export().RedactedSecrets!);
        return (dataRoot, backupPath);
    }

    private static BackupFileEntry BuildEntry(string backupPath, string fileName)
    {
        var fullPath = Path.Combine(backupPath, fileName);
        return new BackupFileEntry
        {
            FileName = fileName,
            Sha256 = BackupFileHasher.ComputeSha256(fullPath),
            SizeBytes = new FileInfo(fullPath).Length,
        };
    }

    private static void WriteSpoolFile(string dataRoot, string relativePath, string content)
    {
        var fullPath = Path.Combine(dataRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content, Encoding.UTF8);
    }

    private static string ShaFor(string dataRoot, string relativePath)
    {
        var fullPath = Path.Combine(dataRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        return BackupFileHasher.ComputeSha256(fullPath);
    }

    private sealed class RecordingRunner(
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
        public BackupDatabaseState State { get; set; } = new(true, TargetMigration);

        public IReadOnlyList<BackupObjectIndexEntry> Index { get; set; } = [];

        public Task<BackupDatabaseState> InspectAsync(CancellationToken cancellationToken) =>
            Task.FromResult(State);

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
