using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// A single in-flight C-STORE reservation. Commit or Release is idempotent and terminal.
/// </summary>
public sealed class StorageReservationLease : IStorageReservationLease
{
    private readonly StorageReservationManager _manager;
    private long _reservedBytes;
    private long _writtenBytes;
    private int _finalized;

    internal StorageReservationLease(StorageReservationManager manager, Guid leaseId, long initialReservedBytes)
    {
        _manager = manager;
        LeaseId = leaseId;
        _reservedBytes = initialReservedBytes;
    }

    public Guid LeaseId { get; }

    public long ReservedBytes => Interlocked.Read(ref _reservedBytes);

    public long WrittenBytes => Interlocked.Read(ref _writtenBytes);

    public bool IsActive => Volatile.Read(ref _finalized) == 0;

    public Task<bool> EnsureCapacityAsync(long totalWrittenBytes, CancellationToken cancellationToken)
    {
        if (totalWrittenBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalWrittenBytes), "Written bytes must not be negative.");
        }

        if (!IsActive)
        {
            return Task.FromResult(false);
        }

        return _manager.EnsureLeaseCapacityAsync(this, totalWrittenBytes, cancellationToken);
    }

    public void Commit(long actualBytes)
    {
        if (actualBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actualBytes), "Actual bytes must not be negative.");
        }

        if (Interlocked.Exchange(ref _finalized, 1) != 0)
        {
            return;
        }

        _manager.FinalizeLease(this, actualBytes);
    }

    public void Release()
    {
        if (Interlocked.Exchange(ref _finalized, 1) != 0)
        {
            return;
        }

        _manager.FinalizeLease(this, 0);
    }

    public ValueTask DisposeAsync()
    {
        Release();
        return ValueTask.CompletedTask;
    }

    internal void SetReservedBytes(long reservedBytes) => Interlocked.Exchange(ref _reservedBytes, reservedBytes);

    internal void SetWrittenBytes(long writtenBytes) => Interlocked.Exchange(ref _writtenBytes, writtenBytes);
}
