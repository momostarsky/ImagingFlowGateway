using FellowOakDicom;
using ImagingFlow.Gateway.Dicom;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomSopClassSupportTests
{
    [Fact]
    public void SupportedStorageSopClasses_AreAllValidAndUnique()
    {
        Assert.NotEmpty(DicomSopClassSupport.SupportedStorageSopClasses);
        Assert.Equal(
            DicomSopClassSupport.SupportedStorageSopClasses.Count,
            DicomSopClassSupport.SupportedStorageSopClasses.Select(uid => uid.UID).Distinct(StringComparer.Ordinal).Count());
        Assert.All(
            DicomSopClassSupport.SupportedStorageSopClasses,
            uid => Assert.True(DicomUidValidator.IsValid(uid.UID), $"Invalid UID: {uid.UID}"));
    }

    [Fact]
    public void IsVerification_ReturnsTrue_ForVerificationUid()
    {
        Assert.True(DicomSopClassSupport.IsVerification(DicomUID.Verification));
    }

    [Fact]
    public void IsVerification_ReturnsFalse_ForOtherOrNull()
    {
        Assert.False(DicomSopClassSupport.IsVerification(DicomUID.SecondaryCaptureImageStorage));
        Assert.False(DicomSopClassSupport.IsVerification(null));
    }

    [Theory]
    [InlineData("1.2.840.10008.5.1.4.1.1.7")]
    [InlineData("1.2.840.10008.5.1.4.1.1.2")]
    [InlineData("1.2.840.10008.5.1.4.1.1.4")]
    [InlineData("1.2.840.10008.5.1.4.1.1.6.1")]
    [InlineData("1.2.840.10008.5.1.4.1.1.104.1")]
    public void IsSupportedStorageSopClass_ReturnsTrue_ForSupportedUids(string uid)
    {
        Assert.True(DicomSopClassSupport.IsSupportedStorageSopClass(uid));
        Assert.True(DicomSopClassSupport.IsSupportedStorageSopClass(DicomUID.Parse(uid)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("not-a-uid")]
    [InlineData("1.2.840.10008.5.1.4.1.2.1.1")]
    [InlineData("1.2.840.10008.1.1")]
    [InlineData("1.2.3.4.5.6.7.8.9")]
    public void IsSupportedStorageSopClass_ReturnsFalse_ForUnsupportedOrInvalidUids(string? uid)
    {
        Assert.False(DicomSopClassSupport.IsSupportedStorageSopClass(uid));
    }

    [Fact]
    public void IsSupportedStorageSopClass_ReturnsFalse_ForNullDicomUid()
    {
        Assert.False(DicomSopClassSupport.IsSupportedStorageSopClass((DicomUID?)null));
    }

    [Fact]
    public void IsSupportedForAssociation_ReturnsTrue_ForVerificationAndSupportedStorage()
    {
        Assert.True(DicomSopClassSupport.IsSupportedForAssociation(DicomUID.Verification));
        Assert.True(DicomSopClassSupport.IsSupportedForAssociation(DicomUID.SecondaryCaptureImageStorage));
    }

    [Fact]
    public void IsSupportedForAssociation_ReturnsFalse_ForUnsupportedOrNull()
    {
        Assert.False(DicomSopClassSupport.IsSupportedForAssociation(DicomUID.PatientRootQueryRetrieveInformationModelFind));
        Assert.False(DicomSopClassSupport.IsSupportedForAssociation(null));
    }
}
