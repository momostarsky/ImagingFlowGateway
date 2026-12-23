using System.Reflection;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Backup;

public sealed record BackupResult(
    string BackupId,
    string BackupPath,
    BackupManifest Manifest);

public sealed record BackupOperationResult(
    bool IsSuccess,
    string? ErrorCode,
    string? ErrorMessage,
    BackupResult? Backup)
{
    public static BackupOperationResult Success(BackupResult backup) =>
        new(true, null, null, backup);

    public static BackupOperationResult Failure(string errorCode, string errorMessage) =>
        new(false, errorCode, errorMessage, null);
}

/// <summary>
/// 创建包含数据库逻辑备份、脱敏配置快照与清单的备份目录。
/// </summary>
public sealed partial class BackupService
{
    private readonly ConfigExportService _configExportService;
    private readonly IBackupDatabaseProbe _databaseProbe;
    private readonly IBackupProcessRunner _processRunner;
    private readonly BackupOptions _backupOptions;
    private readonly DatabaseOptions _databaseOptions;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<BackupService> _logger;

    public BackupService(
        ConfigExportService configExportService,
        IBackupDatabaseProbe databaseProbe,
        IBackupProcessRunner processRunner,
        BackupOptions backupOptions,
        DatabaseOptions databaseOptions,
        TimeProvider? timeProvider,
        ILogger<BackupService> logger)
    {
        _configExportService = configExportService ?? throw new ArgumentNullException(nameof(configExportService));
        _databaseProbe = databaseProbe ?? throw new ArgumentNullException(nameof(databaseProbe));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _backupOptions = backupOptions ?? throw new ArgumentNullException(nameof(backupOptions));
        _databaseOptions = databaseOptions ?? throw new ArgumentNullException(nameof(databaseOptions));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<BackupOperationResult> CreateBackupAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var backupId = $"{now:yyyyMMdd'T'HHmmss'Z'}-{Guid.NewGuid():N}"[..25];
        string backupRoot;
        try
        {
            backupRoot = Path.GetFullPath(_backupOptions.BackupRootPath);
        }
        catch (Exception)
        {
            return BackupOperationResult.Failure("BACKUP_FAILED", "备份根目录配置无效。");
        }

        var backupPath = Path.Combine(backupRoot, backupId);
        try
        {
            Directory.CreateDirectory(backupRoot);
            Directory.CreateDirectory(backupPath);

            var databaseState = await _databaseProbe
                .InspectAsync(cancellationToken)
                .ConfigureAwait(false);
            var dumpPath = Path.Combine(backupPath, BackupLayout.DatabaseFileName);
            var args = new List<string>
            {
                "--format=custom",
                "--no-owner",
                "--no-privileges",
                "--no-password",
                $"--exclude-table-data=public.deident_mapping",
                "--file",
                dumpPath,
            };
            var request = new BackupProcessRequest(
                _backupOptions.PgDumpExecutablePath,
                args,
                BackupPostgresEnvironment.FromConnectionString(_databaseOptions.ConnectionString));

            BackupProcessResult processResult;
            try
            {
                processResult = await _processRunner
                    .RunAsync(
                        request,
                        TimeSpan.FromSeconds(_backupOptions.ProcessTimeoutSeconds),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                CleanupPartialBackup(backupPath);
                return BackupOperationResult.Failure("BACKUP_TIMEOUT", "数据库备份进程超时。");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                CleanupPartialBackup(backupPath);
                throw;
            }
            catch (Exception exception)
            {
                LogDumpStartFailed(_logger, exception, backupId);
                CleanupPartialBackup(backupPath);
                return BackupOperationResult.Failure("BACKUP_FAILED", "数据库备份进程启动失败。");
            }

            if (processResult.ExitCode != 0 || !File.Exists(dumpPath))
            {
                LogDumpFailed(_logger, backupId, processResult.ExitCode, processResult.StandardError);
                CleanupPartialBackup(backupPath);
                return BackupOperationResult.Failure(
                    "BACKUP_PROCESS_FAILED",
                    $"数据库备份进程执行失败（退出码 {processResult.ExitCode}）。");
            }

            var snapshot = _configExportService.Export();
            var configPath = Path.Combine(backupPath, BackupLayout.ConfigFileName);
            await File.WriteAllTextAsync(
                configPath,
                GatewayConfigJson.Serialize(snapshot),
                cancellationToken).ConfigureAwait(false);

            var files = new List<BackupFileEntry>
            {
                BuildFileEntry(backupPath, BackupLayout.DatabaseFileName),
                BuildFileEntry(backupPath, BackupLayout.ConfigFileName),
            };
            var manifest = new BackupManifest
            {
                ManifestVersion = BackupManifest.CurrentManifestVersion,
                SchemaVersion = BackupManifest.CurrentSchemaVersion,
                Format = BackupManifest.CurrentFormat,
                CreatedAt = now,
                ApplicationVersion = ResolveApplicationVersion(),
                MigrationVersion = databaseState.MigrationVersion,
                DatabaseFileName = BackupLayout.DatabaseFileName,
                ConfigFileName = BackupLayout.ConfigFileName,
                Files = files,
                ExcludedItems = BackupLayout.ExcludedItems.ToList(),
            };
            var manifestPath = Path.Combine(backupPath, BackupLayout.ManifestFileName);
            await File.WriteAllTextAsync(
                manifestPath,
                BackupManifestJson.Serialize(manifest),
                cancellationToken).ConfigureAwait(false);

            LogBackupCompleted(_logger, backupId, manifest.MigrationVersion, backupPath);
            return BackupOperationResult.Success(new BackupResult(backupId, backupPath, manifest));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            CleanupPartialBackup(backupPath);
            throw;
        }
        catch (Exception exception)
        {
            LogBackupFailed(_logger, exception, backupId);
            CleanupPartialBackup(backupPath);
            return BackupOperationResult.Failure("BACKUP_FAILED", "创建备份失败。");
        }
    }

    [LoggerMessage(EventId = 4100, Level = LogLevel.Error, Message = "启动 pg_dump 失败：{BackupId}")]
    private static partial void LogDumpStartFailed(ILogger logger, Exception exception, string backupId);

    [LoggerMessage(EventId = 4101, Level = LogLevel.Error, Message = "pg_dump 失败：{BackupId}，退出码 {ExitCode}，错误：{StandardError}")]
    private static partial void LogDumpFailed(ILogger logger, string backupId, int exitCode, string standardError);

    [LoggerMessage(EventId = 4102, Level = LogLevel.Information, Message = "备份完成：{BackupId}，迁移版本 {MigrationVersion}，备份目录 {BackupPath}")]
    private static partial void LogBackupCompleted(ILogger logger, string backupId, string? migrationVersion, string backupPath);

    [LoggerMessage(EventId = 4103, Level = LogLevel.Error, Message = "创建备份失败：{BackupId}")]
    private static partial void LogBackupFailed(ILogger logger, Exception exception, string backupId);

    [LoggerMessage(EventId = 4104, Level = LogLevel.Warning, Message = "清理未完成备份目录失败：{BackupPath}")]
    private static partial void LogCleanupFailed(ILogger logger, Exception exception, string backupPath);

    private static BackupFileEntry BuildFileEntry(string directory, string fileName)
    {
        var fullPath = Path.Combine(directory, fileName);
        return new BackupFileEntry
        {
            FileName = fileName,
            Sha256 = BackupFileHasher.ComputeSha256(fullPath),
            SizeBytes = new FileInfo(fullPath).Length,
        };
    }

    private static string ResolveApplicationVersion()
    {
        var assembly = typeof(BackupService).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return string.IsNullOrWhiteSpace(informational)
            ? assembly.GetName().Version?.ToString() ?? "unknown"
            : informational;
    }

    private void CleanupPartialBackup(string backupPath)
    {
        try
        {
            if (Directory.Exists(backupPath))
            {
                Directory.Delete(backupPath, recursive: true);
            }
        }
        catch (Exception exception)
        {
            LogCleanupFailed(_logger, exception, backupPath);
        }
    }
}



