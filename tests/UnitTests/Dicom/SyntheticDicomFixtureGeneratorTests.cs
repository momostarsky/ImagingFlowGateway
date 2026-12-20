using System.Security.Cryptography;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;
using ImagingFlow.Gateway.Dicom;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class SyntheticDicomFixtureGeneratorTests
{
    private static readonly DicomTransferSyntax[] LosslessCompressedSyntaxes =
    [
        DicomTransferSyntax.JPEG2000Lossless,
        DicomTransferSyntax.JPEGLSLossless,
        DicomTransferSyntax.RLELossless,
    ];

    [Fact]
    public void CreateDataset_ContainsSyntheticMetadataAndPixelData()
    {
        var dataset = SyntheticDicomFixtureGenerator.CreateDataset();

        Assert.Equal(DicomUID.SecondaryCaptureImageStorage, dataset.GetSingleValue<DicomUID>(DicomTag.SOPClassUID));
        Assert.Equal(SyntheticDicomFixtureGenerator.SyntheticPatientName, dataset.GetSingleValue<string>(DicomTag.PatientName));
        Assert.Equal(SyntheticDicomFixtureGenerator.SyntheticPatientId, dataset.GetSingleValue<string>(DicomTag.PatientID));
        Assert.Equal(SyntheticDicomFixtureGenerator.SyntheticAccessionNumber, dataset.GetSingleValue<string>(DicomTag.AccessionNumber));
        Assert.Equal((ushort)64, dataset.GetSingleValue<ushort>(DicomTag.Rows));
        Assert.Equal((ushort)64, dataset.GetSingleValue<ushort>(DicomTag.Columns));
        Assert.Equal((ushort)8, dataset.GetSingleValue<ushort>(DicomTag.BitsAllocated));
        Assert.Equal("MONOCHROME2", dataset.GetSingleValue<string>(DicomTag.PhotometricInterpretation));

        var pixelData = DicomPixelData.Create(dataset);
        Assert.Equal(1, pixelData.NumberOfFrames);
        Assert.Equal(64 * 64, pixelData.GetFrame(0).Size);
    }

    [Fact]
    public void CreateDataset_GeneratesValidDeterministicUids()
    {
        var first = SyntheticDicomFixtureGenerator.CreateDataset();
        var second = SyntheticDicomFixtureGenerator.CreateDataset();

        var study = first.GetSingleValue<string>(DicomTag.StudyInstanceUID);
        var series = first.GetSingleValue<string>(DicomTag.SeriesInstanceUID);
        var instance = first.GetSingleValue<string>(DicomTag.SOPInstanceUID);

        Assert.True(DicomUidValidator.IsValid(study));
        Assert.True(DicomUidValidator.IsValid(series));
        Assert.True(DicomUidValidator.IsValid(instance));
        Assert.StartsWith(study + ".", series, StringComparison.Ordinal);
        Assert.StartsWith(series + ".", instance, StringComparison.Ordinal);
        Assert.Equal(study, second.GetSingleValue<string>(DicomTag.StudyInstanceUID));
        Assert.Equal(series, second.GetSingleValue<string>(DicomTag.SeriesInstanceUID));
        Assert.Equal(instance, second.GetSingleValue<string>(DicomTag.SOPInstanceUID));
    }

    [Fact]
    public void CreateUids_DiffersByFixtureKey()
    {
        var first = SyntheticDicomFixtureGenerator.CreateUids("fixture-a");
        var second = SyntheticDicomFixtureGenerator.CreateUids("fixture-b");

        Assert.NotEqual(first.Study, second.Study);
        Assert.NotEqual(first.Instance, second.Instance);
    }

    [Fact]
    public void CreateFile_SetsFileMetaInformation()
    {
        var file = SyntheticDicomFixtureGenerator.CreateFile();

        Assert.Equal(DicomTransferSyntax.ExplicitVRLittleEndian, file.FileMetaInfo.TransferSyntax);
        Assert.Equal(DicomUID.SecondaryCaptureImageStorage, file.FileMetaInfo.MediaStorageSOPClassUID);
        Assert.Equal(
            file.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID),
            file.FileMetaInfo.MediaStorageSOPInstanceUID.UID);
        Assert.Equal(
            SyntheticDicomFixtureGenerator.SyntheticImplementationVersionName,
            file.FileMetaInfo.ImplementationVersionName);
        Assert.Equal(
            SyntheticDicomFixtureGenerator.SyntheticSourceApplicationEntityTitle,
            file.FileMetaInfo.SourceApplicationEntityTitle);
        Assert.True(DicomUidValidator.IsValid(file.FileMetaInfo.ImplementationClassUID.UID));
    }

    [Fact]
    public void Save_ThenOpen_RoundTripsDatasetAndFileMeta()
    {
        var path = CreateTempPath();
        try
        {
            SyntheticDicomFixtureGenerator.Save(null, path);

            var opened = DicomFile.Open(path);

            Assert.Equal(DicomTransferSyntax.ExplicitVRLittleEndian, opened.FileMetaInfo.TransferSyntax);
            Assert.Equal(DicomTransferSyntax.ExplicitVRLittleEndian, opened.Dataset.InternalTransferSyntax);
            Assert.Equal(SyntheticDicomFixtureGenerator.SyntheticPatientName, opened.Dataset.GetSingleValue<string>(DicomTag.PatientName));
            Assert.Equal(SyntheticDicomFixtureGenerator.SyntheticPatientId, opened.Dataset.GetSingleValue<string>(DicomTag.PatientID));
            Assert.Equal((ushort)64, opened.Dataset.GetSingleValue<ushort>(DicomTag.Rows));
            Assert.Equal((ushort)64, opened.Dataset.GetSingleValue<ushort>(DicomTag.Columns));

            var expectedPixels = SyntheticDicomFixtureGenerator.CreatePixelData(64, 64);
            var actualPixels = DicomPixelData.Create(opened.Dataset).GetFrame(0).Data;
            Assert.Equal(expectedPixels, actualPixels);
        }
        finally
        {
            DeleteTempFile(path);
        }
    }

    [Fact]
    public void Save_IsDeterministic_ForSameSpec()
    {
        var firstPath = CreateTempPath();
        var secondPath = CreateTempPath();
        try
        {
            SyntheticDicomFixtureGenerator.Save(null, firstPath);
            SyntheticDicomFixtureGenerator.Save(null, secondPath);

            Assert.Equal(Sha256(firstPath), Sha256(secondPath));
        }
        finally
        {
            DeleteTempFile(firstPath);
            DeleteTempFile(secondPath);
        }
    }

    [Theory]
    [MemberData(nameof(LosslessSyntaxData))]
    public void Save_CompressedLossless_RoundTripsPixels(string transferSyntaxUid)
    {
        var transferSyntax = DicomTransferSyntax.Parse(transferSyntaxUid);
        var spec = new SyntheticDicomFixtureSpec { TransferSyntax = transferSyntax };
        var path = CreateTempPath();
        try
        {
            SyntheticDicomFixtureGenerator.Save(spec, path);

            var opened = DicomFile.Open(path);
            Assert.Equal(transferSyntax, opened.Dataset.InternalTransferSyntax);
            Assert.Equal(transferSyntax, opened.FileMetaInfo.TransferSyntax);

            var decoded = opened.Clone(DicomTransferSyntax.ExplicitVRLittleEndian);
            var expectedPixels = SyntheticDicomFixtureGenerator.CreatePixelData(64, 64);
            var actualPixels = DicomPixelData.Create(decoded.Dataset).GetFrame(0).Data;
            Assert.Equal(expectedPixels, actualPixels);
        }
        finally
        {
            DeleteTempFile(path);
        }
    }

    [Fact]
    public void Save_LossyJpeg_CanBeParsedAndDecoded()
    {
        var spec = new SyntheticDicomFixtureSpec { TransferSyntax = DicomTransferSyntax.JPEGProcess1 };
        var path = CreateTempPath();
        try
        {
            SyntheticDicomFixtureGenerator.Save(spec, path);

            var opened = DicomFile.Open(path);
            Assert.Equal(DicomTransferSyntax.JPEGProcess1, opened.Dataset.InternalTransferSyntax);

            var decoded = opened.Clone(DicomTransferSyntax.ExplicitVRLittleEndian);
            var pixels = DicomPixelData.Create(decoded.Dataset).GetFrame(0).Data;
            Assert.Equal(64 * 64, pixels.Length);
        }
        finally
        {
            DeleteTempFile(path);
        }
    }

    [Fact]
    public void CreatePixelData_IsDeterministic()
    {
        var first = SyntheticDicomFixtureGenerator.CreatePixelData(64, 64);
        var second = SyntheticDicomFixtureGenerator.CreatePixelData(64, 64);

        Assert.Equal(4096, first.Length);
        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData(0, 64)]
    [InlineData(64, 0)]
    public void CreatePixelData_Throws_ForZeroDimensions(ushort width, ushort height)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SyntheticDicomFixtureGenerator.CreatePixelData(width, height));
    }

    [Fact]
    public void CreateDataset_Throws_ForInvalidSpec()
    {
        Assert.Throws<ArgumentException>(
            () => SyntheticDicomFixtureGenerator.CreateDataset(new SyntheticDicomFixtureSpec { FixtureKey = " " }));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SyntheticDicomFixtureGenerator.CreateDataset(new SyntheticDicomFixtureSpec { Width = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SyntheticDicomFixtureGenerator.CreateDataset(new SyntheticDicomFixtureSpec { Height = 0 }));
    }

    [Fact]
    public void CreateRoot_ProducesValidUid()
    {
        var root = SyntheticDicomFixtureGenerator.CreateRoot(SyntheticDicomFixtureGenerator.DefaultFixtureKey);

        Assert.StartsWith(SyntheticDicomFixtureGenerator.SyntheticUidRootPrefix, root, StringComparison.Ordinal);
        Assert.True(DicomUidValidator.IsValid(root));
        Assert.True(root.Length < DicomUidValidator.MaxLength);
    }

    public static TheoryData<string> LosslessSyntaxData => new(
        LosslessCompressedSyntaxes.Select(transferSyntax => transferSyntax.UID.UID));

    private static string CreateTempPath() =>
        Path.Combine(Path.GetTempPath(), $"imagingflow-fixture-{Guid.NewGuid():N}.dcm");

    private static void DeleteTempFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static string Sha256(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
