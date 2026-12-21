using ImagingFlow.Gateway.Dicom;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomResourceLimiterTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_Throws_WhenMaxConcurrentStoresNotPositive(int maxConcurrentStores)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DicomResourceLimiter(maxConcurrentStores));
    }

    [Fact]
    public void Constructor_ExposesConfiguredLimit()
    {
        using var limiter = new DicomResourceLimiter(3);

        Assert.Equal(3, limiter.MaxConcurrentStores);
        Assert.Equal(3, limiter.AvailableStoreSlots);
    }

    [Fact]
    public void TryAcquireStoreSlot_ReturnsFalse_WhenLimitReached()
    {
        using var limiter = new DicomResourceLimiter(2);

        Assert.True(limiter.TryAcquireStoreSlot());
        Assert.True(limiter.TryAcquireStoreSlot());
        Assert.False(limiter.TryAcquireStoreSlot());
        Assert.Equal(0, limiter.AvailableStoreSlots);
    }

    [Fact]
    public void ReleaseStoreSlot_RestoresAvailableSlot()
    {
        using var limiter = new DicomResourceLimiter(1);

        Assert.True(limiter.TryAcquireStoreSlot());
        Assert.False(limiter.TryAcquireStoreSlot());

        limiter.ReleaseStoreSlot();

        Assert.Equal(1, limiter.AvailableStoreSlots);
        Assert.True(limiter.TryAcquireStoreSlot());
    }

    [Fact]
    public void Dispose_ReleasesSemaphore()
    {
        var limiter = new DicomResourceLimiter(1);

        limiter.Dispose();

        Assert.Throws<ObjectDisposedException>(() => limiter.TryAcquireStoreSlot());
    }
}
