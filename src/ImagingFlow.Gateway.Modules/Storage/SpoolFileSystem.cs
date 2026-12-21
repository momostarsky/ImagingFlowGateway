namespace ImagingFlow.Gateway.Storage;

internal static class SpoolFileSystem
{
    public static void SyncDirectory(string directoryPath)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        try
        {
            using var handle = File.OpenHandle(
                directoryPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                FileOptions.None);
            RandomAccess.FlushToDisk(handle);
        }
        catch (UnauthorizedAccessException)
        {
            // Directory fsync is best-effort on platforms that do not allow opening directories.
        }
        catch (IOException)
        {
            // Directory fsync is best-effort; the file itself has already been flushed.
        }
    }
}
