using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// Samples the filesystem hosting the spool directory using <see cref="DriveInfo"/>.
/// </summary>
public sealed class FileSystemDiskCapacityProbe : IDiskCapacityProbe
{
    public const string ProbeFailedErrorCode = "CAPACITY_PROBE_FAILED";

    public DiskCapacitySample Sample(string spoolPath)
    {
        if (string.IsNullOrWhiteSpace(spoolPath))
        {
            return new DiskCapacitySample(false, 0, 0, 0, ProbeFailedErrorCode);
        }

        try
        {
            var fullPath = Path.GetFullPath(spoolPath);
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(root))
            {
                return new DiskCapacitySample(false, 0, 0, 0, ProbeFailedErrorCode);
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return new DiskCapacitySample(false, 0, 0, 0, ProbeFailedErrorCode);
            }

            var usedBytes = ComputeDirectoryBytes(fullPath);
            return new DiskCapacitySample(
                true,
                drive.TotalSize,
                drive.AvailableFreeSpace,
                usedBytes,
                null);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return new DiskCapacitySample(false, 0, 0, 0, ProbeFailedErrorCode);
        }
    }

    private static long ComputeDirectoryBytes(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            return 0;
        }

        long total = 0;
        var pending = new Stack<string>();
        pending.Push(directoryPath);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            string[] entries;
            try
            {
                entries = Directory.GetFileSystemEntries(current);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                try
                {
                    if (Directory.Exists(entry))
                    {
                        pending.Push(entry);
                    }
                    else
                    {
                        total = SaturatingAdd(total, new FileInfo(entry).Length);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Skip entries that disappear or become inaccessible during sampling.
                }
            }
        }

        return total;
    }

    private static long SaturatingAdd(long left, long right)
        => long.MaxValue - left < right ? long.MaxValue : left + right;
}
