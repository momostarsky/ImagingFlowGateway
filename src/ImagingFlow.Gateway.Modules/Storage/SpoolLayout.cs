namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// Defines the durable spool directory layout under the configured data root.
/// </summary>
public sealed class SpoolLayout
{
    public SpoolLayout(string dataRootPath)
    {
        if (string.IsNullOrWhiteSpace(dataRootPath))
        {
            throw new ArgumentException("Data root path must not be empty.", nameof(dataRootPath));
        }

        RootPath = Path.GetFullPath(dataRootPath);
        SpoolPath = Path.Combine(RootPath, "spool");
        IncomingPath = Path.Combine(SpoolPath, "incoming");
        ObjectsPath = Path.Combine(SpoolPath, "objects");
        QuarantinePath = Path.Combine(SpoolPath, "quarantine");
        TempPath = Path.Combine(SpoolPath, "temp");
        RestorePath = Path.Combine(SpoolPath, "restore");
    }

    public string RootPath { get; }

    public string SpoolPath { get; }

    public string IncomingPath { get; }

    public string ObjectsPath { get; }

    public string QuarantinePath { get; }

    public string TempPath { get; }

    public string RestorePath { get; }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(IncomingPath);
        Directory.CreateDirectory(ObjectsPath);
        Directory.CreateDirectory(QuarantinePath);
        Directory.CreateDirectory(TempPath);
        Directory.CreateDirectory(RestorePath);
    }

    public static string GetObjectRelativePath(Guid objectId)
    {
        var hex = objectId.ToString("N");
        return Path.Combine("spool", "objects", hex[..2], hex[2..4], $"{objectId:D}.dcm");
    }

    public string ResolvePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("Relative path must not be empty.", nameof(relativePath));
        }

        if (Path.IsPathRooted(relativePath))
        {
            throw new ArgumentException("Relative path must not be rooted.", nameof(relativePath));
        }

        var normalized = relativePath.Replace('\\', '/');
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(segment => segment == "."))
        {
            throw new ArgumentException("Relative path must not contain traversal segments.", nameof(relativePath));
        }

        var fullPath = Path.GetFullPath(Path.Combine(RootPath, normalized));
        var rootWithSeparator = RootPath.EndsWith(Path.DirectorySeparatorChar)
            ? RootPath
            : RootPath + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(rootWithSeparator, StringComparison.Ordinal))
        {
            throw new ArgumentException("Relative path resolves outside the data root.", nameof(relativePath));
        }

        if (segments.Any(segment => segment == ".."))
        {
            throw new ArgumentException("Relative path must not contain traversal segments.", nameof(relativePath));
        }

        return fullPath;
    }
}
