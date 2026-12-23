using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ImagingFlow.Gateway.Diagnostics;

/// <summary>
/// 诊断包构建结果。Blocked 时 Archive 为 null，Findings 仅含文件与类别。
/// </summary>
public sealed record DiagnosticsBundleResult(
    bool Blocked,
    Guid BundleId,
    DiagnosticsBundleArchive? Archive,
    IReadOnlyList<DiagnosticsBlockedFinding> Findings);

/// <summary>
/// 已生成诊断包 ZIP 的只读句柄；释放时清理临时目录。
/// </summary>
public sealed class DiagnosticsBundleArchive : IDisposable
{
    private readonly string _tempDirectory;
    private int _disposed;

    internal DiagnosticsBundleArchive(string archivePath, string tempDirectory, string fileName)
    {
        ArchivePath = archivePath;
        _tempDirectory = tempDirectory;
        FileName = fileName;
    }

    public string FileName { get; }

    internal string ArchivePath { get; }

    public Stream OpenRead()
        => new FileStream(ArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        TryDeleteDirectory(_tempDirectory);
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
}

/// <summary>
/// 在临时目录构建脱敏诊断包：收集白名单内容、生成 SHA-256 清单、逐文件扫描，
/// 任一命中即阻断并写审计，否则打包为 ZIP 返回流式下载句柄。
/// </summary>
public sealed class BundleBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IConfiguration _configuration;
    private readonly HealthCheckService _healthCheckService;
    private readonly ILicenseService _licenseService;
    private readonly IBackupDatabaseProbe _backupDatabaseProbe;
    private readonly IObservabilityMetricsDataSource _metricsDataSource;
    private readonly IStorageVolumeStore _storageVolumeStore;
    private readonly ICleanupCandidateMetricsProvider _cleanupCandidateProvider;
    private readonly IAuditEventWriter _auditWriter;
    private readonly GatewayOptions _options;
    private readonly GatewayHostDescriptor _descriptor;
    private readonly TimeProvider _timeProvider;

    public BundleBuilder(
        IConfiguration configuration,
        HealthCheckService healthCheckService,
        ILicenseService licenseService,
        IBackupDatabaseProbe backupDatabaseProbe,
        IObservabilityMetricsDataSource metricsDataSource,
        IStorageVolumeStore storageVolumeStore,
        ICleanupCandidateMetricsProvider cleanupCandidateProvider,
        IAuditEventWriter auditWriter,
        GatewayOptions options,
        GatewayHostDescriptor descriptor,
        TimeProvider timeProvider)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _healthCheckService = healthCheckService ?? throw new ArgumentNullException(nameof(healthCheckService));
        _licenseService = licenseService ?? throw new ArgumentNullException(nameof(licenseService));
        _backupDatabaseProbe = backupDatabaseProbe ?? throw new ArgumentNullException(nameof(backupDatabaseProbe));
        _metricsDataSource = metricsDataSource ?? throw new ArgumentNullException(nameof(metricsDataSource));
        _storageVolumeStore = storageVolumeStore ?? throw new ArgumentNullException(nameof(storageVolumeStore));
        _cleanupCandidateProvider = cleanupCandidateProvider ?? throw new ArgumentNullException(nameof(cleanupCandidateProvider));
        _auditWriter = auditWriter ?? throw new ArgumentNullException(nameof(auditWriter));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<DiagnosticsBundleResult> BuildAsync(string actor, CancellationToken cancellationToken)
    {
        var normalizedActor = string.IsNullOrWhiteSpace(actor) ? "unknown" : actor.Trim();
        var bundleId = Guid.NewGuid();
        var now = _timeProvider.GetUtcNow();
        var tempDirectory = Path.Combine(Path.GetTempPath(), $"ifgw-diagnostics-{bundleId:N}");
        Directory.CreateDirectory(tempDirectory);
        var keepTempDirectory = false;

        try
        {
            var dataRootPath = Path.GetFullPath(_options.DataRootPath);
            var logsDirectory = Path.Combine(dataRootPath, "logs");
            var spoolPath = Path.Combine(dataRootPath, "spool");

            var contentFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var logSummary = LogSummaryExporter.Export(logsDirectory, now, cancellationToken);
            var rawLogFindings = logSummary.RawFindings;

            await CollectContentFilesAsync(
                contentFiles,
                bundleId,
                now,
                logSummary,
                spoolPath,
                cancellationToken).ConfigureAwait(false);

            foreach (var pair in contentFiles.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                if (!BundleContentPolicy.IsAllowedContentFile(pair.Key))
                {
                    // 白名单外内容被剔除，不写入诊断包。
                    continue;
                }

                await File.WriteAllBytesAsync(
                    Path.Combine(tempDirectory, pair.Key),
                    pair.Value,
                    cancellationToken).ConfigureAwait(false);
            }

            var manifestBytes = BuildManifest(bundleId, now, contentFiles, tempDirectory);
            await File.WriteAllBytesAsync(
                Path.Combine(tempDirectory, BundleContentPolicy.ManifestFileName),
                manifestBytes,
                cancellationToken).ConfigureAwait(false);

            var findings = new List<IReadOnlyList<DiagnosticsBlockedFinding>> { rawLogFindings };
            foreach (var filePath in Directory
                .EnumerateFiles(tempDirectory, "*", SearchOption.TopDirectoryOnly)
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fileName = Path.GetFileName(filePath);
                var bytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
                findings.Add(SensitiveDataScanner.ScanFileBytes(fileName, bytes));
            }

            var mergedFindings = SensitiveDataScanner.Merge(findings);
            if (mergedFindings.Count > 0)
            {
                TryDeleteDirectory(tempDirectory);
                await _auditWriter.WriteAsync(
                    new AuditEntry(
                        normalizedActor,
                        DiagnosticsAuditActions.BundleBlocked,
                        DiagnosticsAuditActions.Resource,
                        now,
                        AuditOutcome.Denied),
                    cancellationToken).ConfigureAwait(false);
                return new DiagnosticsBundleResult(true, bundleId, null, mergedFindings);
            }

            var archiveFileName = $"diagnostics-{bundleId:N}.zip";
            var archivePath = Path.Combine(tempDirectory, archiveFileName);
            CreateZipArchive(tempDirectory, archivePath);

            await _auditWriter.WriteAsync(
                new AuditEntry(
                    normalizedActor,
                    DiagnosticsAuditActions.BundleExported,
                    DiagnosticsAuditActions.Resource,
                    now,
                    AuditOutcome.Success),
                cancellationToken).ConfigureAwait(false);

            keepTempDirectory = true;
            var archive = new DiagnosticsBundleArchive(archivePath, tempDirectory, archiveFileName);
            return new DiagnosticsBundleResult(false, bundleId, archive, []);
        }
        finally
        {
            if (!keepTempDirectory)
            {
                TryDeleteDirectory(tempDirectory);
            }
        }
    }

    internal static byte[] BuildManifest(
        Guid bundleId,
        DateTimeOffset generatedAt,
        IReadOnlyDictionary<string, byte[]> contentFiles,
        string directory)
    {
        var entries = contentFiles
            .Where(pair => BundleContentPolicy.IsAllowedContentFile(pair.Key))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair =>
            {
                var path = Path.Combine(directory, pair.Key);
                var bytes = File.Exists(path) ? File.ReadAllBytes(path) : pair.Value;
                return new ManifestFileEntry(
                    pair.Key,
                    bytes.LongLength,
                    Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            })
            .ToArray();

        var manifest = new ManifestDocument(bundleId, generatedAt, BundleContentPolicy.FormatVersion, entries);
        return JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
    }

    private async Task CollectContentFilesAsync(
        Dictionary<string, byte[]> contentFiles,
        Guid bundleId,
        DateTimeOffset now,
        LogSummaryResult logSummary,
        string spoolPath,
        CancellationToken cancellationToken)
    {
        contentFiles["version.json"] = Serialize(new
        {
            formatVersion = BundleContentPolicy.FormatVersion,
            bundleId,
            generatedAt = now,
            serviceName = _descriptor.ServiceName,
            hostRole = _descriptor.Role.ToString(),
            applicationVersion = ResolveApplicationVersion(),
            runtimeVersion = RuntimeInformation.FrameworkDescription,
            osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
        });

        contentFiles["configuration.json"] = Serialize(new
        {
            entries = BundleContentPolicy.CollectConfigurationEntries(_configuration),
        });

        var database = await CollectDatabaseAsync(cancellationToken).ConfigureAwait(false);
        contentFiles["database.json"] = Serialize(database);

        var health = await CollectHealthAsync(cancellationToken).ConfigureAwait(false);
        contentFiles["health.json"] = Serialize(health);

        var metrics = await CollectMetricsAsync(now, spoolPath, cancellationToken).ConfigureAwait(false);
        contentFiles["metrics.json"] = Serialize(metrics);

        var snapshot = _licenseService.GetSnapshot();
        contentFiles["license.json"] = Serialize(new
        {
            state = snapshot.State.ToString().ToLowerInvariant(),
            inGracePeriod = snapshot.InGracePeriod,
            issuedAt = snapshot.IssuedAt,
            expiresAt = snapshot.ExpiresAt,
            gracePeriodEndsAt = snapshot.GracePeriodEndsAt,
            reasonCode = snapshot.ReasonCode,
        });

        contentFiles["log-summary.json"] = Serialize(new
        {
            logSummary.WindowStart,
            logSummary.WindowEnd,
            logSummary.SourceFileCount,
            logSummary.TotalEntries,
            logSummary.Levels,
            logSummary.ErrorCodes,
        });
    }

    private async Task<DatabaseCollectResult> CollectDatabaseAsync(CancellationToken cancellationToken)
    {
        try
        {
            var state = await _backupDatabaseProbe.InspectAsync(cancellationToken).ConfigureAwait(false);
            var migrationVersion = state.MigrationVersion is { Length: <= 128 }
                ? state.MigrationVersion
                : null;
            return new DatabaseCollectResult(true, state.IsEmpty, migrationVersion);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // 安全降级：不输出异常消息。
            return new DatabaseCollectResult(false, false, null);
        }
    }

    private async Task<HealthCollectResult> CollectHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            var report = await _healthCheckService.CheckHealthAsync(cancellationToken).ConfigureAwait(false);
            var entries = report.Entries
                .OrderBy(item => item.Key, StringComparer.Ordinal)
                .Select(item => new HealthEntryResult(
                    item.Key,
                    item.Value.Status.ToString().ToLowerInvariant()))
                .ToArray();
            return new HealthCollectResult(report.Status.ToString().ToLowerInvariant(), entries);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new HealthCollectResult("unknown", []);
        }
    }

    private async Task<MetricsCollectResult> CollectMetricsAsync(
        DateTimeOffset now,
        string spoolPath,
        CancellationToken cancellationToken)
    {
        var jobsByStatus = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var status in Enum.GetValues<TransferJobStatus>())
        {
            jobsByStatus[status.ToString()] = 0;
        }

        var deliveryAttemptsTotal = 0;
        var deliveryAttemptsFailed = 0;
        var deliverySuccessRate = 0d;
        var receptionRejectedByReason = new SortedDictionary<string, int>(StringComparer.Ordinal);

        try
        {
            var data = await _metricsDataSource.GetMetricsDataAsync(cancellationToken).ConfigureAwait(false);
            foreach (var pair in data.JobsByStatus)
            {
                if (Enum.IsDefined(pair.Key))
                {
                    jobsByStatus[pair.Key.ToString()] = pair.Value;
                }
            }

            deliveryAttemptsTotal = Math.Max(0, data.DeliveryAttemptsTotal);
            deliveryAttemptsFailed = Math.Clamp(data.DeliveryAttemptsFailed, 0, deliveryAttemptsTotal);
            deliverySuccessRate = deliveryAttemptsTotal == 0
                ? 0d
                : Math.Round(
                    (deliveryAttemptsTotal - deliveryAttemptsFailed) / (double)deliveryAttemptsTotal,
                    4);

            foreach (var pair in data.ReceptionRejectedByReason)
            {
                var reason = IsSafeErrorCode(pair.Key) ? pair.Key : "other";
                receptionRejectedByReason.TryGetValue(reason, out var count);
                receptionRejectedByReason[reason] = count + pair.Value;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // 安全降级：指标不可用时保留零值。
        }

        StorageMetricsResult storage;
        try
        {
            var snapshot = await _storageVolumeStore
                .GetSnapshotByPathAsync(spoolPath, cancellationToken)
                .ConfigureAwait(false);
            storage = snapshot is null
                ? new StorageMetricsResult(false, null, null, null, null, null, null, null)
                : new StorageMetricsResult(
                    true,
                    snapshot.Status.ToString().ToLowerInvariant(),
                    snapshot.CapacityBytes,
                    snapshot.FreeBytes,
                    snapshot.SpoolUsedBytes,
                    snapshot.ReservedBytes,
                    snapshot.LastCheckedAt,
                    snapshot.StateChangedAt);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            storage = new StorageMetricsResult(false, null, null, null, null, null, null, null);
        }

        int? cleanupCandidates = null;
        try
        {
            cleanupCandidates = Math.Max(
                0,
                await _cleanupCandidateProvider
                    .GetCleanupCandidateCountAsync(now, cancellationToken)
                    .ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            cleanupCandidates = null;
        }

        return new MetricsCollectResult(
            jobsByStatus,
            deliveryAttemptsTotal,
            deliveryAttemptsFailed,
            deliverySuccessRate,
            receptionRejectedByReason,
            cleanupCandidates,
            storage);
    }

    private static void CreateZipArchive(string sourceDirectory, string archivePath)
    {
        using var stream = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false);
        foreach (var filePath in Directory
            .EnumerateFiles(sourceDirectory, "*", SearchOption.TopDirectoryOnly)
            .Where(path => !string.Equals(path, archivePath, StringComparison.Ordinal))
            .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal))
        {
            var fileName = Path.GetFileName(filePath);
            var entry = archive.CreateEntry(fileName, CompressionLevel.Optimal);
            using var entryStream = entry.Open();
            using var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            fileStream.CopyTo(entryStream);
        }
    }

    private static byte[] Serialize<T>(T value)
        => JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);

    private static bool IsSafeErrorCode(string? value)
        => !string.IsNullOrWhiteSpace(value)
            && value.Length is >= 3 and <= 64
            && char.IsAsciiLetterUpper(value[0])
            && value.All(character => char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character) || character == '_');

    private static string ResolveApplicationVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(BundleBuilder).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            return informational;
        }

        return assembly.GetName().Version?.ToString() ?? "unknown";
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

    private sealed record ManifestDocument(
        Guid BundleId,
        DateTimeOffset GeneratedAt,
        int FormatVersion,
        IReadOnlyList<ManifestFileEntry> Files);

    private sealed record ManifestFileEntry(string Path, long SizeBytes, string Sha256);

    private sealed record DatabaseCollectResult(bool Available, bool IsEmpty, string? MigrationVersion);

    private sealed record HealthCollectResult(string Status, IReadOnlyList<HealthEntryResult> Entries);

    private sealed record HealthEntryResult(string Name, string Status);

    private sealed record StorageMetricsResult(
        bool Available,
        string? Status,
        long? CapacityBytes,
        long? FreeBytes,
        long? SpoolUsedBytes,
        long? ReservedBytes,
        DateTimeOffset? LastCheckedAt,
        DateTimeOffset? StateChangedAt);

    private sealed record MetricsCollectResult(
        SortedDictionary<string, int> JobsByStatus,
        int DeliveryAttemptsTotal,
        int DeliveryAttemptsFailed,
        double DeliverySuccessRate,
        SortedDictionary<string, int> ReceptionRejectedByReason,
        int? CleanupCandidates,
        StorageMetricsResult Storage);
}
