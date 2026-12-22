using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Storage;
using Microsoft.Extensions.Hosting;

namespace ImagingFlow.Gateway.WorkerHost;

/// <summary>
/// Acquires the exclusive spool volume lock and runs the startup scan before the DICOM listener starts.
/// </summary>
public sealed partial class SpoolStartupHostedService : IHostedService
{
    private readonly ILogger<SpoolStartupHostedService> _logger;
    private readonly SpoolLayout _layout;
    private readonly ISpoolStartupScanner _scanner;
    private readonly SpoolVolumeLockState? _lockState;
    private readonly ISpoolScanReportStore? _reportStore;
    private SpoolVolumeLock? _volumeLock;

    public SpoolStartupHostedService(
        ILogger<SpoolStartupHostedService> logger,
        SpoolLayout layout,
        ISpoolStartupScanner scanner,
        SpoolVolumeLockState? lockState = null,
        ISpoolScanReportStore? reportStore = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _scanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
        _lockState = lockState;
        _reportStore = reportStore;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _volumeLock = SpoolVolumeLock.Acquire(_layout);
        _lockState?.MarkHeld();
        LogVolumeLockAcquired(_logger, _layout.SpoolPath, _volumeLock.LockFilePath);

        try
        {
            var report = await _scanner.ScanAsync(cancellationToken).ConfigureAwait(false);
            _reportStore?.SetLatest(report);
            LogScanCompleted(
                _logger,
                report.SpoolRoot,
                report.QuarantinedFiles.Count,
                report.TempFilesQuarantined,
                report.IncomingFilesQuarantined,
                report.OrphanFilesQuarantined,
                report.MissingObjectFiles.Count,
                report.InvalidObjectPaths.Count);
        }
        catch
        {
            _lockState?.MarkReleased();
            _volumeLock.Dispose();
            _volumeLock = null;
            throw;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _lockState?.MarkReleased();
        _volumeLock?.Dispose();
        _volumeLock = null;
        return Task.CompletedTask;
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Acquired exclusive spool volume lock SpoolRoot={SpoolRoot} LockFile={LockFile}")]
    private static partial void LogVolumeLockAcquired(ILogger logger, string spoolRoot, string lockFile);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Spool startup scan completed SpoolRoot={SpoolRoot} Quarantined={QuarantinedCount} TempResidue={TempFilesQuarantined} IncomingResidue={IncomingFilesQuarantined} OrphanObjects={OrphanFilesQuarantined} MissingObjects={MissingObjectCount} InvalidPaths={InvalidPathCount}")]
    private static partial void LogScanCompleted(
        ILogger logger,
        string spoolRoot,
        int quarantinedCount,
        int tempFilesQuarantined,
        int incomingFilesQuarantined,
        int orphanFilesQuarantined,
        int missingObjectCount,
        int invalidPathCount);
}
