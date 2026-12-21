using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// Scans the spool at startup. Unrecognized or interrupted files are never silently deleted:
/// they are quarantined with a reason, and database references without files are reported.
/// </summary>
public sealed class SpoolStartupScanner : ISpoolStartupScanner
{
    private readonly SpoolLayout _layout;
    private readonly ISpoolStorage _spoolStorage;
    private readonly ISpoolObjectIndex? _objectIndex;

    public SpoolStartupScanner(
        SpoolLayout layout,
        ISpoolStorage spoolStorage,
        ISpoolObjectIndex? objectIndex = null)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _spoolStorage = spoolStorage ?? throw new ArgumentNullException(nameof(spoolStorage));
        _objectIndex = objectIndex;
    }

    public async Task<SpoolScanReport> ScanAsync(CancellationToken cancellationToken)
    {
        _layout.EnsureDirectories();

        var quarantined = new List<SpoolQuarantinedFile>();
        var missing = new List<string>();
        var invalidPaths = new List<string>();

        foreach (var file in EnumerateFilesSafe(_layout.TempPath))
        {
            await QuarantineAsync(file, SpoolScanReasons.TempResidue, quarantined, cancellationToken).ConfigureAwait(false);
        }

        foreach (var file in EnumerateFilesSafe(_layout.IncomingPath))
        {
            await QuarantineAsync(file, SpoolScanReasons.IncomingResidue, quarantined, cancellationToken).ConfigureAwait(false);
        }

        var knownPaths = new HashSet<string>(StringComparer.Ordinal);
        if (_objectIndex is not null)
        {
            var indexed = await _objectIndex.GetKnownObjectPathsAsync(cancellationToken).ConfigureAwait(false);
            foreach (var relativePath in indexed)
            {
                string fullPath;
                try
                {
                    fullPath = _layout.ResolvePath(relativePath);
                }
                catch (ArgumentException)
                {
                    invalidPaths.Add(relativePath);
                    continue;
                }

                knownPaths.Add(fullPath);
                if (!File.Exists(fullPath))
                {
                    missing.Add(relativePath);
                }
            }
        }

        foreach (var file in EnumerateFilesSafe(_layout.ObjectsPath))
        {
            if (!knownPaths.Contains(file))
            {
                await QuarantineAsync(file, SpoolScanReasons.OrphanObject, quarantined, cancellationToken).ConfigureAwait(false);
            }
        }

        return new SpoolScanReport(
            DateTimeOffset.UtcNow,
            _layout.SpoolPath,
            quarantined,
            missing,
            invalidPaths);
    }

    private async Task QuarantineAsync(
        string file,
        string reason,
        List<SpoolQuarantinedFile> quarantined,
        CancellationToken cancellationToken)
    {
        long sizeBytes;
        try
        {
            sizeBytes = new FileInfo(file).Length;
        }
        catch (IOException)
        {
            sizeBytes = 0;
        }

        var quarantineFile = await _spoolStorage
            .QuarantineWithResultAsync(file, reason, cancellationToken)
            .ConfigureAwait(false);

        quarantined.Add(new SpoolQuarantinedFile(
            file,
            quarantineFile ?? string.Empty,
            reason,
            sizeBytes));
    }

    private static string[] EnumerateFilesSafe(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return Directory
            .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(path => !IsSymbolicLink(path))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsSymbolicLink(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (IOException)
        {
            return true;
        }
    }
}
