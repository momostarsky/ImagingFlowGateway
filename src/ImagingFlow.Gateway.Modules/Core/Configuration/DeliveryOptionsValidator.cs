namespace ImagingFlow.Gateway.Core.Configuration;

public static class DeliveryOptionsValidator
{
    public const int MaxWorkerCount = 16;

    public static IReadOnlyList<string> Validate(DeliveryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();

        if (options.WorkerCount is < 1 or > MaxWorkerCount)
        {
            errors.Add($"Delivery:WorkerCount must be between 1 and {MaxWorkerCount}.");
        }

        if (options.LeaseDurationSeconds <= 0)
        {
            errors.Add("Delivery:LeaseDurationSeconds must be greater than zero.");
        }

        if (options.LeaseRenewSeconds <= 0)
        {
            errors.Add("Delivery:LeaseRenewSeconds must be greater than zero.");
        }
        else if (options.LeaseDurationSeconds > 0 && options.LeaseRenewSeconds >= options.LeaseDurationSeconds)
        {
            errors.Add("Delivery:LeaseRenewSeconds must be less than Delivery:LeaseDurationSeconds.");
        }

        return errors;
    }
}
