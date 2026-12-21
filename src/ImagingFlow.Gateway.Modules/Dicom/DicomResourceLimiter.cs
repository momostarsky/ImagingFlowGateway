namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Bounds the number of C-STORE requests processed concurrently by the gateway SCP.
/// </summary>
public sealed class DicomResourceLimiter : IDisposable
{
    private readonly SemaphoreSlim _storeSlots;

    public DicomResourceLimiter(int maxConcurrentStores)
    {
        if (maxConcurrentStores <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxConcurrentStores),
                "The maximum number of concurrent C-STORE requests must be greater than zero.");
        }

        MaxConcurrentStores = maxConcurrentStores;
        _storeSlots = new SemaphoreSlim(maxConcurrentStores, maxConcurrentStores);
    }

    public int MaxConcurrentStores { get; }

    public int AvailableStoreSlots => _storeSlots.CurrentCount;

    public bool TryAcquireStoreSlot() => _storeSlots.Wait(0);

    public void ReleaseStoreSlot() => _storeSlots.Release();

    public void Dispose() => _storeSlots.Dispose();
}
