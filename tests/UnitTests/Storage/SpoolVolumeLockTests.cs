using ImagingFlow.Gateway.Storage;

namespace ImagingFlow.Gateway.UnitTests.Storage;

public sealed class SpoolVolumeLockTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ifgw-lock-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Acquire_Throws_ForNullLayout()
    {
        Assert.Throws<ArgumentNullException>(() => SpoolVolumeLock.Acquire(null!));
    }

    [Fact]
    public void Acquire_CreatesLockFileWithProcessInfo()
    {
        var layout = new SpoolLayout(_root);

        var volumeLock = SpoolVolumeLock.Acquire(layout);
        var lockFilePath = volumeLock.LockFilePath;
        volumeLock.Dispose();

        Assert.Equal(Path.Combine(layout.SpoolPath, SpoolVolumeLock.LockFileName), lockFilePath);
        Assert.True(File.Exists(lockFilePath));
        var content = File.ReadAllText(lockFilePath);
        Assert.Contains(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), content, StringComparison.Ordinal);
    }

    [Fact]
    public void Acquire_ThrowsConflict_WhenAlreadyLocked()
    {
        var layout = new SpoolLayout(_root);
        using var first = SpoolVolumeLock.Acquire(layout);

        var exception = Assert.Throws<SpoolVolumeLockException>(() => SpoolVolumeLock.Acquire(layout));

        Assert.IsAssignableFrom<IOException>(exception);
        Assert.Contains("already locked", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispose_ReleasesLock_SoAnotherInstanceCanAcquire()
    {
        var layout = new SpoolLayout(_root);
        var first = SpoolVolumeLock.Acquire(layout);
        first.Dispose();
        first.Dispose();

        using var second = SpoolVolumeLock.Acquire(layout);

        Assert.True(File.Exists(second.LockFilePath));
    }
}
