using FellowOakDicom;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Security;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Research.Deidentification;
using ImagingFlow.Gateway.TestSupport;

namespace ImagingFlow.Gateway.UnitTests.Research;

public sealed class DeidentificationPipelineBranchTests
{
    [Fact]
    public void RuleTableMatcher_CoversOptionsScopesVrListsAndTagPatterns()
    {
        var table = new RuleTable
        {
            Version = "test.v1",
            Name = "test",
            Rules =
            [
                new TagRule { Tag = "0010,0010", Action = "KEEP", Option = "UnknownOption" },
                new TagRule { Tag = "0010,0020", Action = "KEEP", Option = "RetainPatientCharacteristics", AppliesTo = ["all"] },
                new TagRule { Tag = "0010,0030", Action = "KEEP", Option = "RetainPatientCharacteristics", AppliesTo = ["dataset"], Vr = [] },
                new TagRule { Tag = "0010,0040", Action = "KEEP", Vr = ["CS"], AppliesTo = ["nested"] },
                new TagRule { Tag = "PRIVATE", Action = "REMOVE" },
                new TagRule { Tag = "*", Action = "REMOVE" },
            ],
        };
        var options = new DeidentificationOptionFlags { RetainPatientCharacteristics = true };
        var unknownOption = RuleTableMatcher.Resolve(table, DicomTag.PatientName, "PN", options, "dataset");
        Assert.Equal(TagAction.Remove, unknownOption.ParsedAction);
        Assert.True(RuleTableMatcher.OptionEnabled(null, options));
        Assert.True(RuleTableMatcher.OptionEnabled("  ", options));
        Assert.False(RuleTableMatcher.OptionEnabled("Unknown", options));
        Assert.True(RuleTableMatcher.OptionEnabled("RetainPatientCharacteristics", options));
        Assert.False(RuleTableMatcher.OptionEnabled("RetainPatientCharacteristics", new DeidentificationOptionFlags()));

        var scopeAll = RuleTableMatcher.Resolve(table, DicomTag.PatientID, "LO", options, "dataset");
        Assert.Equal(TagAction.Keep, scopeAll.ParsedAction);
        var scopeEmptyVr = RuleTableMatcher.Resolve(table, DicomTag.PatientBirthDate, "DA", options, "dataset");
        Assert.Equal(TagAction.Keep, scopeEmptyVr.ParsedAction);
        var vrMatchWrongScope = RuleTableMatcher.Resolve(table, DicomTag.PatientSex, "CS", options, "filemeta");
        Assert.Equal(TagAction.Remove, vrMatchWrongScope.ParsedAction);
        var vrMatchRightScope = RuleTableMatcher.Resolve(table, DicomTag.PatientSex, "CS", options, "nested");
        Assert.Equal(TagAction.Keep, vrMatchRightScope.ParsedAction);
        var vrMismatch = RuleTableMatcher.Resolve(table, DicomTag.PatientSex, "PN", options, "nested");
        Assert.Equal(TagAction.Remove, vrMismatch.ParsedAction);
        var privateDefault = RuleTableMatcher.Resolve(table, new DicomTag(0x0011, 0x0010), "LO", options, "dataset");
        Assert.Equal(TagAction.Remove, privateDefault.ParsedAction);
        Assert.Equal(TagAction.Remove, RuleTableMatcher.Resolve(table, new DicomTag(0x0011, 0x0010), "LO", new DeidentificationOptionFlags { RetainSafePrivate = true }, "dataset").ParsedAction);

        var privateTable = new RuleTable
        {
            Version = "private.v1",
            Name = "private",
            Rules = [new TagRule { Tag = "0011,0010", Action = "KEEP", Option = "RetainSafePrivate" }],
        };
        Assert.Equal(TagAction.Keep, RuleTableMatcher.Resolve(privateTable, new DicomTag(0x0011, 0x0010), "LO", new DeidentificationOptionFlags { RetainSafePrivate = true }, "dataset").ParsedAction);
        Assert.Equal(TagAction.Remove, RuleTableMatcher.Resolve(privateTable, new DicomTag(0x0011, 0x0010), "LO", new DeidentificationOptionFlags(), "dataset").ParsedAction);
        Assert.Throws<ArgumentNullException>(() => RuleTableMatcher.Resolve(null!, DicomTag.PatientName, "PN", options, "dataset"));
        Assert.Throws<ArgumentNullException>(() => RuleTableMatcher.Resolve(table, DicomTag.PatientName, "PN", null!, "dataset"));
        Assert.Equal("0010,0010", RuleTableMatcher.FormatTag(DicomTag.PatientName));

        foreach (var (action, expected) in new[]
                 {
                     ("REMOVE", TagAction.Remove),
                     ("DUMMY", TagAction.Dummy),
                     ("DATE_ZERO", TagAction.DateZero),
                     ("DateShift", TagAction.DateShift),
                     ("age_generalize", TagAction.AgeGeneralize),
                     ("CLEAN_TEXT", TagAction.CleanText),
                     ("UID_REMAP", TagAction.UidRemap),
                     ("KEEP", TagAction.Keep),
                     ("dummy", TagAction.Dummy),
                 })
        {
            Assert.Equal(expected, TagRule.ParseAction(action));
            Assert.Equal(expected, new TagRule { Action = action }.ParsedAction);
        }

        Assert.Throws<RuleTableValidationException>(() => TagRule.ParseAction("unknown"));
        Assert.Throws<RuleTableValidationException>(() => TagRule.ParseAction(string.Empty));
        var rule = new TagRule { Action = "KEEP", AppliesTo = null };
        Assert.True(rule.AppliesToScope("dataset"));
        rule.AppliesTo = [];
        Assert.True(rule.AppliesToScope("dataset"));
        rule.AppliesTo = ["dataset"];
        Assert.True(rule.AppliesToScope("DATASET"));
        Assert.False(rule.AppliesToScope("nested"));
    }

    [Fact]
    public async Task CustomRuleTable_CoversDummyCleanTextDateAgeUidAndGroupLengthBranches()
    {
        using var directory = new TemporaryDirectory();
        await using var database = new ResearchInMemoryDatabase();
        var store = new MappingStore(database, new StaticMappingKeyProvider(MappingEncryption.GenerateKey()));
        var table = new RuleTable
        {
            Version = "custom.v1",
            Name = "custom",
            SafeHarborDeclared = true,
            Rules =
            [
                new TagRule { Tag = "0008,0016", Action = "KEEP" },
                new TagRule { Tag = "0010,0010", Action = "DUMMY" },
                new TagRule { Tag = "0010,0040", Action = "CLEAN_TEXT" },
                new TagRule { Tag = "0018,0015", Action = "CLEAN_TEXT" },
                new TagRule { Tag = "0020,0013", Action = "DUMMY" },
                new TagRule { Tag = "0008,0020", Action = "DATE_ZERO" },
                new TagRule { Tag = "0008,0023", Action = "DATE_ZERO" },
                new TagRule { Tag = "0008,0030", Action = "DATE_ZERO" },
                new TagRule { Tag = "0020,0010", Action = "DATE_ZERO" },
                new TagRule { Tag = "0008,0021", Action = "DATE_SHIFT" },
                new TagRule { Tag = "0008,0022", Action = "DATE_SHIFT" },
                new TagRule { Tag = "0008,0031", Action = "DATE_SHIFT" },
                new TagRule { Tag = "0008,0033", Action = "DATE_SHIFT" },
                new TagRule { Tag = "0008,0050", Action = "DATE_SHIFT" },
                new TagRule { Tag = "0010,1000", Action = "DATE_SHIFT" },
                new TagRule { Tag = "0010,1010", Action = "AGE_GENERALIZE" },
                new TagRule { Tag = "0010,1020", Action = "AGE_GENERALIZE" },
                new TagRule { Tag = "0008,0018", Action = "UID_REMAP" },
                new TagRule { Tag = "0020,000D", Action = "UID_REMAP" },
                new TagRule { Tag = "0020,000E", Action = "UID_REMAP" },
                new TagRule { Tag = "0008,0008", Action = "UID_REMAP" },
                new TagRule { Tag = "0010,1001", Action = "UID_REMAP" },
            ],
        };
        var profile = new ResolvedDeidentificationProfile(
            Guid.NewGuid(),
            "custom",
            DeidentificationProfileType.LongitudinalShift,
            "BasicApplicationLevelConfidentialityProfile",
            1,
            table.Version,
            "hash",
            new DeidentificationOptionFlags(),
            7,
            table);
        var dataset = new DicomDataset
        {
            { DicomTag.SOPClassUID, SyntheticPhiDatasetFactory.SafeSopClassUid },
            { DicomTag.SOPInstanceUID, "1.2.3.4.5.6.7.8" },
            { DicomTag.PatientName, "DOE^JANE" },
            { DicomTag.PatientSex, "F" },
            { DicomTag.BodyPartExamined, "CHEST" },
            { DicomTag.InstanceNumber, 1 },
            { DicomTag.ImageType, "ORIGINAL", "PRIMARY" },
            { DicomTag.StudyDate, "20240115" },
            { DicomTag.SeriesDate, "20240116" },
            { DicomTag.AcquisitionDate, "20240117" },
            { DicomTag.ContentDate, "20240118" },
            { DicomTag.AcquisitionDateTime, "20240115010203.456" },
            { DicomTag.StudyTime, "010203" },
            { DicomTag.SeriesTime, "010203.5" },
            { DicomTag.ContentTime, "010203" },
            { DicomTag.PatientAge, "095Y" },
            { DicomTag.StudyID, "12345" },
            { DicomTag.AccessionNumber, "ACC-1" },
            { DicomTag.StudyInstanceUID, "1.2.3.4" },
            { DicomTag.SeriesInstanceUID, "1.2.3.4.5" },
        };
        var sourceFile = new DicomFile(dataset);
        sourceFile.FileMetaInfo.MediaStorageSOPClassUID = DicomUID.Parse(SyntheticPhiDatasetFactory.SafeSopClassUid);
        sourceFile.FileMetaInfo.MediaStorageSOPInstanceUID = DicomUID.Parse("1.2.3.4.5.6.7.8");
        sourceFile.FileMetaInfo.TransferSyntax = DicomTransferSyntax.ExplicitVRLittleEndian;
        sourceFile.FileMetaInfo.ImplementationClassUID = DicomUID.Parse("1.2.3.4.5");
        sourceFile.FileMetaInfo.SourceApplicationEntityTitle = "ORIGINAL_AE";
        sourceFile.FileMetaInfo.Add(new DicomOtherByte(DicomTag.PrivateInformation, "meta-private"u8.ToArray()));
        var sourcePath = Path.Combine(directory.Path, "source.dcm");
        sourceFile.Save(sourcePath);
        var outputPath = Path.Combine(directory.Path, "out.dcm");
        var pipeline = new DeidentificationPipeline(store);

        await pipeline.ExecuteAsync(
            new DeidentificationPipelineRequest(sourcePath, outputPath, Guid.NewGuid(), profile, MappingEncryption.GenerateKey()),
            CancellationToken.None);
        var output = DicomFile.Open(outputPath, FileReadOption.ReadAll);
        Assert.True(!output.Dataset.TryGetSingleValue<string>(DicomTag.PatientName, out var patientName) || patientName.Length == 0);
        Assert.True(!output.Dataset.TryGetSingleValue<string>(DicomTag.PatientSex, out var patientSex) || patientSex.Length == 0);
        Assert.True(!output.Dataset.TryGetSingleValue<string>(DicomTag.BodyPartExamined, out var bodyPart) || bodyPart.Length == 0);
        Assert.True(!output.Dataset.TryGetSingleValue<string>(DicomTag.InstanceNumber, out var instanceNumber) || instanceNumber.Length == 0);
        Assert.Equal("19000101", output.Dataset.GetSingleValue<string>(DicomTag.ContentDate));
        Assert.Equal("19000101", output.Dataset.GetSingleValue<string>(DicomTag.StudyDate));
        Assert.Equal("ABSENT", output.Dataset.GetSingleValueOrDefault(DicomTag.AcquisitionDateTime, "ABSENT"));
        Assert.Equal("000000", output.Dataset.GetSingleValue<string>(DicomTag.StudyTime));
        Assert.Equal("20240123", output.Dataset.GetSingleValue<string>(DicomTag.SeriesDate));
        Assert.Equal("20240124", output.Dataset.GetSingleValue<string>(DicomTag.AcquisitionDate));
        Assert.Equal("000000", output.Dataset.GetSingleValue<string>(DicomTag.SeriesTime));
        Assert.Equal("000000", output.Dataset.GetSingleValue<string>(DicomTag.ContentTime));
        Assert.Equal("090Y", output.Dataset.GetSingleValue<string>(DicomTag.PatientAge));
        Assert.False(output.Dataset.Contains(DicomTag.StudyID));
        Assert.Equal("ACC-1", output.Dataset.GetSingleValue<string>(DicomTag.AccessionNumber));
        Assert.StartsWith("2.25.", output.Dataset.GetSingleValue<string>(DicomTag.StudyInstanceUID), StringComparison.Ordinal);
        Assert.StartsWith("2.25.", output.Dataset.GetSingleValue<string>(DicomTag.SeriesInstanceUID), StringComparison.Ordinal);
        Assert.StartsWith("2.25.", output.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID), StringComparison.Ordinal);
        Assert.Equal(["ORIGINAL", "PRIMARY"], output.Dataset.GetValues<string>(DicomTag.ImageType));
        Assert.Equal(SyntheticPhiDatasetFactory.SafeSopClassUid, output.Dataset.GetSingleValue<string>(DicomTag.SOPClassUID));
        Assert.Equal("IMAGINGFLOW", output.FileMetaInfo.SourceApplicationEntityTitle);
        Assert.Equal(output.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID), output.FileMetaInfo.MediaStorageSOPInstanceUID.UID);
        Assert.Equal(DicomTransferSyntax.ExplicitVRLittleEndian.UID.UID, output.FileMetaInfo.TransferSyntax.UID.UID);
        var result = await pipeline.ExecuteAsync(
            new DeidentificationPipelineRequest(sourcePath, Path.Combine(directory.Path, "second.dcm"), Guid.NewGuid(), profile, MappingEncryption.GenerateKey()),
            CancellationToken.None);
        Assert.Equal(DicomTransferSyntax.ExplicitVRLittleEndian.UID.UID, result.TransferSyntaxUid);

        var lockedOutputPath = Path.Combine(directory.Path, "is-directory");
        Directory.CreateDirectory(lockedOutputPath);
        var ioError = await Assert.ThrowsAsync<DeidentificationException>(() => pipeline.ExecuteAsync(
            new DeidentificationPipelineRequest(sourcePath, lockedOutputPath, Guid.NewGuid(), profile, MappingEncryption.GenerateKey()),
            CancellationToken.None));
        Assert.Equal(ExportErrorCodes.IoFailed, ioError.ErrorCode);
        var missingError = await Assert.ThrowsAsync<DeidentificationException>(() => pipeline.ExecuteAsync(
            new DeidentificationPipelineRequest(Path.Combine(directory.Path, "missing.dcm"), outputPath, Guid.NewGuid(), profile, MappingEncryption.GenerateKey()),
            CancellationToken.None));
        Assert.Equal(ExportErrorCodes.SourceFileMissing, missingError.ErrorCode);
        var invalidSource = Path.Combine(directory.Path, "bad-source.dcm");
        await File.WriteAllTextAsync(invalidSource, "not-dicom");
        var invalidError = await Assert.ThrowsAsync<DeidentificationException>(() => pipeline.ExecuteAsync(
            new DeidentificationPipelineRequest(invalidSource, outputPath, Guid.NewGuid(), profile, MappingEncryption.GenerateKey()),
            CancellationToken.None));
        Assert.Equal("DEID_FILE_INVALID", invalidError.ErrorCode);
    }
}
