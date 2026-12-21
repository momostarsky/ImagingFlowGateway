using FellowOakDicom;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Dicom;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomMetadataExtractorTests
{
    [Fact]
    public void Extract_ReturnsExpectedMetadata_FromSyntheticFile()
    {
        DicomRuntime.EnsureInitialized();
        var file = SyntheticDicomFixtureGenerator.CreateFile();
        var uids = SyntheticDicomFixtureGenerator.CreateUids(SyntheticDicomFixtureGenerator.DefaultFixtureKey);

        var metadata = DicomMetadataExtractor.Extract(file);

        Assert.Equal(uids.Instance, metadata.SopInstanceUid);
        Assert.Equal(DicomUID.SecondaryCaptureImageStorage.UID, metadata.SopClassUid);
        Assert.Equal(uids.Study, metadata.StudyInstanceUid);
        Assert.Equal(uids.Series, metadata.SeriesInstanceUid);
        Assert.Equal("OT", metadata.Modality);
        Assert.Equal("Synthetic Fixture", metadata.StudyDescription);
        Assert.Equal(DicomTransferSyntax.ExplicitVRLittleEndian.UID.UID, metadata.TransferSyntaxUid);
        Assert.Equal(SyntheticDicomFixtureGenerator.SyntheticSourceApplicationEntityTitle, metadata.SourceAeTitle);
    }

    [Fact]
    public void Extract_UsesAssociationCallingAe_WhenProvided()
    {
        DicomRuntime.EnsureInitialized();
        var file = SyntheticDicomFixtureGenerator.CreateFile();
        var association = new DicomAssociation("ASSOC_SCU", "IMAGINGFLOW");

        var metadata = DicomMetadataExtractor.Extract(file, association);

        Assert.Equal("ASSOC_SCU", metadata.SourceAeTitle);
    }

    [Fact]
    public void Extract_ReturnsNullOptionalFields_WhenMissing()
    {
        DicomRuntime.EnsureInitialized();
        var dataset = SyntheticDicomFixtureGenerator.CreateDataset();
        dataset.Remove(DicomTag.Modality);
        dataset.Remove(DicomTag.StudyDescription);
        var file = new DicomFile(dataset);

        var metadata = DicomMetadataExtractor.Extract(file);

        Assert.Null(metadata.Modality);
        Assert.Null(metadata.StudyDescription);
    }

    [Fact]
    public void Extract_Throws_WhenSopInstanceUidMissing()
    {
        DicomRuntime.EnsureInitialized();
        var dataset = SyntheticDicomFixtureGenerator.CreateDataset();
        dataset.Remove(DicomTag.SOPInstanceUID);
        var file = new DicomFile();
        file.Dataset.Add(dataset);
        file.FileMetaInfo.MediaStorageSOPClassUID = DicomUID.SecondaryCaptureImageStorage;
        file.FileMetaInfo.MediaStorageSOPInstanceUID = DicomUID.Parse("2.25.1");
        file.FileMetaInfo.TransferSyntax = DicomTransferSyntax.ExplicitVRLittleEndian;

        var exception = Assert.Throws<InvalidOperationException>(() => DicomMetadataExtractor.Extract(file));

        Assert.Contains("SOPInstanceUID", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Extract_Throws_WhenStudyInstanceUidMissing()
    {
        DicomRuntime.EnsureInitialized();
        var dataset = SyntheticDicomFixtureGenerator.CreateDataset();
        dataset.Remove(DicomTag.StudyInstanceUID);
        var file = new DicomFile();
        file.Dataset.Add(dataset);
        file.FileMetaInfo.MediaStorageSOPClassUID = DicomUID.SecondaryCaptureImageStorage;
        file.FileMetaInfo.MediaStorageSOPInstanceUID = DicomUID.Parse(dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID));
        file.FileMetaInfo.TransferSyntax = DicomTransferSyntax.ExplicitVRLittleEndian;

        var exception = Assert.Throws<InvalidOperationException>(() => DicomMetadataExtractor.Extract(file));

        Assert.Contains("StudyInstanceUID", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Extract_Throws_ForNullFile()
    {
        Assert.Throws<ArgumentNullException>(() => DicomMetadataExtractor.Extract(null!));
    }

    [Fact]
    public void Extract_FallsBackToFileMetaSourceAe_WhenAssociationCallingAeBlank()
    {
        DicomRuntime.EnsureInitialized();
        var file = SyntheticDicomFixtureGenerator.CreateFile();
        var association = new DicomAssociation(" ", "IMAGINGFLOW");

        var metadata = DicomMetadataExtractor.Extract(file, association);

        Assert.Equal(SyntheticDicomFixtureGenerator.SyntheticSourceApplicationEntityTitle, metadata.SourceAeTitle);
    }

    [Fact]
    public void Extract_ReturnsNullSourceAe_WhenNoAssociationAndNoFileMetaSourceAe()
    {
        DicomRuntime.EnsureInitialized();
        var dataset = SyntheticDicomFixtureGenerator.CreateDataset();
        var file = new DicomFile(dataset);

        var metadata = DicomMetadataExtractor.Extract(file);

        Assert.Null(metadata.SourceAeTitle);
    }

    [Fact]
    public void Extract_UsesDatasetTransferSyntax_WhenFileMetaInfoIsNull()
    {
        DicomRuntime.EnsureInitialized();
        var dataset = SyntheticDicomFixtureGenerator.CreateDataset();
        var file = new NullFileMetaDicomFile(dataset);

        var metadata = DicomMetadataExtractor.Extract(file);

        Assert.Equal(DicomTransferSyntax.ExplicitVRLittleEndian.UID.UID, metadata.TransferSyntaxUid);
        Assert.Null(metadata.SourceAeTitle);
    }

    [Fact]
    public void Extract_UsesDatasetTransferSyntax_WhenFileMetaHasNoTransferSyntax()
    {
        DicomRuntime.EnsureInitialized();
        var dataset = SyntheticDicomFixtureGenerator.CreateDataset();
        var file = new DicomFile();
        var property = typeof(DicomFile).GetProperty(
            nameof(DicomFile.Dataset),
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        property.SetValue(file, dataset);

        var metadata = DicomMetadataExtractor.Extract(file);

        Assert.Equal(DicomTransferSyntax.ExplicitVRLittleEndian.UID.UID, metadata.TransferSyntaxUid);
    }

    private sealed class NullFileMetaDicomFile : DicomFile
    {
        public NullFileMetaDicomFile(DicomDataset dataset)
            : base(dataset)
        {
            FileMetaInfo = null!;
        }
    }

    [Fact]
    public void ResolveTransferSyntaxUid_PrefersFileMetaValue()
    {
        var uid = DicomMetadataExtractor.ResolveTransferSyntaxUid("1.2.840.10008.1.2.1", "1.2.840.10008.1.2");

        Assert.Equal("1.2.840.10008.1.2.1", uid);
    }

    [Fact]
    public void ResolveTransferSyntaxUid_FallsBackToDatasetValue()
    {
        var uid = DicomMetadataExtractor.ResolveTransferSyntaxUid(null, "1.2.840.10008.1.2");

        Assert.Equal("1.2.840.10008.1.2", uid);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("not-a-uid", "1.2.3")]
    public void ResolveTransferSyntaxUid_Throws_WhenNoValidTransferSyntax(string? fileMetaUid, string? datasetUid)
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => DicomMetadataExtractor.ResolveTransferSyntaxUid(fileMetaUid, datasetUid));

        Assert.Contains("Transfer Syntax UID", exception.Message, StringComparison.Ordinal);
    }
}
