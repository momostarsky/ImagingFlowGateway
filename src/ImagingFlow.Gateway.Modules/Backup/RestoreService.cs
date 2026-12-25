using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Backup;

public static class BackupErrorCodes
{
    public const string BackupFailed = "BACKUP_FAILED";
    public const string BackupProcessFailed = "BACKUP_PROCESS_FAILED";
    public const string BackupTimeout = "BACKUP_TIMEOUT";
    public const string RestoreBackupNotFound = "RESTORE_BACKUP_NOT_FOUND";
    public const string RestoreManifestInvalid = "RESTORE_MANIFEST_INVALID";
    public const string RestoreIntegrityFailed = "RESTORE_INTEGRITY_FAILED";
    public const string RestoreTargetNotEmpty = "RESTORE_TARGET_NOT_EMPTY";
    public const string RestoreMigrationIncompatible = "RESTORE_MIGRATION_INCOMPATIBLE";
    public const string RestoreSpoolNotWritable = "RESTORE_SPOOL_NOT_WRITABLE";
    public const string RestoreProcessFailed = "RESTORE_PROCESS_FAILED";
    public const string RestoreTimeout = "RESTORE_TIMEOUT";
    public const string RestoreFailed = "RESTORE_FAILED";
    public const string RestoreVerificationFailed = "RESTORE_VERIFICATION_FAILED";
}

public sealed record RestoreRequest(string BackupPath, bool Force);

public sealed record RestoreReport(
    string BackupPath,
    string BackupId,
    string? BackupMigrationVersion,
    string? TargetMigrationBefore,
    bool Force,
    IReadOnlyList<string> MissingFiles,
    IReadOnlyList<string> ExtraFiles,
    IReadOnlyList<string> ChecksumMismatches);

public sealed record RestoreOperationResult(
    bool IsSuccess,
    string? ErrorCode,
    string? ErrorMessage,
    RestoreReport? Report)
{
    public static RestoreOperationResult Success(RestoreReport report) =>
        new(true, null, null, report);

    public static RestoreOperationResult Failure(string errorCode, string errorMessage) =>
        new(false, errorCode, errorMessage, null);
}

/// <summary>
/// 恢复前置检查（清单/哈希、目标库空或显式覆盖、迁移版本兼容、Spool 可写）与恢复后一致性报告。
/// 不静默删除任何 Spool 文件。
/// </summary>
public sealed partial class RestoreService
{
    private readonly IBackupDatabaseProbe _databaseProbe;
    private readonly IBackupProcessRunner _processRunner;
    private readonly BackupOptions _backupOptions;
    private readonly DatabaseOptions _databaseOptions;
    private readonly GatewayOptions _gatewayOptions;
    private readonly ILogger<RestoreService> _logger;

    public RestoreService(
        IBackupDatabaseProbe databaseProbe,
        IBackupProcessRunner processRunner,
        BackupOptions backupOptions,
        DatabaseOptions databaseOptions,
        GatewayOptions gatewayOptions,
        ILogger<RestoreService> logger)
    {
        _databaseProbe = databaseProbe ?? throw new ArgumentNullException(nameof(databaseProbe));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _backupOptions = backupOptions ?? throw new ArgumentNullException(nameof(backupOptions));
        _databaseOptions = databaseOptions ?? throw new ArgumentNullException(nameof(databaseOptions));
        _gatewayOptions = gatewayOptions ?? throw new ArgumentNullException(nameof(gatewayOptions));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<RestoreOperationResult> RestoreAsync(
        RestoreRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.BackupPath))
        {
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreBackupNotFound,
                "备份路径不能为空。");
        }

        string backupPath;
        try
        {
            backupPath = Path.GetFullPath(request.BackupPath);
        }
        catch (Exception)
        {
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreBackupNotFound,
                "备份路径无效。");
        }

        if (!Directory.Exists(backupPath))
        {
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreBackupNotFound,
                "备份目录不存在。");
        }

        var manifestPath = Path.Combine(backupPath, BackupLayout.ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreManifestInvalid,
                "备份清单不存在。");
        }

        BackupManifest? manifest;
        try
        {
            var manifestJson = await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false);
            manifest = BackupManifestJson.Deserialize(manifestJson);
        }
        catch (IOException)
        {
            manifest = null;
        }

        var manifestError = ValidateManifest(manifest);
        if (manifestError is not null)
        {
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreManifestInvalid,
                manifestError);
        }

        var integrityError = VerifyFileIntegrity(backupPath, manifest!);
        if (integrityError is not null)
        {
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreIntegrityFailed,
                integrityError);
        }

        BackupDatabaseState targetState;
        try
        {
            targetState = await _databaseProbe.InspectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogInspectFailed(_logger, exception);
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreFailed,
                "无法检查目标数据库状态。");
        }

        if (!targetState.IsEmpty && !request.Force)
        {
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreTargetNotEmpty,
                "目标数据库非空；请先确认或显式使用 force 覆盖。");
        }

        if (IsMigrationIncompatible(targetState.MigrationVersion, manifest!.MigrationVersion))
        {
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreMigrationIncompatible,
                $"目标数据库迁移版本 '{targetState.MigrationVersion}' 高于备份版本 '{manifest.MigrationVersion ?? "(none)"}'。");
        }

        if (!IsSpoolWritable(_gatewayOptions.DataRootPath))
        {
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreSpoolNotWritable,
                "Spool 路径不存在或不可写。");
        }

        IReadOnlyDictionary<string, string?> environment;
        try
        {
            environment = BackupPostgresEnvironment.FromConnectionString(_databaseOptions.ConnectionString);
        }
        catch (Exception)
        {
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreFailed,
                "数据库连接配置无效。");
        }

        if (!environment.TryGetValue("PGDATABASE", out var databaseName)
            || string.IsNullOrWhiteSpace(databaseName))
        {
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreFailed,
                "数据库连接配置缺少数据库名称。");
        }

        var dumpPath = Path.Combine(backupPath, manifest.DatabaseFileName);
        var arguments = new List<string>
        {
            "--clean",
            "--if-exists",
            "--no-owner",
            "--no-privileges",
            "--exit-on-error",
            "--dbname",
            databaseName,
            dumpPath,
        };
        try
        {
            var processResult = await _processRunner
                .RunAsync(
                    new BackupProcessRequest(
                        _backupOptions.PgRestoreExecutablePath,
                        arguments,
                        environment),
                    TimeSpan.FromSeconds(_backupOptions.ProcessTimeoutSeconds),
                    cancellationToken)
                .ConfigureAwait(false);
            if (processResult.ExitCode != 0)
            {
                LogRestoreProcessFailed(
                    _logger,
                    backupPath,
                    processResult.ExitCode,
                    processResult.StandardError);
                return RestoreOperationResult.Failure(
                    BackupErrorCodes.RestoreProcessFailed,
                    $"数据库恢复进程执行失败（退出码 {processResult.ExitCode}）。");
            }
        }
        catch (TimeoutException)
        {
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreTimeout,
                "数据库恢复进程超时。");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogRestoreStartFailed(_logger, exception);
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreFailed,
                "数据库恢复进程启动失败。");
        }

        var (missing, extra, mismatches, verificationError) = await VerifyRestoredConsistencyAsync(
            cancellationToken).ConfigureAwait(false);
        if (verificationError is not null)
        {
            return RestoreOperationResult.Failure(
                BackupErrorCodes.RestoreVerificationFailed,
                verificationError);
        }

        var report = new RestoreReport(
            backupPath,
            Path.GetFileName(backupPath),
            manifest.MigrationVersion,
            targetState.MigrationVersion,
            request.Force,
            missing,
            extra,
            mismatches);
        LogRestoreCompleted(_logger, backupPath, missing.Count, extra.Count, mismatches.Count);
        return RestoreOperationResult.Success(report);
    }

    [LoggerMessage(EventId = 4110, Level = LogLevel.Error, Message = "恢复前检查目标数据库失败")]
    private static partial void LogInspectFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4111, Level = LogLevel.Error, Message = "pg_restore 失败：{BackupPath}，退出码 {ExitCode}，错误：{StandardError}")]
    private static partial void LogRestoreProcessFailed(
        ILogger logger,
        string backupPath,
        int exitCode,
        string standardError);

    [LoggerMessage(EventId = 4112, Level = LogLevel.Error, Message = "启动 pg_restore 失败")]
    private static partial void LogRestoreStartFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4113, Level = LogLevel.Information, Message = "恢复完成：{BackupPath}，缺失 {MissingCount}，多余 {ExtraCount}，校验不符 {MismatchCount}")]
    private static partial void LogRestoreCompleted(
        ILogger logger,
        string backupPath,
        int missingCount,
        int extraCount,
        int mismatchCount);

    [LoggerMessage(EventId = 4114, Level = LogLevel.Error, Message = "恢复后读取对象索引失败")]
    private static partial void LogObjectIndexReadFailed(ILogger logger, Exception exception);

    public static bool IsMigrationIncompatible(string? targetVersion, string? backupVersion)
    {
        if (string.IsNullOrWhiteSpace(targetVersion))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(backupVersion))
        {
            return true;
        }

        return string.Compare(targetVersion, backupVersion, StringComparison.Ordinal) > 0;
    }

    private static string? ValidateManifest(BackupManifest? manifest)
    {
        if (manifest is null)
        {
            return "备份清单无法解析。";
        }

        if (!string.Equals(manifest.Format, BackupManifest.CurrentFormat, StringComparison.Ordinal)
            || manifest.ManifestVersion != BackupManifest.CurrentManifestVersion
            || manifest.SchemaVersion != BackupManifest.CurrentSchemaVersion)
        {
            return "备份清单格式或版本不受支持。";
        }

        if (string.IsNullOrWhiteSpace(manifest.ApplicationVersion))
        {
            return "备份清单缺少应用版本。";
        }

        if (!string.Equals(manifest.DatabaseFileName, BackupLayout.DatabaseFileName, StringComparison.Ordinal)
            || !string.Equals(manifest.ConfigFileName, BackupLayout.ConfigFileName, StringComparison.Ordinal))
        {
            return "备份清单文件名称无效。";
        }

        if (manifest.Files is null || manifest.Files.Count != 2)
        {
            return "备份清单文件列表不完整。";
        }

        var expectedNames = new[] { BackupLayout.DatabaseFileName, BackupLayout.ConfigFileName };
        foreach (var expectedName in expectedNames)
        {
            var matches = manifest.Files
                .Where(file => file is not null
                    && string.Equals(file.FileName, expectedName, StringComparison.Ordinal))
                .ToList();
            if (matches.Count != 1)
            {
                return $"备份清单缺少或重复文件条目：{expectedName}。";
            }

            var entry = matches[0];
            if (!BackupFileHasher.IsValidSha256(entry.Sha256) || entry.SizeBytes < 0)
            {
                return $"备份清单文件条目无效：{expectedName}。";
            }
        }

        if (manifest.ExcludedItems is null
            || !manifest.ExcludedItems.Contains(BackupLayout.ExcludedDataProtectionKeyRing, StringComparer.Ordinal)
            || !manifest.ExcludedItems.Contains(BackupLayout.ExcludedDeidentMappingData, StringComparer.Ordinal)
            || !manifest.ExcludedItems.Contains(BackupLayout.ExcludedResearchMappingKey, StringComparer.Ordinal))
        {
            return "备份清单缺少排除项声明。";
        }

        return null;
    }

    private static string? VerifyFileIntegrity(string backupPath, BackupManifest manifest)
    {
        foreach (var expectedName in new[] { BackupLayout.DatabaseFileName, BackupLayout.ConfigFileName })
        {
            var entry = manifest.Files.First(file =>
                string.Equals(file.FileName, expectedName, StringComparison.Ordinal));
            var filePath = Path.Combine(backupPath, expectedName);
            if (!File.Exists(filePath))
            {
                return $"备份文件缺失：{expectedName}。";
            }

            var info = new FileInfo(filePath);
            if (info.Length != entry.SizeBytes)
            {
                return $"备份文件大小不符：{expectedName}。";
            }

            var actualHash = BackupFileHasher.ComputeSha256(filePath);
            if (!string.Equals(actualHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return $"备份文件哈希不符：{expectedName}。";
            }
        }

        return null;
    }

    private static bool IsSpoolWritable(string dataRootPath)
    {
        string spoolPath;
        try
        {
            if (string.IsNullOrWhiteSpace(dataRootPath))
            {
                return false;
            }

            spoolPath = Path.Combine(Path.GetFullPath(dataRootPath), "spool");
        }
        catch (Exception)
        {
            return false;
        }

        if (!Directory.Exists(spoolPath))
        {
            return false;
        }

        var probeFile = Path.Combine(spoolPath, $".restore-write-probe-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(probeFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(0);
            }

            File.Delete(probeFile);
            return true;
        }
        catch (Exception)
        {
            try
            {
                if (File.Exists(probeFile))
                {
                    File.Delete(probeFile);
                }
            }
            catch (Exception)
            {
            }

            return false;
        }
    }

    private async Task<(IReadOnlyList<string> Missing, IReadOnlyList<string> Extra, IReadOnlyList<string> Mismatches, string? Error)>
        VerifyRestoredConsistencyAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<BackupObjectIndexEntry> index;
        try
        {
            index = await _databaseProbe.ListObjectIndexAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogObjectIndexReadFailed(_logger, exception);
            return (
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                "恢复后无法读取对象索引。");
        }

        var dataRoot = Path.GetFullPath(_gatewayOptions.DataRootPath);
        var spoolPath = Path.Combine(dataRoot, "spool");
        var objectsPath = Path.Combine(spoolPath, "objects");
        var indexedPaths = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<string>();
        var mismatches = new List<string>();
        foreach (var entry in index)
        {
            var relativePath = NormalizeRelativePath(entry.RelativePath);
            if (relativePath is null || !TryResolveUnderRoot(dataRoot, relativePath, out var fullPath))
            {
                missing.Add(entry.RelativePath ?? string.Empty);
                continue;
            }

            indexedPaths.Add(relativePath);
            if (!File.Exists(fullPath))
            {
                missing.Add(relativePath);
                continue;
            }

            var actualHash = BackupFileHasher.ComputeSha256(fullPath);
            if (string.IsNullOrWhiteSpace(entry.Checksum)
                || !string.Equals(actualHash, entry.Checksum, StringComparison.OrdinalIgnoreCase))
            {
                mismatches.Add(relativePath);
            }
        }

        var extra = new List<string>();
        if (Directory.Exists(objectsPath))
        {
            foreach (var file in Directory.EnumerateFiles(objectsPath, "*", SearchOption.AllDirectories))
            {
                var relativePath = NormalizeRelativePath(Path.GetRelativePath(dataRoot, file));
                if (relativePath is null)
                {
                    continue;
                }

                if (!indexedPaths.Contains(relativePath))
                {
                    extra.Add(relativePath);
                }
            }
        }

        missing.Sort(StringComparer.Ordinal);
        extra.Sort(StringComparer.Ordinal);
        mismatches.Sort(StringComparer.Ordinal);
        return (missing, extra, mismatches, null);
    }

    private static string? NormalizeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var normalized = path.Replace('\\', '/');
        if (Path.IsPathRooted(normalized))
        {
            return null;
        }

        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized.Length == 0 ? null : normalized;
    }

    private static bool TryResolveUnderRoot(string root, string relativePath, out string fullPath)
    {
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(
            Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.StartsWith(rootWithSeparator, StringComparison.Ordinal))
        {
            fullPath = string.Empty;
            return false;
        }

        fullPath = candidate;
        return true;
    }
}



