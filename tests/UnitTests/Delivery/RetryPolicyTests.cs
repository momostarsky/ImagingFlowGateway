using ImagingFlow.Gateway.Delivery;

namespace ImagingFlow.Gateway.UnitTests.Delivery;

public sealed class RetryPolicyTests
{
    private static TransferDeliveryOptions Options(
        int maxAttempts = 5,
        TimeSpan? baseDelay = null,
        TimeSpan? maxDelay = null,
        double jitter = 0.2) => new()
        {
            MaxAttempts = maxAttempts,
            BaseRetryDelay = baseDelay ?? TimeSpan.FromSeconds(5),
            MaxRetryDelay = maxDelay ?? TimeSpan.FromMinutes(5),
            JitterRatio = jitter,
        };

    [Fact]
    public void TransferDeliveryOptions_Defaults_MatchPlan()
    {
        var options = new TransferDeliveryOptions();

        Assert.Equal(5, options.MaxAttempts);
        Assert.Equal(TimeSpan.FromSeconds(5), options.BaseRetryDelay);
        Assert.Equal(TimeSpan.FromMinutes(5), options.MaxRetryDelay);
        Assert.Equal(0.2, options.JitterRatio);
    }

    [Fact]
    public void Constructor_Throws_WhenOptionsInvalid()
    {
        Assert.Throws<ArgumentNullException>(() => new RetryPolicy(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RetryPolicy(Options(maxAttempts: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RetryPolicy(Options(baseDelay: TimeSpan.Zero)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RetryPolicy(Options(baseDelay: TimeSpan.FromSeconds(-1))));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RetryPolicy(Options(
            baseDelay: TimeSpan.FromSeconds(10),
            maxDelay: TimeSpan.FromSeconds(5))));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RetryPolicy(Options(jitter: -0.01)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RetryPolicy(Options(jitter: 1)));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(4, 40)]
    [InlineData(5, 80)]
    [InlineData(6, 160)]
    [InlineData(7, 300)]
    [InlineData(20, 300)]
    [InlineData(1000, 300)]
    public void ComputeBaseDelay_UsesExponentialBackoffCappedAtMax(int attemptNumber, int expectedSeconds)
    {
        var policy = new RetryPolicy(Options());

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), policy.ComputeBaseDelay(attemptNumber));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ComputeDelay_Throws_ForNonPositiveAttempt(int attemptNumber)
    {
        var policy = new RetryPolicy(Options());

        Assert.Throws<ArgumentOutOfRangeException>(() => policy.ComputeBaseDelay(attemptNumber));
        Assert.Throws<ArgumentOutOfRangeException>(() => policy.ComputeDelay(attemptNumber));
    }

    [Fact]
    public void ComputeDelay_WithJitterExtremes_AppliesConfiguredBounds()
    {
        var low = new RetryPolicy(Options(), () => 0);
        var middle = new RetryPolicy(Options(), () => 0.5);
        var high = new RetryPolicy(Options(), () => 1);

        Assert.Equal(TimeSpan.FromSeconds(4), low.ComputeDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(5), middle.ComputeDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(6), high.ComputeDelay(1));

        Assert.Equal(TimeSpan.FromSeconds(240), low.ComputeDelay(7));
        Assert.Equal(TimeSpan.FromSeconds(300), middle.ComputeDelay(7));
        Assert.Equal(TimeSpan.FromSeconds(360), high.ComputeDelay(7));
    }

    [Fact]
    public void ComputeDelay_WithQuarterJitter_ProducesDeterministicValue()
    {
        var policy = new RetryPolicy(Options(), () => 0.25);

        // 基础延迟 5s × (1 + ((0.25 * 2 - 1) * 0.2)) = 4.5s
        Assert.Equal(4.5, policy.ComputeDelay(1).TotalSeconds, precision: 6);
        // 基础延迟 10s → 9s
        Assert.Equal(9.0, policy.ComputeDelay(2).TotalSeconds, precision: 6);
    }

    [Fact]
    public void ComputeDelay_WithZeroJitter_DoesNotCallRandomSource()
    {
        var calls = 0;
        var policy = new RetryPolicy(
            Options(jitter: 0),
            () =>
            {
                calls++;
                return 0.5;
            });

        Assert.Equal(TimeSpan.FromSeconds(5), policy.ComputeDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(300), policy.ComputeDelay(7));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void ComputeDelay_ClampsOutOfRangeRandomSourceOutput()
    {
        var high = new RetryPolicy(Options(), () => 2);
        var low = new RetryPolicy(Options(), () => -1);

        Assert.Equal(TimeSpan.FromSeconds(6), high.ComputeDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(4), low.ComputeDelay(1));
    }

    [Fact]
    public void ComputeDelay_DefaultRandomSource_StaysWithinJitterRange()
    {
        var policy = new RetryPolicy(Options());

        for (var i = 0; i < 100; i++)
        {
            var delay = policy.ComputeDelay(3).TotalSeconds;
            Assert.InRange(delay, 16.0, 24.0);
        }
    }

    [Fact]
    public void ComputeDelay_CallsRandomSourceOncePerCall()
    {
        var calls = 0;
        var policy = new RetryPolicy(
            Options(),
            () =>
            {
                calls++;
                return 0.5;
            });

        policy.ComputeDelay(1);
        policy.ComputeDelay(2);

        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(1, false, true)]
    [InlineData(4, false, true)]
    [InlineData(5, true, false)]
    [InlineData(6, true, false)]
    public void MaxAttemptsBoundary_ReflectsCompletedAttempts(int completedAttempts, bool reached, bool remaining)
    {
        var policy = new RetryPolicy(Options());

        Assert.Equal(reached, policy.IsMaxAttemptsReached(completedAttempts));
        Assert.Equal(remaining, policy.HasAttemptsRemaining(completedAttempts));
    }

    [Fact]
    public void MaxAttemptsBoundary_HonorsCustomMaxAttempts()
    {
        var policy = new RetryPolicy(Options(maxAttempts: 1));

        Assert.True(policy.IsMaxAttemptsReached(1));
        Assert.False(policy.HasAttemptsRemaining(1));
        Assert.False(policy.IsMaxAttemptsReached(0));
        Assert.True(policy.HasAttemptsRemaining(0));
    }
}
