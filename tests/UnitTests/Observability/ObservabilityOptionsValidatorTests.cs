using ImagingFlow.Gateway.Core.Configuration;

namespace UnitTests.Observability;

public sealed class ObservabilityOptionsValidatorTests
{
    [Fact]
    public void Validate_Defaults_ReturnsNoErrors()
    {
        var errors = ObservabilityOptionsValidator.Validate(new ObservabilityOptions());

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_ZeroCooldown_IsAllowed()
    {
        var options = new ObservabilityOptions { AlertCooldownSeconds = 0 };

        var errors = ObservabilityOptionsValidator.Validate(options);

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_InvalidValues_ReportEachProperty()
    {
        var options = new ObservabilityOptions
        {
            MetricsRefreshIntervalSeconds = 0,
            AlertEvaluationIntervalSeconds = -1,
            AlertCooldownSeconds = -1,
            DeadLetterGrowthThreshold = 0,
            DeadLetterGrowthWindowMinutes = 0,
            DicomListenerHeartbeatIntervalSeconds = 0,
            DicomListenerHeartbeatTimeoutSeconds = 0,
            HealthCheckTimeoutSeconds = 0,
        };

        var errors = ObservabilityOptionsValidator.Validate(options);

        Assert.Equal(8, errors.Count);
        Assert.Contains(errors, error => error.Contains("MetricsRefreshIntervalSeconds", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("AlertEvaluationIntervalSeconds", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("AlertCooldownSeconds", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("DeadLetterGrowthThreshold", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("DeadLetterGrowthWindowMinutes", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("DicomListenerHeartbeatIntervalSeconds", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("DicomListenerHeartbeatTimeoutSeconds", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("HealthCheckTimeoutSeconds", StringComparison.Ordinal));
        Assert.All(errors, error => Assert.StartsWith("Observability:", error, StringComparison.Ordinal));
    }
}
