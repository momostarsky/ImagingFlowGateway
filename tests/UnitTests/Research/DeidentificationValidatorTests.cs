using FellowOakDicom;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Security;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Research.Deidentification;
using ImagingFlow.Gateway.Research.OverridePolicy;
using ImagingFlow.Gateway.TestSupport;

namespace ImagingFlow.Gateway.UnitTests.Research;

public sealed class DeidentificationValidatorTests
{
    private static readonly RuleTableRegistry Registry = new();

    [Fact]
    public async Task Validator_PassesAnonymizedFile_AndReportsStableMetadata()
    {
        using var directory = new TemporaryDirectory();
        var sourcePath = SyntheticPhiDatasetFactory.SaveDefault(Path.Combine(directory.Path, "src"));
        var source = DicomFile.Open(sourcePath, FileReadOption.ReadAll);
        var canary = CanaryBuilder.FromDataset(source.Dataset);
        var outputPath = Path.Combine(directory.Path, "out.dcm");
        await using var database = new ResearchInMemoryDatabase();
        var key = MappingEncryption.GenerateKey();
        var store = new MappingStore(database, new StaticMappingKeyProvider(key));
        var pipeline = new DeidentificationPipeline(store);
        var profile = Profile(DeidentificationProfileType.StrictSafeHarbor);
        var jobId = Guid.NewGuid();
        var jobKey = MappingEncryption.DeriveJobKey(key, jobId);
        await pipeline.ExecuteAsync(new DeidentificationPipelineRequest(sourcePath, outputPath, jobId, profile, jobKey), CancellationToken.None);

        var validator = new DeidentificationValidator(Registry, store);
        var result = await validator.ValidateAsync(
            outputPath,
            new DeidentificationValidationRequest(jobId, profile, canary),
            CancellationToken.None);
        Assert.True(result.Passed);
        Assert.False(result.Blocked);
        Assert.False(result.BurnedInRisk);
        Assert.Null(result.ErrorCode);
        Assert.Empty(result.Findings);
        Assert.Equal(DeidentificationPipeline.ComputeFileSha256(outputPath), result.Sha256);
        Assert.StartsWith("2.25.", result.AnonSopUid, StringComparison.Ordinal);
        Assert.StartsWith("2.25.", result.AnonStudyUid, StringComparison.Ordinal);
        Assert.StartsWith("2.25.", result.AnonSeriesUid, StringComparison.Ordinal);
        Assert.Equal("CT", result.Modality);
        Assert.Equal("CHEST", result.BodyPartExamined);
        Assert.Equal(string.Empty, result.ShiftedStudyDate);
        Assert.Null(validator.LicenseSnapshot);

        var invalidPath = Path.Combine(directory.Path, "invalid.dcm");
        await File.WriteAllTextAsync(invalidPath, "not-dicom");
        var invalid = await validator.ValidateAsync(invalidPath, new DeidentificationValidationRequest(jobId, profile, canary), CancellationToken.None);
        Assert.False(invalid.Passed);
        Assert.Equal(DeidentificationValidationErrorCodes.FileInvalid, invalid.ErrorCode);

        var missing = await validator.ValidateAsync(Path.Combine(directory.Path, "nope.dcm"), new DeidentificationValidationRequest(jobId, profile, canary), CancellationToken.None);
        Assert.False(missing.Passed);
        Assert.Equal(DeidentificationValidationErrorCodes.FileInvalid, missing.ErrorCode);
    }

    [Fact]
    public async Task Validator_DetectsEachFailureClass_WithStableErrorCode()
    {
        using var directory = new TemporaryDirectory();
        var sourcePath = SyntheticPhiDatasetFactory.SaveDefault(Path.Combine(directory.Path, "src"));
        var canary = CanaryBuilder.FromDataset(DicomFile.Open(sourcePath, FileReadOption.ReadAll).Dataset);
        var outputPath = Path.Combine(directory.Path, "out.dcm");
        await using var database = new ResearchInMemoryDatabase();
        var key = MappingEncryption.GenerateKey();
        var store = new MappingStore(database, new StaticMappingKeyProvider(key));
        var profile = Profile(DeidentificationProfileType.StrictSafeHarbor);
        var jobId = Guid.NewGuid();
        var jobKey = MappingEncryption.DeriveJobKey(key, jobId);
        await new DeidentificationPipeline(store).ExecuteAsync(
            new DeidentificationPipelineRequest(sourcePath, outputPath, jobId, profile, jobKey),
            CancellationToken.None);
        var validator = new DeidentificationValidator(Registry, store);

        async Task<DeidentificationValidationResult> ValidateVariantAsync(
            Action<DicomFile> mutate,
            BurnedInOverrideGrant? grant = null,
            DeidentificationValidationRequest? requestOverride = null,
            string? rawPath = null)
        {
            var variantPath = rawPath ?? Path.Combine(directory.Path, $"variant-{Guid.NewGuid():N}.dcm");
            if (rawPath is null)
            {
                var file = DicomFile.Open(outputPath, FileReadOption.ReadAll);
                mutate(file);
                file.Save(variantPath);
            }

            return await validator.ValidateAsync(
                variantPath,
                requestOverride ?? new DeidentificationValidationRequest(jobId, profile, canary, grant),
                CancellationToken.None);
        }

        var missingDeclaration = await ValidateVariantAsync(file => file.Dataset.AddOrUpdate(new DicomTag(0x0012, 0x0062), "NO"));
        Assert.Equal(DeidentificationValidationErrorCodes.MissingDeclaration, missingDeclaration.ErrorCode);

        var wrongMethod = await ValidateVariantAsync(file => file.Dataset.AddOrUpdate(new DicomTag(0x0012, 0x0063), "otherprofile v9 (Custom)"));
        Assert.Equal(DeidentificationValidationErrorCodes.MissingDeclaration, wrongMethod.ErrorCode);

        var residual = await ValidateVariantAsync(file => file.Dataset.AddOrUpdate(DicomTag.PatientName, "RESIDUAL^NAME"));
        Assert.Equal(DeidentificationValidationErrorCodes.ResidualTag, residual.ErrorCode);

        var privateResidual = await ValidateVariantAsync(file => file.Dataset.Add(new DicomLongString(new DicomTag(0x0011, 0x1001), "PRIVATE-LEFT")));
        Assert.Equal(DeidentificationValidationErrorCodes.ResidualTag, privateResidual.ErrorCode);

        var sourceAeResidual = await ValidateVariantAsync(file => file.FileMetaInfo.SourceApplicationEntityTitle = "ORIGINAL_AE");
        Assert.Equal(DeidentificationValidationErrorCodes.ResidualTag, sourceAeResidual.ErrorCode);

        var fileMetaPrivate = await ValidateVariantAsync(file => file.FileMetaInfo.Add(DicomTag.PrivateInformation, new byte[] { 1 }));
        Assert.Equal(DeidentificationValidationErrorCodes.ResidualTag, fileMetaPrivate.ErrorCode);

        var canaryHit = await ValidateVariantAsync(file => file.Dataset.AddOrUpdate(DicomTag.StudyDescription, "leaked DO NOT john value"));
        Assert.Equal(DeidentificationValidationErrorCodes.CanaryHit, canaryHit.ErrorCode);

        var originalUidHit = await ValidateVariantAsync(file =>
        {
            var outer = file.Dataset.GetSequence(DicomTag.ReferencedStudySequence).Items[0];
            outer.AddOrUpdate(DicomTag.ReferencedSOPInstanceUID, SyntheticPhiDatasetFactory.OriginalReferencedSopUid);
        });
        Assert.Contains(DeidentificationValidationErrorCodes.CanaryHit, originalUidHit.Findings);
        Assert.Contains(DeidentificationValidationErrorCodes.InvalidUid, originalUidHit.Findings);

        var invalidUid = await ValidateVariantAsync(file =>
        {
            var sequence = new DicomDataset
            {
                { DicomTag.ReferencedSOPClassUID, SyntheticPhiDatasetFactory.SafeSopClassUid },
                { DicomTag.ReferencedSOPInstanceUID, "1.3.6.1.4.1.99999.1.2.3" },
            };
            file.Dataset.Add(new DicomSequence(DicomTag.ReferencedPerformedProcedureStepSequence, sequence));
        });
        Assert.Equal(DeidentificationValidationErrorCodes.InvalidUid, invalidUid.ErrorCode);

        var corruptedPath = Path.Combine(directory.Path, "corrupt.dcm");
        await File.WriteAllTextAsync(corruptedPath, "corrupt");
        var fileInvalid = await ValidateVariantAsync(_ => { }, rawPath: corruptedPath);
        Assert.Equal(DeidentificationValidationErrorCodes.FileInvalid, fileInvalid.ErrorCode);


    }

    [Fact]
    public async Task Validator_BlocksBurnedInRisk_UnlessExplicitMatchingGrantPresent()
    {
        using var directory = new TemporaryDirectory();
        await using var database = new ResearchInMemoryDatabase();
        var key = MappingEncryption.GenerateKey();
        var store = new MappingStore(database, new StaticMappingKeyProvider(key));
        var profile = Profile(DeidentificationProfileType.StrictSafeHarbor);
        var validator = new DeidentificationValidator(Registry, store);

        foreach (var (modality, burnedIn, expected) in new[]
                 {
                     ("CT", "YES", true),
                     ("CT", "NO", false),
                     ("US", "NO", true),
                     ("SC", "NO", true),
                     ("ES", "NO", true),
                     ("MR", "NO", false),
                 })
        {
            var sourcePath = SyntheticPhiDatasetFactory.SaveDefault(Path.Combine(directory.Path, $"{modality}-{burnedIn}"), modality: modality, burnedInAnnotation: burnedIn);
            var policyDecision = BurnedInAnnotationPolicy.Evaluate(DicomFile.Open(sourcePath, FileReadOption.ReadAll).Dataset);
            Assert.Equal(expected, policyDecision.IsHighRisk);
            if (expected)
            {
                Assert.Equal(BurnedInAnnotationPolicy.HighRiskCode, policyDecision.RiskCode);
            }

            Assert.Equal(expected, BurnedInAnnotationPolicy.Evaluate(modality, burnedIn).IsHighRisk);
            Assert.Equal(expected, BurnedInAnnotationPolicy.Evaluate(modality.ToLowerInvariant(), burnedIn.ToLowerInvariant()).IsHighRisk);
        }

        var jobId = Guid.NewGuid();
        var jobKey = MappingEncryption.DeriveJobKey(key, jobId);
        var riskySource = SyntheticPhiDatasetFactory.SaveDefault(Path.Combine(directory.Path, "us-src"), modality: "US");
        var risquéOutput = Path.Combine(directory.Path, "us-out.dcm");
        var canary = CanaryBuilder.FromDataset(DicomFile.Open(riskySource, FileReadOption.ReadAll).Dataset);
        await new DeidentificationPipeline(store).ExecuteAsync(
            new DeidentificationPipelineRequest(riskySource, risquéOutput, jobId, profile, jobKey),
            CancellationToken.None);
        var request = new DeidentificationValidationRequest(jobId, profile, canary);
        var blocked = await validator.ValidateAsync(risquéOutput, request, CancellationToken.None);
        Assert.False(blocked.Passed);
        Assert.True(blocked.Blocked);
        Assert.True(blocked.BurnedInRisk);
        Assert.Equal(DeidentificationValidationErrorCodes.BurnedInBlocked, blocked.ErrorCode);

        var wrongGrant = await validator.ValidateAsync(
            risquéOutput,
            request with { BurnedInOverride = new BurnedInOverrideGrant(Guid.NewGuid(), "admin", "admin", DateTimeOffset.UtcNow) },
            CancellationToken.None);
        Assert.False(wrongGrant.Passed);
        Assert.Equal(DeidentificationValidationErrorCodes.BurnedInBlocked, wrongGrant.ErrorCode);

        var grant = new BurnedInOverrideGrant(jobId, "admin", "admin", DateTimeOffset.UtcNow);
        var allowed = await validator.ValidateAsync(risquéOutput, request with { BurnedInOverride = grant }, CancellationToken.None);
        Assert.True(allowed.Passed);
        Assert.True(allowed.BurnedInRisk);
        Assert.Null(allowed.ErrorCode);

        Assert.True(BurnedInOverrideGrant.TryParse(grant.ToJson(), jobId) is not null);
        Assert.Null(BurnedInOverrideGrant.TryParse(grant.ToJson(), Guid.NewGuid()));
        Assert.Null(BurnedInOverrideGrant.TryParse("bad", jobId));
        Assert.Null(BurnedInOverrideGrant.TryParse(new BurnedInOverrideGrant(jobId, "", "admin", DateTimeOffset.UtcNow).ToJson(), jobId));
        Assert.True(BurnedInAnnotationOverrideService.IsAuthorizedRole("ADMIN"));
        Assert.True(BurnedInAnnotationOverrideService.IsAuthorizedRole("operator"));
        Assert.False(BurnedInAnnotationOverrideService.IsAuthorizedRole("readonly"));
    }


    [Fact]
    public async Task Validator_RemainsFailClosed_WhenLicenseIsExpiredOrInvalid()
    {
        using var directory = new TemporaryDirectory();
        var sourcePath = SyntheticPhiDatasetFactory.SaveDefault(Path.Combine(directory.Path, "src"));
        var canary = CanaryBuilder.FromDataset(DicomFile.Open(sourcePath, FileReadOption.ReadAll).Dataset);
        var outputPath = Path.Combine(directory.Path, "out.dcm");
        await using var database = new ResearchInMemoryDatabase();
        var key = MappingEncryption.GenerateKey();
        var store = new MappingStore(database, new StaticMappingKeyProvider(key));
        var profile = Profile(DeidentificationProfileType.StrictSafeHarbor);
        var jobId = Guid.NewGuid();
        var jobKey = MappingEncryption.DeriveJobKey(key, jobId);
        await new DeidentificationPipeline(store).ExecuteAsync(
            new DeidentificationPipelineRequest(sourcePath, outputPath, jobId, profile, jobKey),
            CancellationToken.None);

        var expired = new StaticLicenseService(new LicenseSnapshot(
            LicenseState.Expired,
            false,
            DateTimeOffset.UtcNow.AddYears(-2),
            DateTimeOffset.UtcNow.AddDays(-1),
            null,
            [],
            LicenseReasonCodes.Expired));
        var expiredValidator = new DeidentificationValidator(Registry, store, expired);
        Assert.Equal(LicenseState.Expired, expiredValidator.LicenseSnapshot!.State);
        var passed = await expiredValidator.ValidateAsync(outputPath, new DeidentificationValidationRequest(jobId, profile, canary), CancellationToken.None);
        Assert.True(passed.Passed);
        Assert.False(passed.Blocked);

        var residualPath = Path.Combine(directory.Path, "residual.dcm");
        var residual = DicomFile.Open(outputPath, FileReadOption.ReadAll);
        residual.Dataset.AddOrUpdate(DicomTag.PatientName, "LEAK^NAME");
        residual.Save(residualPath);
        var invalid = new StaticLicenseService(new LicenseSnapshot(
            LicenseState.Invalid,
            false,
            null,
            null,
            null,
            [],
            "LICENSE_INVALID_TEST"));
        var invalidValidator = new DeidentificationValidator(Registry, store, invalid);
        var rejected = await invalidValidator.ValidateAsync(residualPath, new DeidentificationValidationRequest(jobId, profile, canary), CancellationToken.None);
        Assert.False(rejected.Passed);
        Assert.Equal(DeidentificationValidationErrorCodes.ResidualTag, rejected.ErrorCode);
    }

    private sealed class StaticLicenseService(LicenseSnapshot snapshot) : ILicenseService
    {
        public LicenseSnapshot GetSnapshot() => snapshot;
    }

    private static ResolvedDeidentificationProfile Profile(DeidentificationProfileType type)
    {
        var definition = new DeidentificationProfileDefinition(
            Guid.NewGuid(),
            "validator-test",
            type,
            "BasicApplicationLevelConfidentialityProfile",
            "{}",
            null,
            RuleTableVersions.Ps315AnnexE,
            Registry.GetSnapshotHash(RuleTableVersions.Ps315AnnexE),
            1,
            DateTimeOffset.UtcNow);
        return DeidentificationProfileResolver.Resolve(definition, Registry);
    }
}
