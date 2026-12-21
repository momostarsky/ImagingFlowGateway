using FellowOakDicom;
using FellowOakDicom.Imaging.Codec;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Describes the transfer syntaxes supported by the gateway and verifies codec availability.
/// </summary>
public static class DicomTransferSyntaxSupport
{
    public static IReadOnlyList<DicomTransferSyntax> SupportedTransferSyntaxes { get; } =
    [
        DicomTransferSyntax.ExplicitVRLittleEndian,
        DicomTransferSyntax.ImplicitVRLittleEndian,
        DicomTransferSyntax.JPEG2000Lossless,
        DicomTransferSyntax.JPEGLSLossless,
        DicomTransferSyntax.RLELossless,
        DicomTransferSyntax.JPEGProcess1,
    ];

    public static bool IsKnown(string? uid)
    {
        if (string.IsNullOrWhiteSpace(uid))
        {
            return false;
        }

        return DicomTransferSyntax.KnownEntries.Any(
            transferSyntax => string.Equals(transferSyntax.UID.UID, uid, StringComparison.Ordinal));
    }

    public static bool TryParse(string? uid, out DicomTransferSyntax? transferSyntax)
    {
        transferSyntax = null;

        if (!DicomUidValidator.IsValid(uid) || !IsKnown(uid))
        {
            return false;
        }

        transferSyntax = DicomTransferSyntax.Parse(uid!);
        return true;
    }

    public static bool IsSupportedTransferSyntax(string? uid)
    {
        if (!DicomUidValidator.IsValid(uid))
        {
            return false;
        }

        return SupportedTransferSyntaxes.Any(
            transferSyntax => string.Equals(transferSyntax.UID.UID, uid, StringComparison.Ordinal));
    }

    public static bool IsSupportedForTranscoding(DicomTransferSyntax transferSyntax)
    {
        ArgumentNullException.ThrowIfNull(transferSyntax);

        if (transferSyntax == DicomTransferSyntax.ExplicitVRLittleEndian
            || transferSyntax == DicomTransferSyntax.ImplicitVRLittleEndian)
        {
            return true;
        }

        var manager = DicomRuntime.GetTranscoderManager();
        return manager.HasCodec(transferSyntax)
            && manager.CanTranscode(transferSyntax, DicomTransferSyntax.ExplicitVRLittleEndian);
    }
}
