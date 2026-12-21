namespace ImagingFlow.Gateway.Core.Contracts;

public sealed record SpoolQuarantinedFile(
    string OriginalPath,
    string QuarantinePath,
    string Reason,
    long SizeBytes);

public sealed record SpoolScanReport(
    DateTimeOffset ScannedAt,
    string SpoolRoot,
    IReadOnlyList<SpoolQuarantinedFile> QuarantinedFiles,
    IReadOnlyList<string> MissingObjectFiles,
    IReadOnlyList<string> InvalidObjectPaths)
{
    public int TempFilesQuarantined => QuarantinedFiles.Count(item => item.Reason == SpoolScanReasons.TempResidue);

    public int IncomingFilesQuarantined => QuarantinedFiles.Count(item => item.Reason == SpoolScanReasons.IncomingResidue);

    public int OrphanFilesQuarantined => QuarantinedFiles.Count(item => item.Reason == SpoolScanReasons.OrphanObject);
}

public static class SpoolScanReasons
{
    public const string TempResidue = "STARTUP_TEMP_RESIDUE";
    public const string IncomingResidue = "STARTUP_INCOMING_RESIDUE";
    public const string OrphanObject = "ORPHAN_OBJECT_FILE";
}

public interface ISpoolObjectIndex
{
    Task<IReadOnlyList<string>> GetKnownObjectPathsAsync(CancellationToken cancellationToken);
}

public interface ISpoolStartupScanner
{
    Task<SpoolScanReport> ScanAsync(CancellationToken cancellationToken);
}
