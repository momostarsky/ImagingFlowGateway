using FellowOakDicom;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Dicom;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomStatusMapperTests
{
    [Theory]
    [InlineData(CStoreFailureKind.Capacity, (ushort)0xA700)]
    [InlineData(CStoreFailureKind.Storage, (ushort)0xA700)]
    [InlineData(CStoreFailureKind.Validation, (ushort)0xC000)]
    [InlineData(CStoreFailureKind.Routing, (ushort)0x0110)]
    [InlineData(CStoreFailureKind.Persistence, (ushort)0x0110)]
    public void MapFailureKind_MapsToExpectedDicomStatus(CStoreFailureKind kind, ushort expectedCode)
    {
        var status = DicomStatusMapper.MapFailureKind(kind);

        Assert.Equal(expectedCode, status.Code);
        Assert.Equal(DicomState.Failure, status.State);
    }

    [Fact]
    public void IsSuccessStatus_ReturnsTrue_ForSuccessAndWarning()
    {
        Assert.True(DicomStatusMapper.IsSuccessStatus(DicomStatus.Success));
        Assert.True(DicomStatusMapper.IsSuccessStatus(DicomStatus.StorageCoercionOfDataElements));
    }

    [Fact]
    public void IsSuccessStatus_ReturnsFalse_ForFailureAndPending()
    {
        Assert.False(DicomStatusMapper.IsSuccessStatus(DicomStatus.ProcessingFailure));
        Assert.False(DicomStatusMapper.IsSuccessStatus(DicomStatus.Pending));
    }

    [Fact]
    public void IsSuccessStatus_ThrowsForNull()
    {
        Assert.Throws<ArgumentNullException>(() => DicomStatusMapper.IsSuccessStatus(null!));
    }

    [Theory]
    [InlineData((ushort)0xA700, true)]
    [InlineData((ushort)0x0110, true)]
    [InlineData((ushort)0x0213, true)]
    [InlineData((ushort)0xC000, false)]
    [InlineData((ushort)0x0122, false)]
    [InlineData((ushort)0x9999, false)]
    public void IsRetryableStatus_ClassifiesStatusCodes(ushort code, bool expected)
    {
        var status = new DicomStatus(code.ToString("X4", System.Globalization.CultureInfo.InvariantCulture), DicomState.Failure, "");

        Assert.Equal(expected, DicomStatusMapper.IsRetryableStatus(status));
    }

    [Fact]
    public void IsRetryableStatus_ThrowsForNull()
    {
        Assert.Throws<ArgumentNullException>(() => DicomStatusMapper.IsRetryableStatus(null!));
    }

    [Theory]
    [InlineData((ushort)0xA700, "C_STORE_A700")]
    [InlineData((ushort)0xC000, "C_STORE_C000")]
    [InlineData((ushort)0x0110, "C_STORE_0110")]
    [InlineData((ushort)0x0213, "C_STORE_0213")]
    [InlineData((ushort)0x0122, "C_STORE_0122")]
    public void FormatCStoreErrorCode_FormatsStatusCode(ushort code, string expected)
    {
        Assert.Equal(expected, DicomStatusMapper.FormatCStoreErrorCode(code));
    }

    [Theory]
    [InlineData((ushort)0x0110, "C_ECHO_0110")]
    [InlineData((ushort)0x0122, "C_ECHO_0122")]
    public void FormatCEchoErrorCode_FormatsStatusCode(ushort code, string expected)
    {
        Assert.Equal(expected, DicomStatusMapper.FormatCEchoErrorCode(code));
    }

    [Fact]
    public void ResolveErrorMessage_UsesDescription_WhenPresent()
    {
        var status = new DicomStatus("0110", DicomState.Failure, "Processing failure");

        Assert.Equal("Processing failure", DicomStatusMapper.ResolveErrorMessage(status));
    }

    [Fact]
    public void ResolveErrorMessage_FallsBackToToString_WhenDescriptionEmpty()
    {
        var status = new DicomStatus("9999", DicomState.Failure, "");

        Assert.Equal(status.ToString(), DicomStatusMapper.ResolveErrorMessage(status));
    }

    [Fact]
    public void ResolveErrorMessage_ThrowsForNull()
    {
        Assert.Throws<ArgumentNullException>(() => DicomStatusMapper.ResolveErrorMessage(null!));
    }

    [Fact]
    public void TruncateErrorComment_ReturnsEmpty_ForNullOrEmpty()
    {
        Assert.Equal(string.Empty, DicomStatusMapper.TruncateErrorComment(null));
        Assert.Equal(string.Empty, DicomStatusMapper.TruncateErrorComment(string.Empty));
    }

    [Fact]
    public void TruncateErrorComment_KeepsShortComment()
    {
        Assert.Equal("short", DicomStatusMapper.TruncateErrorComment("short"));
    }

    [Fact]
    public void TruncateErrorComment_TruncatesToMaxLength()
    {
        var comment = new string('x', 100);

        var truncated = DicomStatusMapper.TruncateErrorComment(comment);

        Assert.Equal(DicomStatusMapper.MaxErrorCommentLength, truncated.Length);
        Assert.Equal(new string('x', 64), truncated);
    }

    [Fact]
    public void TruncateErrorComment_ThrowsForNonPositiveMaxLength()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DicomStatusMapper.TruncateErrorComment("x", 0));
    }
}
