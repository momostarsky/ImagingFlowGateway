using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Storage;

namespace ImagingFlow.Gateway.UnitTests.Storage;

public sealed class StorageProtectionStateMachineTests
{
    private static StorageOptions DefaultOptions() => new()
    {
        WarningFreePercent = 20,
        CriticalFreePercent = 10,
        MinimumFreeSpaceBytes = 0,
        EmergencyReserveBytes = 100,
        RecoveryHysteresisPercent = 5,
        RecoveryBufferBytes = 0,
    };

    [Theory]
    [InlineData(1000, 500, 50)]
    [InlineData(1000, 0, 0)]
    [InlineData(1000, 1000, 100)]
    [InlineData(0, 100, 0)]
    public void ComputeFreePercent_ReturnsClampedPercentage(long capacity, long free, double expected)
    {
        Assert.Equal(expected, StorageProtectionStateMachine.ComputeFreePercent(capacity, free), 3);
    }

    [Fact]
    public void Evaluate_NormalToWarningAtExactlyWarningThreshold()
    {
        var options = DefaultOptions();

        var status = StorageProtectionStateMachine.Evaluate(StorageVolumeStatus.Normal, 1000, 200, options);

        Assert.Equal(StorageVolumeStatus.Warning, status);
    }

    [Fact]
    public void Evaluate_NormalStaysNormalAboveWarningThreshold()
    {
        var options = DefaultOptions();

        var status = StorageProtectionStateMachine.Evaluate(StorageVolumeStatus.Normal, 1000, 201, options);

        Assert.Equal(StorageVolumeStatus.Normal, status);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(5)]
    public void Evaluate_EntersCriticalAtPercentThreshold(long percentFree)
    {
        var options = DefaultOptions();
        var free = percentFree * 10;
        var capacity = 1000;

        var status = StorageProtectionStateMachine.Evaluate(StorageVolumeStatus.Warning, capacity, free, options);

        Assert.Equal(StorageVolumeStatus.Critical, status);
    }

    [Fact]
    public void Evaluate_EntersCriticalByAbsoluteThreshold_EvenWhenPercentHealthy()
    {
        var options = DefaultOptions();

        var status = StorageProtectionStateMachine.Evaluate(StorageVolumeStatus.Normal, 1_000_000, 100, options);

        Assert.Equal(StorageVolumeStatus.Critical, status);
    }

    [Fact]
    public void Evaluate_CriticalGoesToRecoveryBeforeNormal()
    {
        var options = DefaultOptions();

        var recovery = StorageProtectionStateMachine.Evaluate(
            StorageVolumeStatus.Critical,
            1000,
            500,
            options);
        Assert.Equal(StorageVolumeStatus.Recovery, recovery);

        var normal = StorageProtectionStateMachine.Evaluate(
            StorageVolumeStatus.Recovery,
            1000,
            500,
            options);
        Assert.Equal(StorageVolumeStatus.Normal, normal);
    }

    [Fact]
    public void Evaluate_RecoveryRequiresPercentHysteresis()
    {
        var options = DefaultOptions();
        // Critical=10, hysteresis=5 => recovery requires >=15% and >=100 bytes.
        Assert.Equal(
            StorageVolumeStatus.Recovery,
            StorageProtectionStateMachine.Evaluate(StorageVolumeStatus.Recovery, 1000, 149, options));

        Assert.Equal(
            StorageVolumeStatus.Normal,
            StorageProtectionStateMachine.Evaluate(StorageVolumeStatus.Recovery, 1000, 150, options));
    }

    [Fact]
    public void Evaluate_RecoveryRequiresByteBuffer()
    {
        var options = DefaultOptions();
        options.MinimumFreeSpaceBytes = 1000;
        options.EmergencyReserveBytes = 500;
        options.RecoveryBufferBytes = 200;

        // Percent is healthy but bytes only meet critical threshold (1500), not recovery threshold (1700).
        var belowBytes = StorageProtectionStateMachine.Evaluate(
            StorageVolumeStatus.Recovery,
            10_000,
            1600,
            options);
        Assert.Equal(StorageVolumeStatus.Recovery, belowBytes);

        var atBytes = StorageProtectionStateMachine.Evaluate(
            StorageVolumeStatus.Recovery,
            10_000,
            1700,
            options);
        Assert.Equal(StorageVolumeStatus.Normal, atBytes);
    }

    [Fact]
    public void Evaluate_RecoveryDropsBackToCriticalWhenThresholdBreachedAgain()
    {
        var options = DefaultOptions();

        var status = StorageProtectionStateMachine.Evaluate(StorageVolumeStatus.Recovery, 1000, 100, options);

        Assert.Equal(StorageVolumeStatus.Critical, status);
    }

    [Fact]
    public void Evaluate_WarningGoesToNormalOnlyAboveWarningThreshold()
    {
        var options = DefaultOptions();

        Assert.Equal(
            StorageVolumeStatus.Warning,
            StorageProtectionStateMachine.Evaluate(StorageVolumeStatus.Warning, 1000, 200, options));
        Assert.Equal(
            StorageVolumeStatus.Normal,
            StorageProtectionStateMachine.Evaluate(StorageVolumeStatus.Warning, 1000, 201, options));
    }

    [Fact]
    public void Evaluate_ReceptionAllowed_OnlyForNormalAndWarning()
    {
        var options = DefaultOptions();
        var normal = StorageProtectionStateMachine.Evaluate(StorageVolumeStatus.Normal, 1000, 900, options);
        var warning = StorageProtectionStateMachine.Evaluate(StorageVolumeStatus.Normal, 1000, 150, options);
        var critical = StorageProtectionStateMachine.Evaluate(StorageVolumeStatus.Normal, 1000, 50, options);
        var recovery = StorageProtectionStateMachine.Evaluate(StorageVolumeStatus.Critical, 1000, 500, options);

        Assert.True(ReceptionAllowed(normal));
        Assert.True(ReceptionAllowed(warning));
        Assert.False(ReceptionAllowed(critical));
        Assert.False(ReceptionAllowed(recovery));
    }

    private static bool ReceptionAllowed(StorageVolumeStatus status)
        => status is StorageVolumeStatus.Normal or StorageVolumeStatus.Warning;

    [Fact]
    public void CriticalAndRecoveryThresholds_IncludeMinimumFreeSpaceAndReserve()
    {
        var options = DefaultOptions();
        options.MinimumFreeSpaceBytes = 1000;

        Assert.Equal(1100, StorageProtectionStateMachine.CriticalFreeThresholdBytes(options));
        Assert.Equal(1100, StorageProtectionStateMachine.RecoveryFreeThresholdBytes(options));
    }
}
