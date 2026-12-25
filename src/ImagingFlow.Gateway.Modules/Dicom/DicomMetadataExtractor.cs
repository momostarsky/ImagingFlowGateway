using FellowOakDicom;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Extracts the gateway routing metadata from a received DICOM file.
/// </summary>
public static class DicomMetadataExtractor
{
    public static CStoreMetadata Extract(DicomFile file, DicomAssociation? association = null)
    {
        ArgumentNullException.ThrowIfNull(file);

        var dataset = file.Dataset;
        var sopInstanceUid = GetRequiredUid(dataset, DicomTag.SOPInstanceUID, "SOPInstanceUID");
        var sopClassUid = GetRequiredUid(dataset, DicomTag.SOPClassUID, "SOPClassUID");
        var studyInstanceUid = GetRequiredUid(dataset, DicomTag.StudyInstanceUID, "StudyInstanceUID");
        var seriesInstanceUid = GetRequiredUid(dataset, DicomTag.SeriesInstanceUID, "SeriesInstanceUID");

        var transferSyntaxUid = ResolveTransferSyntaxUid(
            DicomObjectValidator.TryGetTransferSyntaxUid(file),
            null);

        var sourceAeTitle = association?.CallingAE;
        if (string.IsNullOrWhiteSpace(sourceAeTitle))
        {
            sourceAeTitle = file.FileMetaInfo?.SourceApplicationEntityTitle;
        }

        return new CStoreMetadata(
            sopInstanceUid,
            sopClassUid,
            studyInstanceUid,
            seriesInstanceUid,
            GetOptionalString(dataset, DicomTag.Modality),
            GetOptionalString(dataset, DicomTag.StudyDescription),
            transferSyntaxUid!,
            string.IsNullOrWhiteSpace(sourceAeTitle) ? null : sourceAeTitle.Trim(),
            GetOptionalDate(dataset, DicomTag.StudyDate),
            GetOptionalDate(dataset, DicomTag.SeriesDate),
            GetOptionalString(dataset, DicomTag.BodyPartExamined));
    }

    public static string ResolveTransferSyntaxUid(string? fileMetaTransferSyntaxUid, string? datasetTransferSyntaxUid)
    {
        var transferSyntaxUid = fileMetaTransferSyntaxUid ?? datasetTransferSyntaxUid;
        if (!DicomUidRules.IsValid(transferSyntaxUid))
        {
            throw new InvalidOperationException("The DICOM file does not declare a valid Transfer Syntax UID.");
        }

        return transferSyntaxUid!;
    }

    private static string GetRequiredUid(DicomDataset dataset, DicomTag tag, string name)
    {
        if (!dataset.TryGetSingleValue<string>(tag, out var value) || !DicomUidRules.IsValid(value))
        {
            throw new InvalidOperationException($"The DICOM dataset does not contain a valid {name} ({tag}).");
        }

        return value;
    }

    private static DateOnly? GetOptionalDate(DicomDataset dataset, DicomTag tag)
    {
        if (!dataset.TryGetSingleValue<string>(tag, out var value) || string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return DateOnly.TryParseExact(value.Trim(), "yyyyMMdd", out var date) ? date : null;
    }

    private static string? GetOptionalString(DicomDataset dataset, DicomTag tag)
    {
        if (!dataset.TryGetSingleValue<string>(tag, out var value) || string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
    }
}
