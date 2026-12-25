using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;
using FellowOakDicom.IO.Buffer;

namespace ImagingFlow.Gateway.InteropPeer;

/// <summary>
/// Generates deterministic synthetic DICOM files for interop and stability verification.
/// The implementation is intentionally self-contained and shares no gateway code.
/// </summary>
internal static class SyntheticFixture
{
    public static DicomFile Create(string fixtureKey, string transferSyntaxName, bool unsupportedSopClass)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fixtureKey);

        var transferSyntax = ParseTransferSyntax(transferSyntaxName);
        var root = CreateRoot(fixtureKey);
        var dataset = new DicomDataset(DicomTransferSyntax.ExplicitVRLittleEndian)
        {
            { DicomTag.SOPClassUID, unsupportedSopClass ? DicomUID.PatientRootQueryRetrieveInformationModelFind : DicomUID.SecondaryCaptureImageStorage },
            { DicomTag.SOPInstanceUID, $"{root}.3" },
            { DicomTag.StudyInstanceUID, $"{root}.1" },
            { DicomTag.SeriesInstanceUID, $"{root}.2" },
            { DicomTag.PatientName, "SYNTHETIC^INTEROP" },
            { DicomTag.PatientID, "SYN-INTEROP-0001" },
            { DicomTag.PatientBirthDate, "19700101" },
            { DicomTag.PatientSex, "O" },
            { DicomTag.StudyDate, "20260101" },
            { DicomTag.StudyTime, "120000" },
            { DicomTag.AccessionNumber, "SYN-INTEROP-ACC" },
            { DicomTag.Modality, "OT" },
            { DicomTag.Manufacturer, "ImagingFlow InteropPeer" },
            { DicomTag.StudyDescription, "Synthetic Interop Fixture" },
            { DicomTag.SeriesDescription, "Synthetic Interop Fixture" },
            { DicomTag.SeriesNumber, 1 },
            { DicomTag.InstanceNumber, 1 },
            { DicomTag.Rows, (ushort)8 },
            { DicomTag.Columns, (ushort)8 },
            { DicomTag.BitsAllocated, (ushort)8 },
            { DicomTag.BitsStored, (ushort)8 },
            { DicomTag.HighBit, (ushort)7 },
            { DicomTag.PixelRepresentation, (ushort)0 },
            { DicomTag.SamplesPerPixel, (ushort)1 },
            { DicomTag.PhotometricInterpretation, "MONOCHROME2" },
        };

        var pixels = new byte[8 * 8];
        for (var index = 0; index < pixels.Length; index++)
        {
            pixels[index] = (byte)((index * 37 + 11) % 256);
        }

        DicomPixelData.Create(dataset, true).AddFrame(new MemoryByteBuffer(pixels));

        var file = new DicomFile(dataset);
        file.FileMetaInfo.MediaStorageSOPClassUID = dataset.GetSingleValue<DicomUID>(DicomTag.SOPClassUID);
        file.FileMetaInfo.MediaStorageSOPInstanceUID = dataset.GetSingleValue<DicomUID>(DicomTag.SOPInstanceUID);
        file.FileMetaInfo.ImplementationClassUID = new DicomUID("2.25.307782808632004879659496923152340271928", "InteropPeer", DicomUidType.Unknown);
        file.FileMetaInfo.ImplementationVersionName = "IFGW_PEER_1";
        file.FileMetaInfo.SourceApplicationEntityTitle = "INTEROP_SCU";

        if (transferSyntax != DicomTransferSyntax.ExplicitVRLittleEndian)
        {
            file = file.Clone(transferSyntax);
        }

        return file;
    }

    public static DicomTransferSyntax ParseTransferSyntax(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        return value switch
        {
            "ExplicitVRLittleEndian" => DicomTransferSyntax.ExplicitVRLittleEndian,
            "DeflatedExplicitVRLittleEndian" => DicomTransferSyntax.DeflatedExplicitVRLittleEndian,
            "ExplicitVRBigEndian" => DicomTransferSyntax.ExplicitVRBigEndian,
            "ImplicitVRLittleEndian" => DicomTransferSyntax.ImplicitVRLittleEndian,
            _ => DicomTransferSyntax.Parse(value),
        };
    }

    private static string CreateRoot(string fixtureKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(fixtureKey));
        var builder = new StringBuilder("2.25.");
        builder.Append(BitConverter.ToUInt64(hash, 0).ToString(CultureInfo.InvariantCulture));
        return builder.ToString();
    }
}
