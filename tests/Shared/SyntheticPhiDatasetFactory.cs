using FellowOakDicom;
using FellowOakDicom.IO.Buffer;

namespace ImagingFlow.Gateway.TestSupport;

/// <summary>确定性合成 PHI DICOM 样本：仅包含虚构数据与固定 UID 根，用于 M6 匿名化/导出测试。</summary>
public static class SyntheticPhiDatasetFactory
{
    public const string OriginalPatientName = "DOE^JOHN";
    public const string OriginalPatientId = "MRN-12345678";
    public const string OriginalAccessionNumber = "ACC-777";
    public const string OriginalStudyUid = "1.3.6.1.4.1.55555.2.1";
    public const string OriginalSeriesUid = "1.3.6.1.4.1.55555.3.1";
    public const string OriginalSopUid = "1.3.6.1.4.1.55555.1.1.1";
    public const string OriginalReferencedSopUid = "1.3.6.1.4.1.55555.9.9.9";
    public const string SafeSopClassUid = "1.2.840.10008.5.1.4.1.1.2";
    public const string OriginalPrivateValue = "PRIVATE-PHI-VALUE";
    public const string OriginalNestedPrivateValue = "NESTED-PRIVATE-PHI";
    public const string OriginalApplicationEntityTitle = "ORIGINAL_AE";
    public const string OriginalDeviceSerialNumber = "SN-123456";
    public const string OriginalInstitutionName = "GENERAL HOSPITAL";

    public static DicomFile CreateDefault(string modality = "CT", string burnedInAnnotation = "NO")
    {
        var dataset = new DicomDataset
        {
            { DicomTag.SOPClassUID, SafeSopClassUid },
            { DicomTag.SOPInstanceUID, OriginalSopUid },
            { DicomTag.StudyInstanceUID, OriginalStudyUid },
            { DicomTag.SeriesInstanceUID, OriginalSeriesUid },
            { DicomTag.PatientName, OriginalPatientName },
            { DicomTag.PatientID, OriginalPatientId },
            { DicomTag.PatientBirthDate, "19800115" },
            { DicomTag.PatientSex, "M" },
            { DicomTag.PatientAge, "045Y" },
            { DicomTag.PatientSize, "180" },
            { DicomTag.PatientWeight, "75" },
            { DicomTag.AccessionNumber, OriginalAccessionNumber },
            { DicomTag.StudyDate, "20240115" },
            { DicomTag.StudyTime, "120000" },
            { DicomTag.SeriesDate, "20240115" },
            { DicomTag.SeriesTime, "121500" },
            { DicomTag.ContentDate, "20240115" },
            { DicomTag.ContentTime, "122000" },
            { DicomTag.StudyID, "STUDY-42" },
            { DicomTag.Modality, modality },
            { DicomTag.BodyPartExamined, "CHEST" },
            { DicomTag.InstitutionName, OriginalInstitutionName },
            { DicomTag.Manufacturer, "ACME" },
            { DicomTag.ManufacturerModelName, "MODEL-X" },
            { DicomTag.DeviceSerialNumber, OriginalDeviceSerialNumber },
            { DicomTag.StationName, "STATION-1" },
            { DicomTag.ReferringPhysicianName, "SMITH^ALICE" },
            { DicomTag.PerformingPhysicianName, "JONES^BOB" },
            { DicomTag.OperatorsName, "TECH^CARL" },
            { DicomTag.StudyDescription, "CHEST CT WITH CONTRAST" },
            { DicomTag.SeriesDescription, "AXIAL SERIES" },
            { DicomTag.ImageComments, "COMMENTS^WITH-DATA" },
            { DicomTag.BurnedInAnnotation, burnedInAnnotation },
            { DicomTag.PhotometricInterpretation, "MONOCHROME2" },
            { DicomTag.Rows, (ushort)2 },
            { DicomTag.Columns, (ushort)2 },
            { DicomTag.BitsAllocated, (ushort)8 },
            { DicomTag.BitsStored, (ushort)8 },
            { DicomTag.HighBit, (ushort)7 },
            { DicomTag.PixelRepresentation, (ushort)0 },
            { DicomTag.SamplesPerPixel, (ushort)1 },
        };

        dataset.Add(new DicomOtherByte(DicomTag.PixelData, PixelBytes()));
        dataset.Add(new DicomLongString(new DicomTag(0x0010, 0x1000), "ALT-999"));
        dataset.Add(new DicomUnsignedLong(new DicomTag(0x0008, 0x0000), 0));
        dataset.Add(new DicomLongString(new DicomTag(0x0011, 0x0010), "ACME_PRIVATE"));
        dataset.Add(new DicomLongString(new DicomTag(0x0011, 0x1001), OriginalPrivateValue));

        var deepSequence = new DicomDataset
        {
            { DicomTag.CodeMeaning, "DEEP-MEANING" },
        };
        deepSequence.Add(new DicomLongString(new DicomTag(0x0011, 0x1002), OriginalNestedPrivateValue));
        var middleSequence = new DicomDataset
        {
            { DicomTag.CodeValue, "MIDDLE-CODE" },
        };
        middleSequence.Add(new DicomSequence(DicomTag.ReferencedImageSequence, deepSequence));
        var outerSequence = new DicomDataset
        {
            { DicomTag.ReferencedSOPClassUID, SafeSopClassUid },
            { DicomTag.ReferencedSOPInstanceUID, OriginalReferencedSopUid },
        };
        outerSequence.Add(new DicomSequence(DicomTag.ReferencedStudySequence, middleSequence));
        dataset.Add(new DicomSequence(DicomTag.ReferencedStudySequence, outerSequence));

        var file = new DicomFile(dataset);
        file.FileMetaInfo.MediaStorageSOPClassUID = DicomUID.Parse(SafeSopClassUid);
        file.FileMetaInfo.MediaStorageSOPInstanceUID = DicomUID.Parse(OriginalSopUid);
        file.FileMetaInfo.TransferSyntax = DicomTransferSyntax.ExplicitVRLittleEndian;
        file.FileMetaInfo.ImplementationClassUID = DicomUID.Parse("1.2.3.4.5.6");
        file.FileMetaInfo.SourceApplicationEntityTitle = OriginalApplicationEntityTitle;
        file.FileMetaInfo.AddOrUpdate(DicomTag.PrivateInformationCreatorUID, "1.2.840.99999.1");
        file.FileMetaInfo.Add(new DicomOtherByte(DicomTag.PrivateInformation, System.Text.Encoding.ASCII.GetBytes("META-PRIVATE-PHI")));
        return file;
    }

    public static string SaveDefault(string directory, string fileName = "source.dcm", string modality = "CT", string burnedInAnnotation = "NO")
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        var file = CreateDefault(modality, burnedInAnnotation);
        file.Save(path);
        return path;
    }

    public static byte[] PixelBytes() => [0x01, 0x02, 0x03, 0x04];
}

/// <summary>测试用固定时间提供器。</summary>
public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Current { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Current;

    public void Advance(TimeSpan delta) => Current = Current.Add(delta);
}
