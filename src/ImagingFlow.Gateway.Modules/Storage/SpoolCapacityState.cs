using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// Thread-safe in-memory holder for the latest capacity protection snapshot.
/// </summary>
public sealed class SpoolCapacityState : ISpoolCapacityState
{
    private StorageCapacitySnapshot? _current;
    private long _reservedBytes;

    public StorageCapacitySnapshot? Current => Volatile.Read(ref _current);

    public long ReservedBytes => Interlocked.Read(ref _reservedBytes);

    public void Publish(StorageCapacitySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Volatile.Write(ref _current, snapshot);
    }

    public void SetReservedBytes(long reservedBytes)
    {
        if (reservedBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(reservedBytes), "Reserved bytes must not be negative.");
        }

        Interlocked.Exchange(ref _reservedBytes, reservedBytes);
    }
}
