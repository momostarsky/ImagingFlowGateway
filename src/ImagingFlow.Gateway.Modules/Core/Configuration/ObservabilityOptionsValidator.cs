namespace ImagingFlow.Gateway.Core.Configuration;

/// <summary>
/// 校验 <see cref="ObservabilityOptions"/> 的取值范围。
/// </summary>
public static class ObservabilityOptionsValidator
{
    public static IReadOnlyList<string> Validate(ObservabilityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();
        RequirePositive(options.MetricsRefreshIntervalSeconds, "MetricsRefreshIntervalSeconds", errors);
        RequirePositive(options.AlertEvaluationIntervalSeconds, "AlertEvaluationIntervalSeconds", errors);
        if (options.AlertCooldownSeconds < 0)
        {
            errors.Add($"{ObservabilityOptions.SectionName}:AlertCooldownSeconds must be greater than or equal to 0.");
        }

        RequirePositive(options.DeadLetterGrowthThreshold, "DeadLetterGrowthThreshold", errors);
        RequirePositive(options.DeadLetterGrowthWindowMinutes, "DeadLetterGrowthWindowMinutes", errors);
        RequirePositive(options.DicomListenerHeartbeatIntervalSeconds, "DicomListenerHeartbeatIntervalSeconds", errors);
        RequirePositive(options.DicomListenerHeartbeatTimeoutSeconds, "DicomListenerHeartbeatTimeoutSeconds", errors);
        RequirePositive(options.HealthCheckTimeoutSeconds, "HealthCheckTimeoutSeconds", errors);
        return errors;
    }

    private static void RequirePositive(int value, string propertyName, List<string> errors)
    {
        if (value <= 0)
        {
            errors.Add($"{ObservabilityOptions.SectionName}:{propertyName} must be greater than 0.");
        }
    }
}
