using ImagingFlow.Gateway.Core.Configuration;

namespace ImagingFlow.Gateway.UnitTests.Configuration;

public sealed class DicomOptionsTests
{
    [Fact]
    public void Validate_ReturnsNoErrors_ForDefaults()
    {
        var options = new DicomOptions();

        var errors = DicomOptionsValidator.Validate(options);

        Assert.Empty(errors);
        Assert.Equal(8, options.MaxConcurrentStores);
        Assert.False(options.Compatibility.PermissiveParsingEnabled);
        Assert.Empty(options.Compatibility.AllowedCallingAeTitles);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Validate_ReturnsError_WhenListenIpAddressBlank(string ipAddress)
    {
        var options = new DicomOptions { ListenIpAddress = ipAddress };

        var errors = DicomOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("ListenIpAddress", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void Validate_ReturnsError_WhenListenPortOutOfRange(int port)
    {
        var options = new DicomOptions { ListenPort = port };

        var errors = DicomOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("ListenPort", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ReturnsError_WhenAeTitleBlank()
    {
        var options = new DicomOptions { AeTitle = " " };

        var errors = DicomOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("AeTitle", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ReturnsError_WhenAeTitleTooLong()
    {
        var options = new DicomOptions { AeTitle = new string('A', 17) };

        var errors = DicomOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("AeTitle", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_AcceptsAeTitleAtMaximumLength()
    {
        var options = new DicomOptions { AeTitle = new string('A', 16) };

        var errors = DicomOptionsValidator.Validate(options);

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_ReturnsErrors_WhenNumericOptionsNonPositive()
    {
        var options = new DicomOptions
        {
            MaxObjectSizeBytes = 0,
            MaxClientsAllowed = 0,
            MaxConcurrentStores = 0,
            DeliveryPollIntervalSeconds = 0,
            DeliveryMaxAttempts = 0,
            DeliveryRequestTimeoutSeconds = 0,
        };

        var errors = DicomOptionsValidator.Validate(options);

        Assert.Equal(6, errors.Count);
        Assert.Contains(errors, error => error.Contains("MaxConcurrentStores", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ReturnsError_WhenPermissiveParsingEnabledWithoutAllowList()
    {
        var options = new DicomOptions
        {
            Compatibility = new DicomCompatibilityOptions { PermissiveParsingEnabled = true },
        };

        var errors = DicomOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("AllowedCallingAeTitles", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ReturnsErrors_WhenCompatibilityAllowListEntriesInvalid()
    {
        var options = new DicomOptions
        {
            Compatibility = new DicomCompatibilityOptions
            {
                PermissiveParsingEnabled = true,
                AllowedCallingAeTitles = [" ", new string('A', 17)],
                AllowedTransferSyntaxUids = ["not-a-uid"],
            },
        };

        var errors = DicomOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("must not contain empty entries", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("must not exceed 16 characters", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("invalid UID", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_AcceptsScopedPermissiveCompatibilityConfiguration()
    {
        var options = new DicomOptions
        {
            Compatibility = new DicomCompatibilityOptions
            {
                PermissiveParsingEnabled = true,
                AllowedCallingAeTitles = ["LEGACY_SCU"],
                AllowedTransferSyntaxUids = ["1.2.840.10008.1.2.1.99"],
            },
        };

        Assert.Empty(DicomOptionsValidator.Validate(options));
    }

    [Fact]
    public void Validate_ReturnsError_WhenCompatibilityNull()
    {
        var options = new DicomOptions { Compatibility = null! };

        var errors = DicomOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("Compatibility", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ThrowsForNullOptions()
    {
        Assert.Throws<ArgumentNullException>(() => DicomOptionsValidator.Validate(null!));
    }
}
