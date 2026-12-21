using ImagingFlow.Gateway.Core.Configuration;

namespace ImagingFlow.Gateway.UnitTests.Configuration;

public sealed class DicomOptionsTests
{
    [Fact]
    public void Validate_ReturnsNoErrors_ForDefaults()
    {
        var errors = DicomOptionsValidator.Validate(new DicomOptions());

        Assert.Empty(errors);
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
            DeliveryPollIntervalSeconds = 0,
            DeliveryMaxAttempts = 0,
            DeliveryRequestTimeoutSeconds = 0,
        };

        var errors = DicomOptionsValidator.Validate(options);

        Assert.Equal(5, errors.Count);
    }

    [Fact]
    public void Validate_ThrowsForNullOptions()
    {
        Assert.Throws<ArgumentNullException>(() => DicomOptionsValidator.Validate(null!));
    }
}
