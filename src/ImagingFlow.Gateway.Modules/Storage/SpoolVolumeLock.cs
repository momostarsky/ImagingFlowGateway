namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// Acquires an exclusive, process-lifetime lock on a spool volume so only one gateway instance
/// can own the volume and its capacity reservations.
/// </summary>
public sealed class SpoolVolumeLock : IDisposable
{
    public const string LockFileName = ".volume.lock";

    private readonly FileStream _stream;
    private bool _disposed;

    private SpoolVolumeLock(string lockFilePath, FileStream stream)
    {
        LockFilePath = lockFilePath;
        _stream = stream;
    }

    public string LockFilePath { get; }

    public static SpoolVolumeLock Acquire(SpoolLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);

        layout.EnsureDirectories();
        var lockFilePath = Path.Combine(layout.SpoolPath, LockFileName);

        FileStream stream;
        try
        {
            stream = new FileStream(
                lockFilePath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.WriteThrough);
        }
        catch (IOException exception)
        {
            throw new SpoolVolumeLockException(
                $"Spool volume '{layout.SpoolPath}' is already locked by another gateway instance.",
                exception);
        }

        try
        {
            stream.SetLength(0);
            using var writer = new StreamWriter(stream, leaveOpen: true);
            writer.Write($"{Environment.ProcessId}\n{DateTimeOffset.UtcNow:O}\n");
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        return new SpoolVolumeLock(lockFilePath, stream);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stream.Dispose();
    }
}

public sealed class SpoolVolumeLockException : IOException
{
    public SpoolVolumeLockException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
