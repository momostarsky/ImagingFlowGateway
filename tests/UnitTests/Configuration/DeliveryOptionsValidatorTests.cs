using ImagingFlow.Gateway.Core.Configuration;

namespace ImagingFlow.Gateway.UnitTests.Configuration;

public sealed class DeliveryOptionsValidatorTests
{
    [Fact]
    public void Validate_Passes_ForDefaults()
    {
        var errors = DeliveryOptionsValidator.Validate(new DeliveryOptions());

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_Throws_ForNullOptions()
    {
        Assert.Throws<ArgumentNullException>(() => DeliveryOptionsValidator.Validate(null!));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(DeliveryOptionsValidator.MaxWorkerCount + 1)]
    public void Validate_Rejects_WorkerCountOutOfRange(int workerCount)
    {
        var options = new DeliveryOptions { WorkerCount = workerCount };

        var errors = DeliveryOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("Delivery:WorkerCount", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(DeliveryOptionsValidator.MaxWorkerCount)]
    public void Validate_Accepts_WorkerCountBoundaries(int workerCount)
    {
        var options = new DeliveryOptions
        {
            WorkerCount = workerCount,
            LeaseDurationSeconds = 60,
            LeaseRenewSeconds = 20,
        };

        Assert.Empty(DeliveryOptionsValidator.Validate(options));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Validate_Rejects_LeaseDurationNotPositive(int durationSeconds)
    {
        var options = new DeliveryOptions { LeaseDurationSeconds = durationSeconds };

        var errors = DeliveryOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("Delivery:LeaseDurationSeconds", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_Rejects_LeaseRenewNotPositive(int renewSeconds)
    {
        var options = new DeliveryOptions { LeaseRenewSeconds = renewSeconds };

        var errors = DeliveryOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("Delivery:LeaseRenewSeconds", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(60, 60)]
    [InlineData(60, 61)]
    public void Validate_Rejects_LeaseRenewNotLessThanDuration(int durationSeconds, int renewSeconds)
    {
        var options = new DeliveryOptions
        {
            LeaseDurationSeconds = durationSeconds,
            LeaseRenewSeconds = renewSeconds,
        };

        var errors = DeliveryOptionsValidator.Validate(options);

        Assert.Contains(
            errors,
            error => error.Contains("Delivery:LeaseRenewSeconds must be less than", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ReportsAllErrors_ForInvalidValues()
    {
        var options = new DeliveryOptions
        {
            WorkerCount = 0,
            LeaseDurationSeconds = 0,
            LeaseRenewSeconds = 0,
        };

        var errors = DeliveryOptionsValidator.Validate(options);

        Assert.Equal(3, errors.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_Rejects_BaseRetryDelayNotPositive(int delaySeconds)
    {
        var options = new DeliveryOptions { BaseRetryDelaySeconds = delaySeconds };

        var errors = DeliveryOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("Delivery:BaseRetryDelaySeconds", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_Rejects_MaxRetryDelayNotPositive(int delaySeconds)
    {
        var options = new DeliveryOptions { MaxRetryDelaySeconds = delaySeconds };

        var errors = DeliveryOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("Delivery:MaxRetryDelaySeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Rejects_MaxRetryDelayLessThanBase()
    {
        var options = new DeliveryOptions
        {
            BaseRetryDelaySeconds = 10,
            MaxRetryDelaySeconds = 5,
        };

        var errors = DeliveryOptionsValidator.Validate(options);

        Assert.Contains(
            errors,
            error => error.Contains("Delivery:MaxRetryDelaySeconds must be greater than or equal to", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1)]
    [InlineData(2)]
    public void Validate_Rejects_JitterRatioOutOfRange(double jitterRatio)
    {
        var options = new DeliveryOptions { RetryJitterRatio = jitterRatio };

        var errors = DeliveryOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("Delivery:RetryJitterRatio", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1, 1, 0)]
    [InlineData(5, 300, 0.2)]
    [InlineData(5, 300, 0.99)]
    public void Validate_Accepts_RetryBoundaries(int baseSeconds, int maxSeconds, double jitterRatio)
    {
        var options = new DeliveryOptions
        {
            BaseRetryDelaySeconds = baseSeconds,
            MaxRetryDelaySeconds = maxSeconds,
            RetryJitterRatio = jitterRatio,
        };

        Assert.Empty(DeliveryOptionsValidator.Validate(options));
    }
}
