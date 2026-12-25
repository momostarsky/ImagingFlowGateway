using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Lifecycle;

/// <summary>
/// 恢复规划：按 Study/Series 精确筛选已验证候选并按 ObjectId 去重（重复恢复不产生重复对象）。
/// </summary>
public static class RestorePlanner
{
    public static IReadOnlyList<RestoreSourceCandidate> Select(
        IReadOnlyList<RestoreSourceCandidate> candidates,
        string? studyInstanceUid,
        string? seriesInstanceUid)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var study = Normalize(studyInstanceUid);
        var series = Normalize(seriesInstanceUid);
        if (study is null && series is null)
        {
            return [];
        }

        var seen = new HashSet<Guid>();
        return candidates
            .Where(candidate => candidate.ObjectId != Guid.Empty)
            .Where(candidate => study is null || string.Equals(candidate.StudyUid, study, StringComparison.Ordinal))
            .Where(candidate => series is null || string.Equals(candidate.SeriesUid, series, StringComparison.Ordinal))
            .OrderBy(candidate => candidate.ObjectId)
            .ThenBy(candidate => candidate.CopyId)
            .Where(candidate => seen.Add(candidate.ObjectId))
            .ToArray();
    }

    public static bool IsValidUid(string? value, out string? normalized)
    {
        normalized = Normalize(value);
        if (normalized is null || normalized.Length > 64)
        {
            return false;
        }

        if (normalized.StartsWith('.') || normalized.EndsWith('.') || normalized.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var character in normalized)
        {
            if (character != '.' && (character < '0' || character > '9'))
            {
                return false;
            }
        }

        return true;
    }

    private static string? Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// 恢复临时区与本地对象路径解析：所有路径必须落在数据根目录内。
/// </summary>
public sealed class RestorePathResolver
{
    private readonly string _rootPath;

    public RestorePathResolver(GatewayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.DataRootPath))
        {
            throw new ArgumentException("Data root path must not be empty.", nameof(options));
        }

        _rootPath = Path.GetFullPath(options.DataRootPath);
        SpoolPath = Path.Combine(_rootPath, "spool");
        RestorePath = Path.Combine(SpoolPath, "restore");
    }

    public string RootPath => _rootPath;

    public string SpoolPath { get; }

    public string RestorePath { get; }

    public string ResolveLocalPath(string relativePath)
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
        if (segments.Length == 0 || segments.Any(segment => segment is "." or ".."))
        {
            throw new ArgumentException("Relative path must not contain traversal segments.", nameof(relativePath));
        }

        var fullPath = Path.GetFullPath(Path.Combine(_rootPath, normalized));
        var rootWithSeparator = _rootPath.EndsWith(Path.DirectorySeparatorChar)
            ? _rootPath
            : _rootPath + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootWithSeparator, StringComparison.Ordinal))
        {
            throw new ArgumentException("Relative path resolves outside the data root.", nameof(relativePath));
        }

        return fullPath;
    }

    public string BuildTempPath(Guid restoreJobId, Guid objectId)
    {
        var directory = Path.Combine(RestorePath, restoreJobId.ToString("N"));
        return Path.Combine(directory, $"{objectId:D}.part");
    }

    public static async Task DownloadToTempAsync(
        IRemoteStorageAdapter adapter,
        string remotePath,
        string tempPath,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(tempPath);
        var directory = Path.GetDirectoryName(tempPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var remote = await adapter.ReadAsync(remotePath, 0, cancellationToken).ConfigureAwait(false);
        await using var temp = new FileStream(
            tempPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await remote.CopyToAsync(temp, 64 * 1024, cancellationToken).ConfigureAwait(false);
        await temp.FlushAsync(cancellationToken).ConfigureAwait(false);
        temp.Flush(flushToDisk: true);
    }

    public static void MoveIntoPlace(string tempPath, string finalPath)
    {
        var directory = Path.GetDirectoryName(finalPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.Move(tempPath, finalPath, overwrite: true);
    }

    public static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void TryCleanupJobDirectory(Guid restoreJobId)
    {
        var directory = Path.Combine(RestorePath, restoreJobId.ToString("N"));
        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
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
