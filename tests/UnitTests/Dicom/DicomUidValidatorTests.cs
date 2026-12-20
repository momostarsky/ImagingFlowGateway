using ImagingFlow.Gateway.Dicom;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomUidValidatorTests
{
    [Theory]
    [InlineData("1.2.840.10008.5.1.4.1.1.7")]
    [InlineData("1.2.840.10008.1.2.1")]
    [InlineData("2.25.147690556241828769103766622079047735996.1.1.1")]
    [InlineData("1")]
    [InlineData("1.0")]
    public void IsValid_ReturnsTrue_ForValidUids(string uid)
    {
        Assert.True(DicomUidValidator.IsValid(uid));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("0")]
    [InlineData("0.1")]
    [InlineData(".1.2")]
    [InlineData("1.2.")]
    [InlineData("1..2")]
    [InlineData("1.2.a")]
    [InlineData("1.2.3 ")]
    [InlineData(" 1.2.3")]
    [InlineData("01.2")]
    [InlineData("1.02")]
    [InlineData("1.2.00")]
    [InlineData("1.2.3\n")]
    public void IsValid_ReturnsFalse_ForInvalidUids(string? uid)
    {
        Assert.False(DicomUidValidator.IsValid(uid));
    }

    [Fact]
    public void IsValid_ReturnsFalse_WhenUidExceedsMaxLength()
    {
        var uid = "1." + new string('2', DicomUidValidator.MaxLength - 1);

        Assert.Equal(DicomUidValidator.MaxLength + 1, uid.Length);
        Assert.False(DicomUidValidator.IsValid(uid));
    }

    [Fact]
    public void IsValid_ReturnsTrue_WhenUidIsExactlyMaxLength()
    {
        var uid = "1." + new string('2', DicomUidValidator.MaxLength - 2);

        Assert.Equal(DicomUidValidator.MaxLength, uid.Length);
        Assert.True(DicomUidValidator.IsValid(uid));
    }

    [Fact]
    public void ThrowIfInvalid_Throws_ForInvalidUid()
    {
        var exception = Assert.Throws<ArgumentException>(
            () => DicomUidValidator.ThrowIfInvalid("1..2", "uid"));

        Assert.Contains("Invalid DICOM UID", exception.Message, StringComparison.Ordinal);
        Assert.Equal("uid", exception.ParamName);
    }

    [Fact]
    public void ThrowIfInvalid_DoesNotThrow_ForValidUid()
    {
        DicomUidValidator.ThrowIfInvalid("1.2.840.10008.1.2.1");
    }
}
