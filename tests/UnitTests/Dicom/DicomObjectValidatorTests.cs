using FellowOakDicom;
using ImagingFlow.Gateway.Dicom;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomObjectValidatorTests
{
    [Fact]
    public void ValidateFile_ReturnsSuccess_ForSupportedSyntheticFile()
    {
        var path = CreateSyntheticFile();
        try
        {
            var result = DicomObjectValidator.ValidateFile(path);

            Assert.True(result.Success, $"ErrorCode={result.ErrorCode}, ErrorMessage={result.ErrorMessage}");
            Assert.Equal(string.Empty, result.ErrorCode);
            Assert.Equal(string.Empty, result.ErrorMessage);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ValidateFile_ReturnsObjectFileMissing_WhenFileDoesNotExist()
    {
        var path = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.dcm");

        var result = DicomObjectValidator.ValidateFile(path);

        Assert.False(result.Success);
        Assert.Equal(DicomObjectValidator.ObjectFileMissingErrorCode, result.ErrorCode);
    }

    [Fact]
    public void ValidateFile_ReturnsInvalidDicomFile_WhenFileIsNotDicom()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-bad-{Guid.NewGuid():N}.dcm");
        File.WriteAllText(path, "this is not a dicom file");
        try
        {
            var result = DicomObjectValidator.ValidateFile(path);

            Assert.False(result.Success);
            Assert.Equal(DicomObjectValidator.InvalidDicomFileErrorCode, result.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ValidateFile_ReturnsUnsupportedSopClass_WhenSopClassNotInMatrix()
    {
        var path = CreateFileWithSopClass(DicomUID.PatientRootQueryRetrieveInformationModelFind);
        try
        {
            var result = DicomObjectValidator.ValidateFile(path);

            Assert.False(result.Success);
            Assert.Equal(DicomObjectValidator.UnsupportedSopClassErrorCode, result.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ValidateFile_ReturnsUnsupportedTransferSyntax_WhenTransferSyntaxNotInMatrix()
    {
        var path = CreateFileWithTransferSyntax(DicomTransferSyntax.DeflatedExplicitVRLittleEndian);
        try
        {
            var result = DicomObjectValidator.ValidateFile(path);

            Assert.False(result.Success);
            Assert.Equal(DicomObjectValidator.UnsupportedTransferSyntaxErrorCode, result.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ValidateFile_ReturnsSuccess_ForSupportedCompressedTransferSyntax()
    {
        var path = CreateFileWithTransferSyntax(DicomTransferSyntax.JPEG2000Lossless);
        try
        {
            var result = DicomObjectValidator.ValidateFile(path);

            Assert.True(result.Success, $"ErrorCode={result.ErrorCode}, ErrorMessage={result.ErrorMessage}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ValidateFile_ThrowsForNullFile()
    {
        Assert.Throws<ArgumentNullException>(() => DicomObjectValidator.ValidateFile((DicomFile)null!));
    }

    [Fact]
    public void ValidateFile_ReturnsUnsupportedSopClass_WhenSopClassMissing()
    {
        var result = DicomObjectValidator.ValidateFile(new DicomFile());

        Assert.False(result.Success);
        Assert.Equal(DicomObjectValidator.UnsupportedSopClassErrorCode, result.ErrorCode);
        Assert.Contains("(missing)", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateFile_ReturnsUnsupportedSopClass_WhenSopClassIsNotAValidUid()
    {
#pragma warning disable CS0618
        var dataset = new DicomDataset { AutoValidate = false };
#pragma warning restore CS0618
        dataset.Add(DicomTag.SOPClassUID, "not-a-uid");
        dataset.Add(DicomTag.SOPInstanceUID, "2.25.1");
        var file = new DicomFile(dataset);

        var result = DicomObjectValidator.ValidateFile(file);

        Assert.False(result.Success);
        Assert.Equal(DicomObjectValidator.UnsupportedSopClassErrorCode, result.ErrorCode);
        Assert.Contains("(missing)", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateFile_ReturnsSuccess_WhenFileMetaInfoIsNullAndDatasetTransferSyntaxIsSupported()
    {
        var dataset = SyntheticDicomFixtureGenerator.CreateDataset();
        var file = new NullFileMetaDicomFile(dataset);

        var result = DicomObjectValidator.ValidateFile(file);

        Assert.True(result.Success, $"ErrorCode={result.ErrorCode}, ErrorMessage={result.ErrorMessage}");
    }

    [Fact]
    public void ValidateFile_ReturnsSuccess_WhenFileMetaHasNoTransferSyntaxAndDatasetTransferSyntaxIsSupported()
    {
        var dataset = SyntheticDicomFixtureGenerator.CreateDataset();
        var file = new DicomFile();
        SetDataset(file, dataset);

        var result = DicomObjectValidator.ValidateFile(file);

        Assert.True(result.Success, $"ErrorCode={result.ErrorCode}, ErrorMessage={result.ErrorMessage}");
    }

    [Fact]
    public void ValidateFile_ReturnsUnsupportedTransferSyntax_WhenDatasetTransferSyntaxIsMissing()
    {
        var dataset = new DicomDataset((DicomTransferSyntax)null!);
        dataset.Add(DicomTag.SOPClassUID, DicomUID.SecondaryCaptureImageStorage.UID);
        dataset.Add(DicomTag.SOPInstanceUID, "2.25.1");
        var file = new DicomFile();
        SetDataset(file, dataset);

        var result = DicomObjectValidator.ValidateFile(file);

        Assert.False(result.Success);
        Assert.Equal(DicomObjectValidator.UnsupportedTransferSyntaxErrorCode, result.ErrorCode);
        Assert.Contains("(missing)", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateFile_ThrowsForBlankPath()
    {
        Assert.Throws<ArgumentException>(() => DicomObjectValidator.ValidateFile(" "));
    }

    private static void SetDataset(DicomFile file, DicomDataset dataset)
    {
        var property = typeof(DicomFile).GetProperty(
            nameof(DicomFile.Dataset),
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        property.SetValue(file, dataset);
    }

    private sealed class NullFileMetaDicomFile : DicomFile
    {
        public NullFileMetaDicomFile(DicomDataset dataset)
            : base(dataset)
        {
            FileMetaInfo = null!;
        }
    }

    private static string CreateSyntheticFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-validator-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(null, path);
        return path;
    }

    private static string CreateFileWithSopClass(DicomUID sopClassUid)
    {
        DicomRuntime.EnsureInitialized();
        var dataset = SyntheticDicomFixtureGenerator.CreateDataset();
        dataset.AddOrUpdate(DicomTag.SOPClassUID, sopClassUid);
        var file = new DicomFile(dataset);
        file.FileMetaInfo.MediaStorageSOPClassUID = sopClassUid;
        file.FileMetaInfo.MediaStorageSOPInstanceUID = DicomUID.Parse(
            dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID));
        file.FileMetaInfo.TransferSyntax = DicomTransferSyntax.ExplicitVRLittleEndian;
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-sop-{Guid.NewGuid():N}.dcm");
        file.Save(path);
        return path;
    }

    private static string CreateFileWithTransferSyntax(DicomTransferSyntax transferSyntax)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-ts-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(
            new SyntheticDicomFixtureSpec { TransferSyntax = transferSyntax },
            path);
        return path;
    }
}
