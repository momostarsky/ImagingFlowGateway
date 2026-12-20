using FellowOakDicom.Imaging.Codec;
using FellowOakDicom.Imaging.NativeCodec;
using ImagingFlow.Gateway.Dicom;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomRuntimeTests
{
    [Fact]
    public void EnsureInitialized_IsIdempotent()
    {
        DicomRuntime.EnsureInitialized();
        DicomRuntime.EnsureInitialized();

        Assert.True(DicomRuntime.IsInitialized);
    }

    [Fact]
    public void GetTranscoderManager_ReturnsNativeTranscoderManager()
    {
        var manager = DicomRuntime.GetTranscoderManager();

        Assert.IsType<NativeTranscoderManager>(manager);
    }

    [Theory]
    [InlineData("1.2.840.10008.1.2.4.90")]
    [InlineData("1.2.840.10008.1.2.4.80")]
    [InlineData("1.2.840.10008.1.2.5")]
    [InlineData("1.2.840.10008.1.2.4.50")]
    public void GetTranscoderManager_HasCodec_ForCompressedTransferSyntaxes(string uid)
    {
        var manager = DicomRuntime.GetTranscoderManager();
        var transferSyntax = FellowOakDicom.DicomTransferSyntax.Parse(uid);

        Assert.True(manager.HasCodec(transferSyntax));
        Assert.True(manager.CanTranscode(transferSyntax, FellowOakDicom.DicomTransferSyntax.ExplicitVRLittleEndian));
    }
}
