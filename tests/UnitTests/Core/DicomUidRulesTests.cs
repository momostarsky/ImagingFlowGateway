using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.UnitTests.Core;

public sealed class DicomUidRulesTests
{
    [Theory]
    [InlineData("1.2.840.10008.5.1.4.1.1.7")]
    [InlineData("2.25.13961874915884477038.1.1.1")]
    [InlineData("1.2.3")]
    [InlineData("0.1")]
    [InlineData("1.0.3")]
    public void IsValid_ReturnsTrue_ForValidUids(string uid)
    {
        Assert.True(DicomUidRules.IsValid(uid));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".1.2.3")]
    [InlineData("1.2.3.")]
    [InlineData("1..2")]
    [InlineData("1.02.3")]
    [InlineData("1.2.a")]
    [InlineData("1.2.3 ")]
    [InlineData(" 1.2.3")]
    [InlineData("00.1")]
    public void IsValid_ReturnsFalse_ForInvalidUids(string? uid)
    {
        Assert.False(DicomUidRules.IsValid(uid));
    }

    [Fact]
    public void IsValid_ReturnsFalse_WhenLongerThan64Characters()
    {
        var uid = "1." + new string('2', 63);

        Assert.False(DicomUidRules.IsValid(uid));
    }

    [Fact]
    public void IsValid_ReturnsTrue_At64Characters()
    {
        var uid = "1." + new string('2', 62);

        Assert.Equal(64, uid.Length);
        Assert.True(DicomUidRules.IsValid(uid));
    }

    [Fact]
    public void ThrowIfInvalid_ThrowsArgumentException_ForInvalidUid()
    {
        var exception = Assert.Throws<ArgumentException>(() => DicomUidRules.ThrowIfInvalid("1..2", "uid"));

        Assert.Equal("uid", exception.ParamName);
        Assert.Contains("Invalid DICOM UID", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ThrowIfInvalid_DoesNotThrow_ForValidUid()
    {
        DicomUidRules.ThrowIfInvalid("1.2.840.10008.5.1.4.1.1.7");
    }
}
