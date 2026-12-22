namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// Tracks whether this worker currently holds the exclusive Spool volume lock.
/// </summary>
public sealed class SpoolVolumeLockState
{
    private int _held;

    public bool IsHeld => Volatile.Read(ref _held) == 1;

    public void MarkHeld() => Interlocked.Exchange(ref _held, 1);

    public void MarkReleased() => Interlocked.Exchange(ref _held, 0);
}
