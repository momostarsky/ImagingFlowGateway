namespace ImagingFlow.Gateway.Core.Configuration;

/// <summary>
/// Configures queue scheduler workers, job lease timing and retry backoff.
/// </summary>
public sealed class DeliveryOptions
{
    public const string SectionName = "Delivery";

    public int WorkerCount { get; set; } = 2;

    public int LeaseDurationSeconds { get; set; } = 60;

    public int LeaseRenewSeconds { get; set; } = 20;

    public int BaseRetryDelaySeconds { get; set; } = 5;

    public int MaxRetryDelaySeconds { get; set; } = 300;

    public double RetryJitterRatio { get; set; } = 0.2;
}
