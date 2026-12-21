using FellowOakDicom;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Dicom;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomAssociationNegotiatorTests
{
    [Fact]
    public void Negotiate_RejectsCalledAeMismatch_WithCalledAeNotRecognized()
    {
        var association = new DicomAssociation("TEST_SCU", "OTHER_AE");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);

        var result = DicomAssociationNegotiator.Negotiate(association, "IMAGINGFLOW");

        Assert.False(result.Accepted);
        Assert.Equal(DicomRejectResult.Permanent, result.RejectResult);
        Assert.Equal(DicomRejectSource.ServiceUser, result.RejectSource);
        Assert.Equal(DicomRejectReason.CalledAENotRecognized, result.RejectReason);
        Assert.Equal(0, result.AcceptedContextCount);
        Assert.Equal(0, result.RejectedContextCount);
    }

    [Fact]
    public void Negotiate_RejectsMissingCalledAe_WithCalledAeNotRecognized()
    {
        var association = new DicomAssociation("TEST_SCU", null!);
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);

        var result = DicomAssociationNegotiator.Negotiate(association, "IMAGINGFLOW");

        Assert.False(result.Accepted);
        Assert.Equal(DicomRejectReason.CalledAENotRecognized, result.RejectReason);
    }

    [Theory]
    [InlineData("IMAGINGFLOW")]
    [InlineData("imagingflow")]
    [InlineData("  IMAGINGFLOW  ")]
    public void Negotiate_AcceptsCalledAe_CaseInsensitiveAndTrimmed(string calledAe)
    {
        var association = new DicomAssociation("TEST_SCU", calledAe);
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);

        var result = DicomAssociationNegotiator.Negotiate(association, "IMAGINGFLOW");

        Assert.True(result.Accepted);
        Assert.Equal(1, result.AcceptedContextCount);
        Assert.Equal(0, result.RejectedContextCount);
    }

    [Fact]
    public void Negotiate_AcceptsVerificationContext_WithExplicitOrImplicitVrLittleEndian()
    {
        var association = new DicomAssociation("TEST_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.Verification,
            [DicomTransferSyntax.ImplicitVRLittleEndian, DicomTransferSyntax.ExplicitVRLittleEndian]);

        var result = DicomAssociationNegotiator.Negotiate(association, "IMAGINGFLOW");

        Assert.True(result.Accepted);
        var context = association.PresentationContexts.Single();
        Assert.Equal(DicomPresentationContextResult.Accept, context.Result);
        Assert.Equal(DicomTransferSyntax.ImplicitVRLittleEndian, context.AcceptedTransferSyntax);
    }

    [Fact]
    public void Negotiate_RejectsVerificationContext_WhenOnlyUnsupportedTransferSyntaxProposed()
    {
        var association = new DicomAssociation("TEST_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.Verification,
            [DicomTransferSyntax.DeflatedExplicitVRLittleEndian]);

        var result = DicomAssociationNegotiator.Negotiate(association, "IMAGINGFLOW");

        Assert.False(result.Accepted);
        Assert.Equal(DicomRejectResult.Permanent, result.RejectResult);
        Assert.Equal(DicomRejectSource.ServiceProviderPresentation, result.RejectSource);
        Assert.Equal(DicomRejectReason.NoReasonGiven, result.RejectReason);
        Assert.Equal(0, result.AcceptedContextCount);
        Assert.Equal(1, result.RejectedContextCount);
        Assert.Equal(
            DicomPresentationContextResult.RejectTransferSyntaxesNotSupported,
            association.PresentationContexts.Single().Result);
    }

    [Fact]
    public void Negotiate_AcceptsSupportedStorageContext_WithSupportedTransferSyntax()
    {
        var association = new DicomAssociation("TEST_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);

        var result = DicomAssociationNegotiator.Negotiate(association, "IMAGINGFLOW");

        Assert.True(result.Accepted);
        Assert.Equal(1, result.AcceptedContextCount);
        Assert.Equal(0, result.RejectedContextCount);
        Assert.Equal(
            DicomPresentationContextResult.Accept,
            association.PresentationContexts.Single().Result);
    }

    [Fact]
    public void Negotiate_RejectsUnsupportedSopClass_WithAbstractSyntaxNotSupported()
    {
        var association = new DicomAssociation("TEST_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.PatientRootQueryRetrieveInformationModelFind,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);

        var result = DicomAssociationNegotiator.Negotiate(association, "IMAGINGFLOW");

        Assert.False(result.Accepted);
        Assert.Equal(DicomRejectSource.ServiceProviderPresentation, result.RejectSource);
        Assert.Equal(DicomRejectReason.NoReasonGiven, result.RejectReason);
        Assert.Equal(0, result.AcceptedContextCount);
        Assert.Equal(1, result.RejectedContextCount);
        Assert.Equal(
            DicomPresentationContextResult.RejectAbstractSyntaxNotSupported,
            association.PresentationContexts.Single().Result);
    }

    [Fact]
    public void Negotiate_RejectsSupportedSopClass_WhenTransferSyntaxUnsupported()
    {
        var association = new DicomAssociation("TEST_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.DeflatedExplicitVRLittleEndian]);

        var result = DicomAssociationNegotiator.Negotiate(association, "IMAGINGFLOW");

        Assert.False(result.Accepted);
        Assert.Equal(0, result.AcceptedContextCount);
        Assert.Equal(1, result.RejectedContextCount);
        Assert.Equal(
            DicomPresentationContextResult.RejectTransferSyntaxesNotSupported,
            association.PresentationContexts.Single().Result);
    }

    [Fact]
    public void Negotiate_CountsAcceptedAndRejectedContexts_WhenMixed()
    {
        var association = new DicomAssociation("TEST_SCU", "IMAGINGFLOW");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);
        association.PresentationContexts.Add(
            DicomUID.PatientRootQueryRetrieveInformationModelFind,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);
        association.PresentationContexts.Add(
            DicomUID.Verification,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);

        var result = DicomAssociationNegotiator.Negotiate(association, "IMAGINGFLOW");

        Assert.True(result.Accepted);
        Assert.Equal(2, result.AcceptedContextCount);
        Assert.Equal(1, result.RejectedContextCount);
        Assert.Equal(
            DicomPresentationContextResult.Accept,
            association.PresentationContexts.ElementAt(0).Result);
        Assert.Equal(
            DicomPresentationContextResult.RejectAbstractSyntaxNotSupported,
            association.PresentationContexts.ElementAt(1).Result);
        Assert.Equal(
            DicomPresentationContextResult.Accept,
            association.PresentationContexts.ElementAt(2).Result);
    }

    [Fact]
    public void Negotiate_Rejects_WhenNoPresentationContextsProposed()
    {
        var association = new DicomAssociation("TEST_SCU", "IMAGINGFLOW");

        var result = DicomAssociationNegotiator.Negotiate(association, "IMAGINGFLOW");

        Assert.False(result.Accepted);
        Assert.Equal(DicomRejectSource.ServiceProviderPresentation, result.RejectSource);
        Assert.Equal(0, result.AcceptedContextCount);
        Assert.Equal(0, result.RejectedContextCount);
    }

    [Fact]
    public void Negotiate_ThrowsForNullAssociation()
    {
        Assert.Throws<ArgumentNullException>(
            () => DicomAssociationNegotiator.Negotiate(null!, "IMAGINGFLOW"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Negotiate_ThrowsForBlankExpectedAeTitle(string expectedAeTitle)
    {
        var association = new DicomAssociation("TEST_SCU", "IMAGINGFLOW");

        Assert.Throws<ArgumentException>(
            () => DicomAssociationNegotiator.Negotiate(association, expectedAeTitle));
    }
}
