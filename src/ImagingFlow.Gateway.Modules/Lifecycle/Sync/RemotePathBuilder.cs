using System.Globalization;

namespace ImagingFlow.Gateway.Lifecycle;

/// <summary>
/// 远端路径规则：&lt;remote_root&gt;/&lt;yyyy&gt;/&lt;MM&gt;/&lt;shard&gt;/&lt;object-id&gt;.dcm。
/// 所有相对路径在访问前必须经过穿越校验。
/// </summary>
public static class RemotePathBuilder
{
    public static string BuildRelativePath(Guid objectId, DateTimeOffset localCreatedAt)
    {
        if (objectId == Guid.Empty)
        {
            throw new ArgumentException("Object id must not be empty.", nameof(objectId));
        }

        var timestamp = localCreatedAt.UtcDateTime;
        var id = objectId.ToString("N");
        var shard = id[..2];
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{timestamp:yyyy}/{timestamp:MM}/{shard}/{objectId:D}.dcm");
    }

    public static bool TryResolveUnderRoot(string rootPath, string? relativePath, out string fullPath, out string error)
    {
        fullPath = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(rootPath) || !Path.IsPathRooted(rootPath))
        {
            error = "Remote root path must be an absolute path.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            error = "Remote path must not be empty.";
            return false;
        }

        if (Path.IsPathRooted(relativePath) || relativePath.StartsWith('\\'))
        {
            error = "Remote path must be relative.";
            return false;
        }

        if (relativePath.Contains('\0', StringComparison.Ordinal))
        {
            error = "Remote path contains invalid characters.";
            return false;
        }

        var normalized = relativePath.Replace('\\', '/');
        foreach (var segment in normalized.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
            {
                error = "Remote path contains invalid segments.";
                return false;
            }
        }

        StringComparison comparison;
        string rootFull;
        try
        {
            rootFull = Path.GetFullPath(rootPath);
            var combined = Path.Combine(rootFull, normalized.Replace('/', Path.DirectorySeparatorChar));
            var candidate = Path.GetFullPath(combined);
            comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar) ? rootFull : rootFull + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(prefix, comparison))
            {
                error = "Remote path escapes the configured root.";
                return false;
            }

            fullPath = candidate;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"Remote path is invalid: {exception.Message}";
            return false;
        }
    }
}
