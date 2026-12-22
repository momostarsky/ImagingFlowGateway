using ImagingFlow.Gateway.Core.Configuration;

namespace ImagingFlow.Gateway.UnitTests.Configuration;

public sealed class StorageOptionsValidatorTests
{
    [Fact]
    public void Validate_Passes_ForDefaults()
    {
        var errors = StorageOptionsValidator.Validate(new StorageOptions());

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(nameof(StorageOptions.WarningFreePercent))]
    [InlineData(nameof(StorageOptions.CriticalFreePercent))]
    public void Validate_Rejects_OutOfRangePercent(string propertyName)
    {
        var options = new StorageOptions();
        if (propertyName == nameof(StorageOptions.WarningFreePercent))
        {
            options.WarningFreePercent = 0;
        }
        else
        {
            options.CriticalFreePercent = 101;
        }

        var errors = StorageOptionsValidator.Validate(options);

        Assert.NotEmpty(errors);
        Assert.Contains(errors, error => error.Contains(propertyName, StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Rejects_WarningNotAboveCritical()
    {
        var options = new StorageOptions { WarningFreePercent = 10, CriticalFreePercent = 10 };

        var errors = StorageOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("WarningFreePercent", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Rejects_RecoveryHysteresisOverflow()
    {
        var options = new StorageOptions { CriticalFreePercent = 98, RecoveryHysteresisPercent = 5 };

        var errors = StorageOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("RecoveryHysteresisPercent", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(nameof(StorageOptions.MonitorIntervalSeconds))]
    [InlineData(nameof(StorageOptions.RetentionDays))]
    [InlineData(nameof(StorageOptions.InitialReservationBytes))]
    [InlineData(nameof(StorageOptions.ReservationIncrementBytes))]
    [InlineData(nameof(StorageOptions.ReceiveGuardChunkBytes))]
    public void Validate_Rejects_NonPositiveValues(string propertyName)
    {
        var options = new StorageOptions();
        switch (propertyName)
        {
            case nameof(StorageOptions.MonitorIntervalSeconds):
                options.MonitorIntervalSeconds = 0;
                break;
            case nameof(StorageOptions.RetentionDays):
                options.RetentionDays = 0;
                break;
            case nameof(StorageOptions.InitialReservationBytes):
                options.InitialReservationBytes = 0;
                break;
            case nameof(StorageOptions.ReservationIncrementBytes):
                options.ReservationIncrementBytes = 0;
                break;
            case nameof(StorageOptions.ReceiveGuardChunkBytes):
                options.ReceiveGuardChunkBytes = 0;
                break;
        }

        var errors = StorageOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains(propertyName, StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Rejects_NegativeByteSettings()
    {
        var options = new StorageOptions
        {
            MinimumFreeSpaceBytes = -1,
            EmergencyReserveBytes = -1,
            RecoveryBufferBytes = -1,
        };

        var errors = StorageOptionsValidator.Validate(options);

        Assert.Equal(3, errors.Count);
    }

    [Fact]
    public void Validate_AllowsZeroByteSettings()
    {
        var options = new StorageOptions
        {
            MinimumFreeSpaceBytes = 0,
            EmergencyReserveBytes = 0,
            RecoveryBufferBytes = 0,
        };

        Assert.Empty(StorageOptionsValidator.Validate(options));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    public void IsHighRiskCleanupEnabled_RequiresBothFlags(bool cleanupEnabled, bool allowWithoutArchive, bool expected)
    {
        var options = new StorageOptions
        {
            CleanupEnabled = cleanupEnabled,
            AllowCleanupWithoutArchive = allowWithoutArchive,
        };

        Assert.Equal(expected, StorageOptionsValidator.IsHighRiskCleanupEnabled(options));
    }
}
