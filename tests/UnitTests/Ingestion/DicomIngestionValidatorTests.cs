using System.Security.Cryptography;
using FellowOakDicom;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.Ingestion;

namespace ImagingFlow.Gateway.UnitTests.Ingestion;

public sealed class DicomIngestionValidatorTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        "ifgw-validator-" + Guid.NewGuid().ToString("N"));

    public DicomIngestionValidatorTests()
    {
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task ValidateFileAsync_Succeeds_ForSupportedSyntheticFile()
    {
        var path = WriteSyntheticFile();
        var expectedHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path)));
        var validator = new DicomIngestionValidator(10_000_000);

        var result = await validator.ValidateFileAsync(path, "STORESCU", CancellationToken.None);

        Assert.True(result.Success, $"{result.ErrorCode}: {result.ErrorMessage}");
        var validated = Assert.IsType<ValidatedDicomObject>(result.ValidatedObject);
        Assert.Equal(expectedHash, validated.Sha256);
        Assert.Equal(expectedHash, validated.Sha256.ToUpperInvariant());
        Assert.Equal(new FileInfo(path).Length, validated.SizeBytes);
        Assert.Equal("STORESCU", validated.Metadata.SourceAeTitle);
        Assert.False(validated.PermissiveSyntaxUsed);
    }

    [Fact]
    public async Task ValidateFileAsync_Fails_WhenFileMissing()
    {
        var validator = new DicomIngestionValidator(1024);

        var result = await validator.ValidateFileAsync(Path.Combine(_tempDirectory, "absent.dcm"), "AE", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(DicomObjectValidator.ObjectFileMissingErrorCode, result.ErrorCode);
    }

    [Fact]
    public async Task ValidateFileAsync_Fails_WhenFileEmpty()
    {
        var path = Path.Combine(_tempDirectory, "empty.dcm");
        await File.WriteAllBytesAsync(path, []);
        var validator = new DicomIngestionValidator(1024);

        var result = await validator.ValidateFileAsync(path, "AE", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(DicomIngestionValidator.EmptyFileErrorCode, result.ErrorCode);
    }

    [Fact]
    public async Task ValidateFileAsync_Fails_WhenNotDicom()
    {
        var path = Path.Combine(_tempDirectory, "bad.dcm");
        await File.WriteAllTextAsync(path, "not dicom");
        var validator = new DicomIngestionValidator(1024);

        var result = await validator.ValidateFileAsync(path, "AE", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(DicomObjectValidator.InvalidDicomFileErrorCode, result.ErrorCode);
    }

    [Fact]
    public async Task ValidateFileAsync_Fails_WhenObjectExceedsMaximumSize()
    {
        var path = WriteSyntheticFile();
        var validator = new DicomIngestionValidator(16);

        var result = await validator.ValidateFileAsync(path, "AE", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(DicomIngestionValidator.MaxObjectSizeExceededErrorCode, result.ErrorCode);
    }

    [Fact]
    public async Task ValidateFileAsync_Fails_WhenSopClassUnsupported()
    {
        var path = WriteSyntheticFile(file => file.Dataset.AddOrUpdate(
            DicomTag.SOPClassUID,
            DicomUID.PatientRootQueryRetrieveInformationModelFind));
        var validator = new DicomIngestionValidator(10_000_000);

        var result = await validator.ValidateFileAsync(path, "AE", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(DicomObjectValidator.UnsupportedSopClassErrorCode, result.ErrorCode);
    }

    [Fact]
    public async Task ValidateFileAsync_Fails_WhenMediaStorageSopInstanceUidMismatches()
    {
        var path = WriteSyntheticFile(file =>
            file.FileMetaInfo.MediaStorageSOPInstanceUID = new DicomUID(
                "1.2.826.0.1.3680043.8.498.999999",
                "Mismatch",
                DicomUidType.SOPInstance));
        var validator = new DicomIngestionValidator(10_000_000);

        var result = await validator.ValidateFileAsync(path, "AE", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(DicomIngestionValidator.SopInstanceUidMismatchErrorCode, result.ErrorCode);
    }

    [Fact]
    public void ValidateRequest_Succeeds_ForValidRequest()
    {
        var validator = new DicomIngestionValidator(new DicomOptions());
        var request = new CStoreIngestionRequest("/tmp/incoming.dcm", CreateMetadata(), 100, new string('A', 64));

        var result = validator.ValidateRequest(request);

        Assert.True(result.Success);
        Assert.NotNull(result.ValidatedObject);
    }

    [Theory]
    [InlineData(" ", 100, "A", DicomIngestionValidator.RequestValidationFailedErrorCode)]
    [InlineData("/tmp/a.dcm", 0, "A", DicomIngestionValidator.RequestValidationFailedErrorCode)]
    [InlineData("/tmp/a.dcm", 100, " ", DicomIngestionValidator.RequestValidationFailedErrorCode)]
    public void ValidateRequest_Fails_ForInvalidRequest(
        string path,
        long size,
        string sha,
        string expectedErrorCode)
    {
        var validator = new DicomIngestionValidator(new DicomOptions());
        var request = new CStoreIngestionRequest(path, CreateMetadata(), size, sha);

        var result = validator.ValidateRequest(request);

        Assert.False(result.Success);
        Assert.Equal(expectedErrorCode, result.ErrorCode);
    }

    [Fact]
    public void ValidateRequest_Fails_ForInvalidMetadataUid()
    {
        var validator = new DicomIngestionValidator(new DicomOptions());
        var metadata = CreateMetadata() with { SeriesInstanceUid = "invalid uid" };

        var result = validator.ValidateRequest(new CStoreIngestionRequest("/tmp/a.dcm", metadata, 100, "sha"));

        Assert.False(result.Success);
        Assert.Equal(DicomIngestionValidator.RequestValidationFailedErrorCode, result.ErrorCode);
        Assert.Contains("Series Instance UID", result.ErrorMessage, StringComparison.Ordinal);
    }

    private string WriteSyntheticFile(Action<DicomFile>? mutate = null)
    {
        var path = Path.Combine(_tempDirectory, $"fixture-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(null, path);
        if (mutate is not null)
        {
            var file = DicomFile.Open(path);
            mutate(file);
            file.Save(path);
        }

        return path;
    }

    private static CStoreMetadata CreateMetadata()
        => new(
            "1.2.826.0.1.3680043.8.498.1",
            "1.2.840.10008.5.1.4.1.1.7",
            "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.3",
            "CT",
            "Study Description",
            "1.2.840.10008.1.2.1",
            "SRC");
}
