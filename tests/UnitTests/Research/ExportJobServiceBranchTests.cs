using System.Reflection;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Security;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Research.Deidentification;
using ImagingFlow.Gateway.Research.Export;
using ImagingFlow.Gateway.Research.Filter;
using ImagingFlow.Gateway.Research.OverridePolicy;
using ImagingFlow.Gateway.TestSupport;
using Xunit.Sdk;

namespace ImagingFlow.Gateway.UnitTests.Research;

public sealed class ExportJobServiceBranchTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);

    private static readonly string[] ConstructorDependencies =
    [
        "_queryService",
        "_queryStore",
        "_profileService",
        "_jobStore",
        "_mappingStore",
        "_keyProvider",
        "_catalog",
        "_ruleTables",
        "_pipeline",
        "_validator",
        "_overrideService",
        "_capacityProvider",
        "_reservations",
        "_phiScanner",
        "_auditWriter",
        "_options",
        "_gatewayOptions",
        "_timeProvider",
    ];

    [Fact]
    public async Task Constructor_RejectsEveryNullDependency_AndDefaultsTimeProvider()
    {
        await using var fixture = await ExportFixture.CreateAsync();
        var fields = GetServiceFields(fixture.Service);
        for (var index = 0; index < ConstructorDependencies.Length - 1; index++)
        {
            var arguments = ConstructorDependencies.Select(name => fields[name]).ToArray();
            arguments[index] = null;
            var exception = Assert.Throws<TargetInvocationException>(() =>
                Activator.CreateInstance(typeof(ExportJobService), arguments));
            Assert.IsType<ArgumentNullException>(exception.InnerException);
        }

        var withoutTime = ConstructorDependencies.Select(name => name == "_timeProvider" ? null : fields[name]).ToArray();
        var created = Activator.CreateInstance(typeof(ExportJobService), withoutTime);
        Assert.IsType<ExportJobService>(created);
    }

    [Fact]
    public async Task RunAsync_FailsClosedWhenProfileQueryKeyCatalogOrCapacityAreInvalid()
    {
        await using var fixture = await ExportFixture.CreateAsync();
        var fact = fixture.Catalog.Add("ct-branch.dcm", modality: "CT", burnedIn: "NO");

        var missingProfile = await SeedJobAsync(fixture, fact, profileId: Guid.NewGuid(), skipQuery: true);
        await fixture.Service.RunAsync(missingProfile.JobId, "exporter", CancellationToken.None);
        var profileNotFound = (await fixture.Service.GetAsync(missingProfile.JobId, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.Failed, profileNotFound.Status);
        Assert.Equal(ExportErrorCodes.ProfileNotFound, profileNotFound.ErrorCode);

        var mismatchProfile = await SeedJobAsync(fixture, fact, profileHash: "mismatch", skipQuery: true);
        await fixture.Service.RunAsync(mismatchProfile.JobId, "exporter", CancellationToken.None);
        Assert.Equal(ExportErrorCodes.ProfileInvalid, (await fixture.Service.GetAsync(mismatchProfile.JobId, CancellationToken.None))!.ErrorCode);

        var missingQuery = await SeedJobAsync(fixture, fact, queryId: Guid.NewGuid(), skipQuery: true);
        await fixture.Service.RunAsync(missingQuery.JobId, "exporter", CancellationToken.None);
        Assert.Equal(ExportErrorCodes.QueryNotFound, (await fixture.Service.GetAsync(missingQuery.JobId, CancellationToken.None))!.ErrorCode);

        var failingKeyService = CreateService(fixture, "_keyProvider", new ThrowingKeyProvider());
        var keyJob = await SeedJobAsync(fixture, fact);
        await failingKeyService.RunAsync(keyJob.JobId, "exporter", CancellationToken.None);
        var keyFailed = (await fixture.Service.GetAsync(keyJob.JobId, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.Failed, keyFailed.Status);
        Assert.Equal(MappingErrorCodes.KeyUnavailable, keyFailed.ErrorCode);

        var failingCatalogService = CreateService(fixture, "_catalog", new ThrowingCatalog());
        var catalogJob = await SeedJobAsync(fixture, fact);
        await failingCatalogService.RunAsync(catalogJob.JobId, "exporter", CancellationToken.None);
        var catalogFailed = (await fixture.Service.GetAsync(catalogJob.JobId, CancellationToken.None))!;
        Assert.Equal(ExportErrorCodes.IoFailed, catalogFailed.ErrorCode);

        var capacityJob = await SeedJobAsync(fixture, fact, reservedBytes: 10_000);
        fixture.Capacity.Snapshot = new ExportAreaCapacitySnapshot(ExportCapacityState.Critical, 100, 0);
        await fixture.Service.RunAsync(capacityJob.JobId, "exporter", CancellationToken.None);
        var paused = (await fixture.Service.GetAsync(capacityJob.JobId, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.PausedByStorageProtection, paused.Status);
        Assert.False(string.IsNullOrWhiteSpace(paused.ErrorMessage));

        fixture.Capacity.Snapshot = new ExportAreaCapacitySnapshot(ExportCapacityState.Normal, 1, 1);
        await fixture.Service.RunAsync(capacityJob.JobId, "exporter", CancellationToken.None);
        var insufficient = (await fixture.Service.GetAsync(capacityJob.JobId, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.PausedByStorageProtection, insufficient.Status);
        Assert.Equal(ExportErrorCodes.CapacityInsufficient, insufficient.ErrorCode);
    }

    [Fact]
    public async Task ManualJobs_CoverRetryMetadataFailureAndOverrideFailedBlockedItem()
    {
        await using var fixture = await ExportFixture.CreateAsync();
        var fact = fixture.Catalog.Add("ct-manual.dcm", modality: "CT", burnedIn: "NO");

        var pending = await SeedJobAsync(fixture, fact);
        var run = await fixture.Service.RunAsync(pending.JobId, "exporter", CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.Success, run.Outcome);
        var completed = (await fixture.Service.GetAsync(pending.JobId, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.Completed, completed.Status);
        Assert.Equal(1, completed.ExportedObjects);

        var failedJob = await SeedJobAsync(
            fixture,
            fact,
            itemStatus: ExportItemStatus.Failed,
            itemErrorCode: null,
            itemErrorMessage: null);
        await fixture.Service.RunAsync(failedJob.JobId, "exporter", CancellationToken.None);
        var exportedFail = (await fixture.Service.GetAsync(failedJob.JobId, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.Failed, exportedFail.Status);
        Assert.Equal("EXPORT_FAILED", exportedFail.ErrorCode);
        Assert.Equal(0, exportedFail.ExportedObjects);
        Assert.Equal(1, exportedFail.FailedObjects);

        var retryDisabled = await fixture.Service.RetryAsync(failedJob.JobId, "exporter", false, CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.InvalidState, retryDisabled.Outcome);
        var retryFallback = await fixture.Service.RetryAsync(failedJob.JobId, "exporter", true, CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.Success, retryFallback.Outcome);
        var retried = (await fixture.Service.GetAsync(failedJob.JobId, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.Completed, retried.Status);
        Assert.Equal(1, retried.ExportedObjects);

        var noRetryable = await SeedJobAsync(
            fixture,
            fact,
            jobStatus: ExportJobStatus.Failed,
            itemStatus: ExportItemStatus.Exported);
        var retryEmpty = await fixture.Service.RetryAsync(noRetryable.JobId, "exporter", true, CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.InvalidState, retryEmpty.Outcome);

        var metadataBroken = await SeedJobAsync(
            fixture,
            fact,
            itemStatus: ExportItemStatus.Exported,
            validationResult: "{}",
            outputPath: "files/exported.dcm");
        await fixture.Service.RunAsync(metadataBroken.JobId, "exporter", CancellationToken.None);
        var metadataFailed = (await fixture.Service.GetAsync(metadataBroken.JobId, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.Failed, metadataFailed.Status);
        Assert.Equal(ExportErrorCodes.IoFailed, metadataFailed.ErrorCode);
        Assert.Contains("元数据缺失", metadataFailed.ErrorMessage!, StringComparison.Ordinal);

        var invalidEnvelope = await SeedJobAsync(
            fixture,
            fact,
            itemStatus: ExportItemStatus.Exported,
            validationResult: "not-json",
            outputPath: "files/exported.dcm");
        await fixture.Service.RunAsync(invalidEnvelope.JobId, "exporter", CancellationToken.None);
        var envelopeFailed = (await fixture.Service.GetAsync(invalidEnvelope.JobId, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.Failed, envelopeFailed.Status);
        Assert.Equal(ExportErrorCodes.IoFailed, envelopeFailed.ErrorCode);

        var us = fixture.Catalog.Add("us-manual.dcm", modality: "US", burnedIn: "NO");
        var blockedFailed = await SeedJobAsync(
            fixture,
            us,
            jobStatus: ExportJobStatus.PausedByStorageProtection,
            itemStatus: ExportItemStatus.Failed,
            itemErrorCode: DeidentificationValidationErrorCodes.BurnedInBlocked,
            burnedInRisk: true);
        var approve = await fixture.Service.ApproveBurnedInOverrideAsync(blockedFailed.JobId, "admin-user", "admin", true, CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.Success, approve.Outcome);
        var overridden = (await fixture.Service.GetAsync(blockedFailed.JobId, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.Completed, overridden.Status);
        Assert.True(overridden.BurnedInOverrideApproved);

        var second = await fixture.Service.CreateAsync(new ExportCreateRequest(new ResearchFilter(), null, null), "exporter", CancellationToken.None);
        Assert.True(second.Success);
        Assert.Equal(ExportJobStatus.PartialFailed, second.Job!.Status);
        var retryBlocked = await fixture.Service.RetryAsync(second.Job.Id, "exporter", true, CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.Success, retryBlocked.Outcome);
        Assert.Equal(ExportJobStatus.PartialFailed, (await fixture.Service.GetAsync(second.Job.Id, CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task ProcessItem_HandlesNonPersistedTraversalAndInvalidDicom()
    {
        await using var fixture = await ExportFixture.CreateAsync();
        var baseFact = fixture.Catalog.Add("seed.dcm", modality: "CT", burnedIn: "NO");

        var nonPersisted = baseFact with { LocalStorageStatus = LocalStorageStatus.Deleted };
        var traversal = baseFact with { FilePath = "../escape.dcm", LocalStorageStatus = LocalStorageStatus.Persisted };
        var invalidPath = Path.Combine(fixture.DataRoot, "invalid.dcm");
        await File.WriteAllTextAsync(invalidPath, "not-a-dicom");
        var invalid = baseFact with { FilePath = "invalid.dcm", LocalStorageStatus = LocalStorageStatus.Persisted, FileExists = true };
        var cases = new[]
        {
            (Fact: nonPersisted, Expected: ExportErrorCodes.SourceObjectMissing),
            (Fact: traversal, Expected: ExportErrorCodes.SourceFileMissing),
            (Fact: invalid, Expected: "DEID_FILE_INVALID"),
        };
        foreach (var (fact, expected) in cases)
        {
            var seed = await SeedJobAsync(fixture, fact);
            var service = CreateService(fixture, "_catalog", new FixedCatalog(fact));
            await service.RunAsync(seed.JobId, "exporter", CancellationToken.None);
            var item = (await fixture.Service.ListItemsAsync(seed.JobId, CancellationToken.None)).Single();
            Assert.Equal(ExportItemStatus.Failed, item.Status);
            Assert.Equal(expected, item.ErrorCode);
        }
    }

    [Fact]
    public async Task CreateAndDeliveryQueries_CoverNameLookupInvalidRuleTableActorsAndTraversal()
    {
        await using var fixture = await ExportFixture.CreateAsync();
        var fact = fixture.Catalog.Add("ct-create.dcm", modality: "CT", burnedIn: "NO");

        var missingName = await fixture.Service.CreateAsync(
            new ExportCreateRequest(new ResearchFilter(), null, "missing-profile", null),
            "exporter",
            CancellationToken.None);
        Assert.Equal(ExportErrorCodes.ProfileNotFound, missingName.ErrorCode);

        var profileService = new DeidentificationProfileService(
            new DeidentificationProfileStore(fixture.Database),
            new RuleTableRegistry());
        await profileService.EnsureDefaultProfileAsync(CancellationToken.None);
        var byName = await fixture.Service.CreateAsync(
            new ExportCreateRequest(new ResearchFilter(), null, "default-strict-safe-harbor", null),
            " ",
            CancellationToken.None);
        Assert.True(byName.Success);
        Assert.Equal("unknown", byName.Job!.CreatedBy);

        var profileStore = new DeidentificationProfileStore(fixture.Database);
        var badRuleProfile = await profileStore.CreateVersionAsync(
            new DeidentificationProfileDraft(
                "broken-rule-profile",
                DeidentificationProfileType.StrictSafeHarbor,
                "basic",
                "{}",
                null,
                "missing-rule-table",
                "hash"),
            CancellationToken.None);
        var invalidRule = await fixture.Service.CreateAsync(
            new ExportCreateRequest(new ResearchFilter(), badRuleProfile.Id, null),
            "exporter",
            CancellationToken.None);
        Assert.Equal(ExportErrorCodes.ProfileInvalid, invalidRule.ErrorCode);

        var deliveries = await SeedJobAsync(
            fixture,
            fact,
            jobStatus: ExportJobStatus.Completed,
            itemStatus: ExportItemStatus.Exported,
            validationResult: "{\"passed\":true}",
            outputPath: "files/missing.dcm");
        await CleanupPackageDirectoryAsync(fixture, deliveries.JobId);
        Assert.Null(await fixture.Service.GetManifestAsync(deliveries.JobId, CancellationToken.None));
        Assert.Null(await fixture.Service.GetReportAsync(deliveries.JobId, CancellationToken.None));
        Assert.Null(await fixture.Service.GetPackageAsync(deliveries.JobId, CancellationToken.None));

        var paused = await SeedJobAsync(fixture, fact, jobStatus: ExportJobStatus.PausedByStorageProtection);
        Assert.Null(await fixture.Service.GetReportAsync(paused.JobId, CancellationToken.None));
        Assert.Null(await fixture.Service.GetPackageAsync(paused.JobId, CancellationToken.None));

        var traversal = await SeedJobAsync(
            fixture,
            fact,
            jobStatus: ExportJobStatus.Completed,
            destinationPath: "../outside");
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.GetManifestAsync(traversal.JobId, CancellationToken.None));
        Assert.Null(await fixture.Service.GetAsync(Guid.NewGuid(), CancellationToken.None));
    }

    private static async Task CleanupPackageDirectoryAsync(ExportFixture fixture, Guid jobId)
    {
        var directory = Path.Combine(fixture.DataRoot, "export", "jobs", jobId.ToString("D"), "package");
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        await Task.CompletedTask;
    }

    private static async Task<(Guid JobId, Guid ItemId)> SeedJobAsync(
        ExportFixture fixture,
        ResearchObjectFact fact,
        ExportJobStatus jobStatus = ExportJobStatus.Queued,
        ExportItemStatus itemStatus = ExportItemStatus.Pending,
        string? itemErrorCode = null,
        string? itemErrorMessage = null,
        string? validationResult = null,
        string? outputPath = null,
        bool burnedInRisk = false,
        string? destinationPath = null,
        Guid? profileId = null,
        Guid? queryId = null,
        string? profileHash = null,
        bool skipQuery = false,
        long reservedBytes = 0)
    {
        var profileService = new DeidentificationProfileService(
            new DeidentificationProfileStore(fixture.Database),
            new RuleTableRegistry());
        var profile = await profileService.EnsureDefaultProfileAsync(CancellationToken.None);
        var queryStore = new ResearchQueryStore(fixture.Database);
        var snapshot = new ResearchQuerySnapshot(
            queryId ?? Guid.NewGuid(),
            "manual-query",
            "{}",
            "{}",
            [fact.ObjectId],
            "{}",
            1,
            1,
            1,
            fact.SizeBytes,
            "seeder",
            BaseTime);
        if (!skipQuery)
        {
            await queryStore.SaveAsync(snapshot, CancellationToken.None);
        }

        var jobId = Guid.NewGuid();
        var job = new ExportJobRecord(
            jobId,
            snapshot.Id,
            profileId ?? profile.Id,
            profileHash ?? profile.RuleSnapshotHash,
            jobStatus,
            destinationPath ?? Path.Combine("export", "jobs", jobId.ToString("D")),
            1,
            0,
            0,
            reservedBytes,
            null,
            null,
            null,
            null,
            null,
            null,
            "seeder",
            BaseTime,
            null,
            null,
            null);
        var itemId = Guid.NewGuid();
        var item = new ExportItemRecord(
            itemId,
            jobId,
            fact.ObjectId,
            outputPath ?? (itemStatus == ExportItemStatus.Exported ? "files/exported.dcm" : ""),
            itemStatus == ExportItemStatus.Exported ? fact.SopInstanceUid : "",
            itemStatus,
            itemErrorCode,
            itemErrorMessage ?? (itemErrorCode is null ? null : "seeded"),
            validationResult,
            burnedInRisk,
            itemStatus == ExportItemStatus.Exported ? "checksum" : null);
        await fixture.JobStore.CreateJobAsync(job, [item], CancellationToken.None);
        return (jobId, itemId);
    }

    private static Dictionary<string, object?> GetServiceFields(ExportJobService service)
        => typeof(ExportJobService)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .ToDictionary(field => field.Name, field => field.GetValue(service));

    private static ExportJobService CreateService(ExportFixture fixture, string fieldName, object? replacement)
    {
        var fields = GetServiceFields(fixture.Service);
        fields[fieldName] = replacement;
        var arguments = ConstructorDependencies.Select(name => fields[name]).ToArray();
        return (ExportJobService)Activator.CreateInstance(typeof(ExportJobService), arguments)!;
    }

    private sealed class ThrowingKeyProvider : IMappingKeyProvider
    {
        public byte[] GetMappingKey() => throw new MappingKeyUnavailableException("测试密钥缺失");
    }

    private sealed class ThrowingCatalog : IResearchObjectCatalog
    {
        public Task<IReadOnlyList<ResearchObjectFact>> LoadAllAsync(CancellationToken cancellationToken)
            => throw new IOException("catalog offline");
    }

    private sealed class FixedCatalog(params ResearchObjectFact[] facts) : IResearchObjectCatalog
    {
        public Task<IReadOnlyList<ResearchObjectFact>> LoadAllAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<ResearchObjectFact>>(facts);
    }
}
