using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Research.Export;

/// <summary>按独立导出保留策略清理 export/jobs/&lt;id&gt;：先持久化清理记录再删除，进行中/待下载/被引用任务不清理。</summary>
public sealed class ExportCleanupService : IExportCleanupService
{
    private readonly IExportJobStore _jobStore;
    private readonly IExportDownloadTracker _downloadTracker;
    private readonly IAuditEventWriter _auditWriter;
    private readonly ResearchOptions _options;
    private readonly string _dataRootPath;
    private readonly string _exportRootPath;
    private readonly TimeProvider _timeProvider;

    public ExportCleanupService(
        IExportJobStore jobStore,
        IExportDownloadTracker downloadTracker,
        IAuditEventWriter auditWriter,
        GatewayOptions gatewayOptions,
        ResearchOptions options,
        TimeProvider? timeProvider = null)
    {
        _jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));
        _downloadTracker = downloadTracker ?? throw new ArgumentNullException(nameof(downloadTracker));
        _auditWriter = auditWriter ?? throw new ArgumentNullException(nameof(auditWriter));
        ArgumentNullException.ThrowIfNull(gatewayOptions);
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _dataRootPath = Path.GetFullPath(gatewayOptions.DataRootPath);
        _exportRootPath = Path.GetFullPath(Path.Combine(_dataRootPath, options.ExportRelativePath));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<ExportCleanupResult> RunAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!_options.ExportCleanupEnabled)
        {
            return new ExportCleanupResult(0, 0, 0, 0, []);
        }

        var cutoff = now.AddDays(-_options.ExportCleanupRetentionDays);
        var candidates = await _jobStore.ListCleanupCandidatesAsync(cutoff, cancellationToken).ConfigureAwait(false);
        var cleanedIds = new List<Guid>();
        var skipped = 0;
        long deletedBytes = 0;

        foreach (var job in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ExportStateMachine.IsTerminal(job.Status)
                || _downloadTracker.IsDownloadActive(job.Id)
                || _downloadTracker.IsReferenced(job.Id))
            {
                skipped++;
                continue;
            }

            var jobPath = ResolveJobDirectory(job);
            if (jobPath is null)
            {
                skipped++;
                continue;
            }

            var bytes = CalculateDirectoryBytes(jobPath);
            var recordId = Guid.NewGuid();
            var record = new ExportCleanupRecordData(
                recordId,
                job.Id,
                job.DestinationPath,
                bytes,
                "ExportRetentionExpired",
                CleanupRecordOutcome.Pending,
                now,
                null);
            await _jobStore.AddCleanupRecordAsync(record, cancellationToken).ConfigureAwait(false);

            try
            {
                if (Directory.Exists(jobPath))
                {
                    Directory.Delete(jobPath, recursive: true);
                }

                var deletedAt = _timeProvider.GetUtcNow();
                await _jobStore.SaveCleanupOutcomeAsync(
                    recordId,
                    CleanupRecordOutcome.Deleted,
                    deletedAt,
                    cancellationToken).ConfigureAwait(false);
                await _jobStore.MarkJobCleanedAsync(job.Id, deletedAt, cancellationToken).ConfigureAwait(false);
                await _auditWriter.WriteAsync(
                    new AuditEntry(
                        "system",
                        ExportAuditActions.ExportCleanupExecuted,
                        $"export_job:{job.Id:D}",
                        deletedAt,
                        AuditOutcome.Success),
                    cancellationToken).ConfigureAwait(false);
                cleanedIds.Add(job.Id);
                deletedBytes += bytes;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                await _jobStore.SaveCleanupOutcomeAsync(
                    recordId,
                    CleanupRecordOutcome.Failed,
                    _timeProvider.GetUtcNow(),
                    cancellationToken).ConfigureAwait(false);
                skipped++;
            }
        }

        return new ExportCleanupResult(candidates.Count, cleanedIds.Count, skipped, deletedBytes, cleanedIds);
    }

    private string? ResolveJobDirectory(ExportJobRecord job)
    {
        if (string.IsNullOrWhiteSpace(job.DestinationPath) || Path.IsPathRooted(job.DestinationPath))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(Path.Combine(_dataRootPath, job.DestinationPath));
        var jobsRoot = Path.Combine(_exportRootPath, "jobs") + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(jobsRoot, StringComparison.Ordinal))
        {
            return null;
        }

        return fullPath;
    }

    private static long CalculateDirectoryBytes(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        long total = 0;
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch (IOException)
            {
                // 文件在统计期间消失则忽略。
            }
        }

        return total;
    }
}
