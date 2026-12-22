namespace ImagingFlow.Gateway.Core.Configuration;

/// <summary>
/// Configures queue scheduler workers and job lease timing.
/// </summary>
public sealed class DeliveryOptions
{
    public const string SectionName = "Delivery";

    public int WorkerCount { get; set; } = 2;

    public int LeaseDurationSeconds { get; set; } = 60;

    public int LeaseRenewSeconds { get; set; } = 20;
}
