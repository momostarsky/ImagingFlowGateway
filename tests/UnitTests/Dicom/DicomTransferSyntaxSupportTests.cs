using FellowOakDicom;
using ImagingFlow.Gateway.Dicom;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomTransferSyntaxSupportTests
{
    [Theory]
    [InlineData("1.2.840.10008.1.2.1")]
    [InlineData("1.2.840.10008.1.2")]
    [InlineData("1.2.840.10008.1.2.4.90")]
    [InlineData("1.2.840.10008.1.2.4.80")]
    [InlineData("1.2.840.10008.1.2.5")]
    [InlineData("1.2.840.10008.1.2.4.50")]
    public void IsKnown_ReturnsTrue_ForKnownTransferSyntaxes(string uid)
    {
        Assert.True(DicomTransferSyntaxSupport.IsKnown(uid));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("1.2.3.4.5.6.7.8.9")]
    [InlineData("not-a-uid")]
    public void IsKnown_ReturnsFalse_ForUnknownTransferSyntaxes(string? uid)
    {
        Assert.False(DicomTransferSyntaxSupport.IsKnown(uid));
    }

    [Fact]
    public void TryParse_ReturnsTrue_ForKnownTransferSyntax()
    {
        var parsed = DicomTransferSyntaxSupport.TryParse("1.2.840.10008.1.2.4.90", out var transferSyntax);

        Assert.True(parsed);
        Assert.NotNull(transferSyntax);
        Assert.Equal(DicomTransferSyntax.JPEG2000Lossless, transferSyntax);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.2.3.4.5.6.7.8.9")]
    [InlineData("1..2")]
    public void TryParse_ReturnsFalse_ForUnknownOrInvalidTransferSyntax(string? uid)
    {
        var parsed = DicomTransferSyntaxSupport.TryParse(uid, out var transferSyntax);

        Assert.False(parsed);
        Assert.Null(transferSyntax);
    }

    [Fact]
    public void SupportedTransferSyntaxes_AreAllKnown()
    {
        Assert.NotEmpty(DicomTransferSyntaxSupport.SupportedTransferSyntaxes);

        foreach (var transferSyntax in DicomTransferSyntaxSupport.SupportedTransferSyntaxes)
        {
            Assert.True(
                DicomTransferSyntaxSupport.IsKnown(transferSyntax.UID.UID),
                $"Transfer syntax {transferSyntax.UID.UID} is not known to fo-dicom.");
        }
    }

    [Theory]
    [InlineData("1.2.840.10008.1.2.1")]
    [InlineData("1.2.840.10008.1.2")]
    [InlineData("1.2.840.10008.1.2.4.90")]
    [InlineData("1.2.840.10008.1.2.4.80")]
    [InlineData("1.2.840.10008.1.2.5")]
    [InlineData("1.2.840.10008.1.2.4.50")]
    public void IsSupportedForTranscoding_ReturnsTrue_ForSupportedTransferSyntaxes(string uid)
    {
        var transferSyntax = DicomTransferSyntax.Parse(uid);

        Assert.True(DicomTransferSyntaxSupport.IsSupportedForTranscoding(transferSyntax));
    }

    [Fact]
    public void IsSupportedForTranscoding_ReturnsFalse_ForUnsupportedTransferSyntax()
    {
        Assert.False(
            DicomTransferSyntaxSupport.IsSupportedForTranscoding(
                DicomTransferSyntax.DeflatedExplicitVRLittleEndian));
    }

    [Fact]
    public void IsSupportedForTranscoding_ThrowsForNull()
    {
        Assert.Throws<ArgumentNullException>(
            () => DicomTransferSyntaxSupport.IsSupportedForTranscoding(null!));
    }

    [Theory]
    [InlineData("1.2.840.10008.1.2.1")]
    [InlineData("1.2.840.10008.1.2")]
    [InlineData("1.2.840.10008.1.2.4.90")]
    [InlineData("1.2.840.10008.1.2.4.80")]
    [InlineData("1.2.840.10008.1.2.5")]
    [InlineData("1.2.840.10008.1.2.4.50")]
    public void IsSupportedTransferSyntax_ReturnsTrue_ForSupportedUids(string uid)
    {
        Assert.True(DicomTransferSyntaxSupport.IsSupportedTransferSyntax(uid));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("not-a-uid")]
    [InlineData("1.2.840.10008.1.2.1.99")]
    [InlineData("1.2.840.10008.1.2.4.51")]
    public void IsSupportedTransferSyntax_ReturnsFalse_ForUnsupportedOrInvalidUids(string? uid)
    {
        Assert.False(DicomTransferSyntaxSupport.IsSupportedTransferSyntax(uid));
    }
}
