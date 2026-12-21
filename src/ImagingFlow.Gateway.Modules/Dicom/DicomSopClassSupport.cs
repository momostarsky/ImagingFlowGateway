using FellowOakDicom;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Defines the SOP Classes accepted by the gateway for C-STORE and C-ECHO association negotiation.
/// </summary>
public static class DicomSopClassSupport
{
    public static IReadOnlyList<DicomUID> SupportedStorageSopClasses { get; } =
    [
        DicomUID.ComputedRadiographyImageStorage,
        DicomUID.DigitalXRayImageStorageForPresentation,
        DicomUID.DigitalXRayImageStorageForProcessing,
        DicomUID.DigitalMammographyXRayImageStorageForPresentation,
        DicomUID.DigitalMammographyXRayImageStorageForProcessing,
        DicomUID.CTImageStorage,
        DicomUID.EnhancedCTImageStorage,
        DicomUID.MRImageStorage,
        DicomUID.EnhancedMRImageStorage,
        DicomUID.UltrasoundImageStorage,
        DicomUID.EnhancedUSVolumeStorage,
        DicomUID.SecondaryCaptureImageStorage,
        DicomUID.MultiFrameGrayscaleByteSecondaryCaptureImageStorage,
        DicomUID.MultiFrameGrayscaleWordSecondaryCaptureImageStorage,
        DicomUID.MultiFrameTrueColorSecondaryCaptureImageStorage,
        DicomUID.XRayAngiographicImageStorage,
        DicomUID.EnhancedXAImageStorage,
        DicomUID.XRayRadiofluoroscopicImageStorage,
        DicomUID.NuclearMedicineImageStorage,
        DicomUID.PositronEmissionTomographyImageStorage,
        DicomUID.RTDoseStorage,
        DicomUID.RTStructureSetStorage,
        DicomUID.RTPlanStorage,
        DicomUID.GrayscaleSoftcopyPresentationStateStorage,
        DicomUID.SegmentationStorage,
        DicomUID.BasicTextSRStorage,
        DicomUID.EnhancedSRStorage,
        DicomUID.ComprehensiveSRStorage,
        DicomUID.KeyObjectSelectionDocumentStorage,
        DicomUID.EncapsulatedPDFStorage,
        DicomUID.VLPhotographicImageStorage,
        DicomUID.VLWholeSlideMicroscopyImageStorage,
        DicomUID.VideoEndoscopicImageStorage,
        DicomUID.OphthalmicPhotography8BitImageStorage,
        DicomUID.OphthalmicTomographyImageStorage,
        DicomUID.BreastTomosynthesisImageStorage,
        DicomUID.ParametricMapStorage,
        DicomUID.SpatialRegistrationStorage,
        DicomUID.DeformableSpatialRegistrationStorage,
        DicomUID.RawDataStorage,
        DicomUID.GeneralECGWaveformStorage,
        DicomUID.TwelveLeadECGWaveformStorage,
        DicomUID.HemodynamicWaveformStorage,
    ];

    public static bool IsVerification(DicomUID? sopClassUid)
        => sopClassUid is not null
            && string.Equals(sopClassUid.UID, DicomUID.Verification.UID, StringComparison.Ordinal);

    public static bool IsSupportedStorageSopClass(DicomUID? sopClassUid)
        => sopClassUid is not null
            && SupportedStorageSopClasses.Any(
                candidate => string.Equals(candidate.UID, sopClassUid.UID, StringComparison.Ordinal));

    public static bool IsSupportedStorageSopClass(string? uid)
    {
        if (!DicomUidValidator.IsValid(uid))
        {
            return false;
        }

        return SupportedStorageSopClasses.Any(
            candidate => string.Equals(candidate.UID, uid, StringComparison.Ordinal));
    }

    public static bool IsSupportedForAssociation(DicomUID? sopClassUid)
        => IsVerification(sopClassUid) || IsSupportedStorageSopClass(sopClassUid);
}
