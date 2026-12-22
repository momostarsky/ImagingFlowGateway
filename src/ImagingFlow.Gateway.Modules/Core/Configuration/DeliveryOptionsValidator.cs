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

        if (options.BaseRetryDelaySeconds <= 0)
        {
            errors.Add("Delivery:BaseRetryDelaySeconds must be greater than zero.");
        }

        if (options.MaxRetryDelaySeconds <= 0)
        {
            errors.Add("Delivery:MaxRetryDelaySeconds must be greater than zero.");
        }
        else if (options.BaseRetryDelaySeconds > 0 && options.MaxRetryDelaySeconds < options.BaseRetryDelaySeconds)
        {
            errors.Add("Delivery:MaxRetryDelaySeconds must be greater than or equal to Delivery:BaseRetryDelaySeconds.");
        }

        if (options.RetryJitterRatio < 0 || options.RetryJitterRatio >= 1)
        {
            errors.Add("Delivery:RetryJitterRatio must be between 0 (inclusive) and 1 (exclusive).");
        }

        return errors;
    }
}
