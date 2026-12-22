namespace ImagingFlow.Gateway.Delivery;

public sealed class TransferDeliveryOptions
{
    public int MaxAttempts { get; set; } = 5;

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan BaseRetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(5);

    public double JitterRatio { get; set; } = 0.2;
}
