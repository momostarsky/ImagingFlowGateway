using FellowOakDicom;
using FellowOakDicom.IO.Buffer;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Security;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Research.Deidentification;
using ImagingFlow.Gateway.TestSupport;

namespace ImagingFlow.Gateway.UnitTests.Research;

public sealed class DeidentificationPipelineTests
{
    private static readonly RuleTableRegistry Registry = new();

    [Fact]
    public async Task StrictPipeline_RemovesPhiRemapsUidsPreservesPixelAndSource()
    {
        using var directory = new TemporaryDirectory();
        var sourcePath = SyntheticPhiDatasetFactory.SaveDefault(Path.Combine(directory.Path, "src"));
        var sourceBytesBefore = await File.ReadAllBytesAsync(sourcePath);
        var sourceHashBefore = DeidentificationPipeline.ComputeFileSha256(sourcePath);
        var sourceWriteTime = File.GetLastWriteTimeUtc(sourcePath);
        var outputPath = Path.Combine(directory.Path, "out", "anon.dcm");
        await using var database = new ResearchInMemoryDatabase();
        var key = MappingEncryption.GenerateKey();
        var mappingStore = new MappingStore(database, new StaticMappingKeyProvider(key));
        var pipeline = new DeidentificationPipeline(mappingStore);
        var profile = ResolveProfile(DeidentificationProfileType.StrictSafeHarbor);
        var jobKey = MappingEncryption.DeriveJobKey(key, Guid.NewGuid());

        var result = await pipeline.ExecuteAsync(
            new DeidentificationPipelineRequest(sourcePath, outputPath, Guid.NewGuid(), profile, jobKey),
            CancellationToken.None);

        Assert.Equal(sourceHashBefore, result.SourceSha256);
        Assert.Equal(sourceHashBefore, DeidentificationPipeline.ComputeFileSha256(sourcePath));
        Assert.Equal(sourceWriteTime, File.GetLastWriteTimeUtc(sourcePath));
        Assert.Equal(sourceBytesBefore, await File.ReadAllBytesAsync(sourcePath));
        Assert.Equal(DeidentificationPipeline.ComputeFileSha256(outputPath), result.OutputSha256);
        Assert.NotEqual(sourceHashBefore, result.OutputSha256);
        Assert.Equal("CT", result.Modality);
        Assert.Equal("CHEST", result.BodyPartExamined);
        Assert.Equal(string.Empty, result.ShiftedStudyDate);
        Assert.Equal("1.2.840.10008.1.2.1", result.TransferSyntaxUid);
        Assert.Equal(32, result.AnonPatientKey.Length);

        var output = DicomFile.Open(outputPath, FileReadOption.ReadAll);
        var dataset = output.Dataset;
        Assert.Equal("YES", dataset.GetSingleValue<string>(DicomTag.PatientIdentityRemoved));
        Assert.Contains(profile.Name, dataset.GetSingleValue<string>(DicomTag.DeidentificationMethod), StringComparison.Ordinal);
        Assert.Contains("v" + profile.Version, dataset.GetSingleValue<string>(DicomTag.DeidentificationMethod), StringComparison.Ordinal);
        Assert.False(dataset.Contains(new DicomTag(0x0028, 0x0303)));
        Assert.False(dataset.Contains(DicomTag.PatientName));
        Assert.False(dataset.Contains(DicomTag.PatientID));
        Assert.False(dataset.Contains(DicomTag.PatientBirthDate));
        Assert.False(dataset.Contains(DicomTag.AccessionNumber));
        Assert.False(dataset.Contains(DicomTag.ReferringPhysicianName));
        Assert.False(dataset.Contains(DicomTag.PerformingPhysicianName));
        Assert.False(dataset.Contains(DicomTag.OperatorsName));
        Assert.False(dataset.Contains(DicomTag.InstitutionName));
        Assert.False(dataset.Contains(DicomTag.Manufacturer));
        Assert.False(dataset.Contains(DicomTag.DeviceSerialNumber));
        Assert.False(dataset.Contains(DicomTag.StationName));
        Assert.False(dataset.Contains(new DicomTag(0x0010, 0x1000)));
        Assert.False(dataset.Contains(new DicomTag(0x0011, 0x0010)));
        Assert.False(dataset.Contains(new DicomTag(0x0011, 0x1001)));
        Assert.False(dataset.Contains(new DicomTag(0x0008, 0x0000)));
        Assert.False(dataset.Contains(DicomTag.StudyID));
        Assert.False(dataset.Contains(DicomTag.PatientWeight));
        Assert.False(dataset.Contains(DicomTag.PatientSize));
        Assert.Equal("045Y", dataset.GetSingleValue<string>(DicomTag.PatientAge));
        Assert.Equal("19000101", dataset.GetSingleValue<string>(DicomTag.StudyDate));
        Assert.Equal("19000101", dataset.GetSingleValue<string>(DicomTag.SeriesDate));
        Assert.Equal("19000101", dataset.GetSingleValue<string>(DicomTag.ContentDate));
        Assert.Equal("120000", dataset.GetSingleValue<string>(DicomTag.StudyTime));
        Assert.Equal("CHEST", dataset.GetSingleValue<string>(DicomTag.BodyPartExamined));
        Assert.Equal("CT", dataset.GetSingleValue<string>(DicomTag.Modality));
        Assert.True(!dataset.TryGetSingleValue<string>(DicomTag.StudyDescription, out var studyDescription) || studyDescription.Length == 0);
        Assert.True(!dataset.TryGetSingleValue<string>(DicomTag.SeriesDescription, out var seriesDescription) || seriesDescription.Length == 0);
        Assert.Equal("MONOCHROME2", dataset.GetSingleValue<string>(DicomTag.PhotometricInterpretation));

        var anonSop = dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID);
        var anonSeries = dataset.GetSingleValue<string>(DicomTag.SeriesInstanceUID);
        var anonStudy = dataset.GetSingleValue<string>(DicomTag.StudyInstanceUID);
        Assert.StartsWith("2.25.", anonSop, StringComparison.Ordinal);
        Assert.StartsWith("2.25.", anonSeries, StringComparison.Ordinal);
        Assert.StartsWith("2.25.", anonStudy, StringComparison.Ordinal);
        Assert.Equal(anonSop, result.AnonSopInstanceUid);
        Assert.Equal(anonSeries, result.AnonSeriesUid);
        Assert.Equal(anonStudy, result.AnonStudyUid);
        Assert.Equal(anonSop, output.FileMetaInfo.MediaStorageSOPInstanceUID!.UID);
        Assert.Equal(SyntheticPhiDatasetFactory.SafeSopClassUid, dataset.GetSingleValue<string>(DicomTag.SOPClassUID));
        Assert.Equal(SyntheticPhiDatasetFactory.SafeSopClassUid, output.FileMetaInfo.MediaStorageSOPClassUID!.UID);
        Assert.Equal("IMAGINGFLOW", output.FileMetaInfo.SourceApplicationEntityTitle);
        Assert.False(output.FileMetaInfo.Contains(DicomTag.PrivateInformationCreatorUID));
        Assert.False(output.FileMetaInfo.Contains(DicomTag.PrivateInformation));
        Assert.Equal(DicomTransferSyntax.ExplicitVRLittleEndian, output.FileMetaInfo.TransferSyntax);

        var outer = dataset.GetSequence(DicomTag.ReferencedStudySequence).Items[0];
        var remappedReference = outer.GetSingleValue<string>(DicomTag.ReferencedSOPInstanceUID);
        Assert.StartsWith("2.25.", remappedReference, StringComparison.Ordinal);
        var middle = outer.GetSequence(DicomTag.ReferencedStudySequence).Items[0];
        Assert.False(middle.Contains(new DicomTag(0x0011, 0x0012)));
        Assert.False(middle.Contains(new DicomTag(0x0011, 0x0010)));
        var deep = middle.GetSequence(DicomTag.ReferencedImageSequence).Items[0];
        Assert.False(deep.Contains(DicomTag.CodeMeaning));
        Assert.False(deep.Contains(new DicomTag(0x0011, 0x1002)));
        Assert.DoesNotContain("DEEP-MEANING", File.ReadAllText(outputPath), StringComparison.Ordinal);
        Assert.DoesNotContain(SyntheticPhiDatasetFactory.OriginalReferencedSopUid, File.ReadAllText(outputPath), StringComparison.Ordinal);

        var pixel = dataset.GetValues<byte>(DicomTag.PixelData);
        Assert.Equal(SyntheticPhiDatasetFactory.PixelBytes(), pixel);
        var outputBytes = await File.ReadAllBytesAsync(outputPath);
        Assert.Contains(SyntheticPhiDatasetFactory.PixelBytes(), outputBytes);

        using var stored = await database.CreateDbContextAsync();
        var mappings = stored.DeidentMappings.ToList();
        Assert.Contains(mappings, row => row.EntityType == DeidentEntityType.Sop && row.TargetValue.StartsWith("v1:", StringComparison.Ordinal));
        Assert.DoesNotContain(mappings, row => row.SourceKey.Contains(SyntheticPhiDatasetFactory.OriginalSopUid, StringComparison.Ordinal));
        Assert.DoesNotContain(mappings, row => row.SourceKey.Contains(SyntheticPhiDatasetFactory.OriginalStudyUid, StringComparison.Ordinal));
        Assert.DoesNotContain(outputPath, output.FileMetaInfo.SourceApplicationEntityTitle, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LongitudinalPipeline_AppliesStableDateShiftAndModifiedAttribute_AndIsIdempotentPerJob()
    {
        using var directory = new TemporaryDirectory();
        var firstSource = SyntheticPhiDatasetFactory.SaveDefault(Path.Combine(directory.Path, "src1"), "a.dcm");
        var firstCopy = Path.Combine(directory.Path, "src2", "b.dcm");
        Directory.CreateDirectory(Path.GetDirectoryName(firstCopy)!);
        File.Copy(firstSource, firstCopy);
        var output1 = Path.Combine(directory.Path, "out", "1.dcm");
        var output2 = Path.Combine(directory.Path, "out", "2.dcm");
        await using var database = new ResearchInMemoryDatabase();
        var key = MappingEncryption.GenerateKey();
        var store = new MappingStore(database, new StaticMappingKeyProvider(key));
        var pipeline = new DeidentificationPipeline(store);
        var profile = ResolveProfile(DeidentificationProfileType.LongitudinalShift, shiftDays: 7);
        var jobId = Guid.NewGuid();
        var jobKey = MappingEncryption.DeriveJobKey(key, jobId);

        var result1 = await pipeline.ExecuteAsync(new DeidentificationPipelineRequest(firstSource, output1, jobId, profile, jobKey), CancellationToken.None);
        var result2 = await pipeline.ExecuteAsync(new DeidentificationPipelineRequest(firstCopy, output2, jobId, profile, jobKey), CancellationToken.None);
        Assert.Equal("2024-01-22", result1.ShiftedStudyDate);
        Assert.Equal(result1.ShiftedStudyDate, result2.ShiftedStudyDate);
        Assert.Equal(result1.AnonSopInstanceUid, result2.AnonSopInstanceUid);
        Assert.Equal(result1.AnonStudyUid, result2.AnonStudyUid);
        Assert.Equal(result1.AnonSeriesUid, result2.AnonSeriesUid);
        Assert.Equal(result1.AnonPatientKey, result2.AnonPatientKey);
        Assert.Equal(result1.OutputSha256, result2.OutputSha256);

        var dataset = DicomFile.Open(output1, FileReadOption.ReadAll).Dataset;
        Assert.Equal("MODIFIED", dataset.GetSingleValue<string>(new DicomTag(0x0028, 0x0303)));
        Assert.Equal("20240122", dataset.GetSingleValue<string>(DicomTag.StudyDate));
        Assert.Equal("20240122", dataset.GetSingleValue<string>(DicomTag.SeriesDate));
        Assert.Equal("20240122", dataset.GetSingleValue<string>(DicomTag.ContentDate));
        Assert.Equal("120000", dataset.GetSingleValue<string>(DicomTag.StudyTime));
        Assert.False(dataset.Contains(DicomTag.PatientBirthDate));
        Assert.Contains("Longitudinal", dataset.GetSingleValue<string>(DicomTag.DeidentificationMethod), StringComparison.Ordinal);

        var secondJobKey = MappingEncryption.DeriveJobKey(key, Guid.NewGuid());
        var shifted = new DateShiftService().ComputeShiftDays(secondJobKey, "patient-b");
        var otherShifted = new DateShiftService().ComputeShiftDays(secondJobKey, "patient-b");
        Assert.Equal(shifted, otherShifted);
        Assert.InRange(shifted, -365, 365);
        Assert.NotEqual(0, shifted);
    }

    [Fact]
    public async Task Pipeline_HandlesMissingSourceAndInvalidDicom_WithStableErrors()
    {
        using var directory = new TemporaryDirectory();
        await using var database = new ResearchInMemoryDatabase();
        var key = MappingEncryption.GenerateKey();
        var pipeline = new DeidentificationPipeline(new MappingStore(database, new StaticMappingKeyProvider(key)));
        var profile = ResolveProfile(DeidentificationProfileType.StrictSafeHarbor);
        var jobKey = MappingEncryption.DeriveJobKey(key, Guid.NewGuid());

        var missing = await Assert.ThrowsAsync<DeidentificationException>(() => pipeline.ExecuteAsync(
            new DeidentificationPipelineRequest(Path.Combine(directory.Path, "missing.dcm"), Path.Combine(directory.Path, "o1.dcm"), Guid.NewGuid(), profile, jobKey),
            CancellationToken.None));
        Assert.Equal(ExportErrorCodes.SourceFileMissing, missing.ErrorCode);

        var invalid = Path.Combine(directory.Path, "invalid.dcm");
        await File.WriteAllTextAsync(invalid, "not a dicom file");
        var parse = await Assert.ThrowsAsync<DeidentificationException>(() => pipeline.ExecuteAsync(
            new DeidentificationPipelineRequest(invalid, Path.Combine(directory.Path, "o2.dcm"), Guid.NewGuid(), profile, jobKey),
            CancellationToken.None));
        Assert.Equal(DeidentificationValidationErrorCodes.FileInvalid, parse.ErrorCode);
    }

    [Fact]
    public void Helpers_CoverAgeGeneralizationDateShiftZeroingAndCanary()
    {
        Assert.Equal("045Y", AgeGeneralizer.Generalize("45y"));
        Assert.Equal("089Y", AgeGeneralizer.Generalize("089Y"));
        Assert.Equal("090Y", AgeGeneralizer.Generalize("090Y"));
        Assert.Equal("090Y", AgeGeneralizer.Generalize("095Y"));
        Assert.Equal("090Y", AgeGeneralizer.Generalize("1080M"));
        Assert.Equal("1079M", AgeGeneralizer.Generalize("1079M"));
        Assert.Equal("090Y", AgeGeneralizer.Generalize("4680W"));
        Assert.Equal("090Y", AgeGeneralizer.Generalize("32850D"));
        Assert.Equal(string.Empty, AgeGeneralizer.Generalize("abc"));
        Assert.Equal(string.Empty, AgeGeneralizer.Generalize(" "));

        Assert.Equal("19000101", DateShiftService.ZeroDa("20240101"));
        Assert.Equal("19000101000000", DateShiftService.ZeroDt("20240101120000"));
        Assert.Equal("000000", DateShiftService.ZeroTm("120000"));
        Assert.Equal(string.Empty, DateShiftService.ZeroDa(""));
        Assert.Equal("20240229", DateShiftService.ShiftDa("20240131", 29));
        Assert.Equal("20230228", DateShiftService.ShiftDa("20240127", -333));
        Assert.Equal("19000101", DateShiftService.ShiftDa("bad-date", 1));
        Assert.Equal("20240130143000.123456", DateShiftService.ShiftDt("20240130143000.123456", 0));
        Assert.Equal("19000101000000", DateShiftService.ShiftDt("2024", 1));
        Assert.Equal("19000101000000", DateShiftService.ShiftDt("bad", 1));

        var dataset = new DicomDataset
        {
            { DicomTag.PatientName, "DOE^JOHN" },
            { DicomTag.PatientID, "MRN-12345678" },
            { DicomTag.AccessionNumber, "ACC-777" },
            { DicomTag.SOPInstanceUID, SyntheticPhiDatasetFactory.OriginalSopUid },
            { DicomTag.SOPClassUID, SyntheticPhiDatasetFactory.SafeSopClassUid },
        };
        var fromDataset = CanaryBuilder.FromDataset(dataset);
        Assert.Contains("DOE", fromDataset.AllTextValues);
        Assert.Contains("JOHN", fromDataset.AllTextValues);
        Assert.Contains("ACC-777", fromDataset.AllTextValues);
        Assert.Contains(SyntheticPhiDatasetFactory.OriginalSopUid, fromDataset.OriginalUids);
        Assert.DoesNotContain(SyntheticPhiDatasetFactory.SafeSopClassUid, fromDataset.OriginalUids);
        Assert.Equal("seed", CanaryBuilder.DerivePatientSeed(new DicomDataset { { DicomTag.PatientID, "seed" } }));
        Assert.Equal("anonymous", CanaryBuilder.DerivePatientSeed(new DicomDataset()));
        Assert.Equal(string.Empty, CanaryBuilder.GetStudyDateText(new DicomDataset { { DicomTag.StudyDate, "20240115" } }, false));
        Assert.Equal("2024-01-15", CanaryBuilder.GetStudyDateText(new DicomDataset { { DicomTag.StudyDate, "20240115" } }, true));
        Assert.Equal(string.Empty, CanaryBuilder.GetStudyDateText(new DicomDataset(), true));
        Assert.Equal("2024-01-15", CanaryBuilder.GetStudyDateText(new DicomDataset { { DicomTag.StudyDate, "20240115" } }, true));
        Assert.Equal(64, MappingEncryption.ComputeSha256Hex([1, 2, 3]).Length);
        Assert.Equal(32, AnonPatientKeyDeriver.Derive(MappingEncryption.GenerateKey(), "patient").Length);
        Assert.Throws<FileNotFoundException>(() => DeidentificationPipeline.ComputeFileSha256(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N"))));
    }

    private static ResolvedDeidentificationProfile ResolveProfile(
        DeidentificationProfileType type,
        int? shiftDays = null,
        DeidentificationOptionFlags? options = null)
    {
        var definition = new DeidentificationProfileDefinition(
            Guid.NewGuid(),
            "pipeline-test",
            type,
            type == DeidentificationProfileType.LongitudinalShift
                ? "LongitudinalTemporalInformationModified"
                : "BasicApplicationLevelConfidentialityProfile",
            System.Text.Json.JsonSerializer.Serialize(options ?? new DeidentificationOptionFlags()),
            shiftDays,
            RuleTableVersions.Ps315AnnexE,
            Registry.GetSnapshotHash(RuleTableVersions.Ps315AnnexE),
            3,
            DateTimeOffset.UtcNow);
        return DeidentificationProfileResolver.Resolve(definition, Registry);
    }
}
