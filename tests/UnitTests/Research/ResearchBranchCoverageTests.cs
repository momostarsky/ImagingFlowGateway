using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Security;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Research.Deidentification;
using ImagingFlow.Gateway.Research.Export;
using ImagingFlow.Gateway.Research.Filter;
using ImagingFlow.Gateway.Research.OverridePolicy;

namespace ImagingFlow.Gateway.UnitTests.Research;

public sealed class ResearchBranchCoverageTests
{
    [Fact]
    public async Task Constructors_RejectNullDependenciesAndAllowDefaultTimeProvider()
    {
        await using var fixture = await ExportFixture.CreateAsync();
        var mappingStore = new MappingStore(fixture.Database, new StaticMappingKeyProvider(MappingEncryption.GenerateKey()));

        Assert.Throws<ArgumentNullException>(() => new DeidentificationValidator(null!, mappingStore));
        Assert.Throws<ArgumentNullException>(() => new DeidentificationValidator(new RuleTableRegistry(), null!));
        Assert.Throws<ArgumentNullException>(() => new DeidentificationPipeline(null!));
        Assert.Throws<ArgumentNullException>(() => new UidRemapper(null!, Guid.NewGuid()));

        Assert.Throws<ArgumentNullException>(() => new BurnedInAnnotationOverrideService(null!, fixture.Options, fixture.Audit));
        Assert.Throws<ArgumentNullException>(() => new BurnedInAnnotationOverrideService(fixture.JobStore, null!, fixture.Audit));
        Assert.Throws<ArgumentNullException>(() => new BurnedInAnnotationOverrideService(fixture.JobStore, fixture.Options, null!));
        var overrideWithDefaultTime = new BurnedInAnnotationOverrideService(fixture.JobStore, fixture.Options, fixture.Audit);
        Assert.NotNull(overrideWithDefaultTime);

        Assert.Throws<ArgumentNullException>(() => new MappingAccessService(null!, fixture.Audit, fixture.Options));
        Assert.Throws<ArgumentNullException>(() => new MappingAccessService(mappingStore, null!, fixture.Options));
        Assert.Throws<ArgumentNullException>(() => new MappingAccessService(mappingStore, fixture.Audit, null!));
        var accessWithDefaultTime = new MappingAccessService(mappingStore, fixture.Audit, fixture.Options);
        Assert.False(accessWithDefaultTime.CanAccessMappings(["exporter"]));
        Assert.True(accessWithDefaultTime.CanAccessMappings(["admin"]));

        Assert.Throws<ArgumentNullException>(() => new ExportCleanupService(null!, fixture.Downloads, fixture.Audit, fixture.GatewayOptions, fixture.Options));
        Assert.Throws<ArgumentNullException>(() => new ExportCleanupService(fixture.JobStore, null!, fixture.Audit, fixture.GatewayOptions, fixture.Options));
        Assert.Throws<ArgumentNullException>(() => new ExportCleanupService(fixture.JobStore, fixture.Downloads, null!, fixture.GatewayOptions, fixture.Options));
        Assert.Throws<ArgumentNullException>(() => new ExportCleanupService(fixture.JobStore, fixture.Downloads, fixture.Audit, null!, fixture.Options));
        Assert.Throws<ArgumentNullException>(() => new ExportCleanupService(fixture.JobStore, fixture.Downloads, fixture.Audit, fixture.GatewayOptions, null!));
        var cleanupWithDefaultTime = new ExportCleanupService(fixture.JobStore, fixture.Downloads, fixture.Audit, fixture.GatewayOptions, fixture.Options);
        Assert.NotNull(cleanupWithDefaultTime);

        var queryService = new ResearchQueryService(fixture.Catalog, new FakeQueryStore(), fixture.Options);
        Assert.NotNull(queryService);
    }

    [Fact]
    public void DateShiftService_CoversEmptyInvalidOverflowAndFixedOffsetBranches()
    {
        var key = MappingEncryption.GenerateKey();
        var service = new DateShiftService();
        Assert.Throws<ArgumentNullException>(() => service.ComputeShiftDays(null!, "patient"));
        Assert.NotEqual(0, service.ComputeShiftDays(key, " "));
        Assert.NotEqual(0, service.ComputeShiftDays(key, "patient-1"));
        Assert.Equal(7, new DateShiftService(7).ComputeShiftDays(key, "patient-1"));

        Assert.Equal(string.Empty, DateShiftService.ShiftDa("", 5));
        Assert.Equal("20240102", DateShiftService.ShiftDa("20240101", 1));
        Assert.Equal("19000101", DateShiftService.ShiftDa("not-a-date", 1));
        Assert.Equal("19000101", DateShiftService.ShiftDa("99991231", 1));

        Assert.Equal(string.Empty, DateShiftService.ShiftDt("", 5));
        Assert.Equal("19000101000000", DateShiftService.ShiftDt("202401", 5));
        Assert.Equal("19000101000000", DateShiftService.ShiftDt("invalid-xx", 5));
        Assert.Equal("19000101000000", DateShiftService.ShiftDt("99991231", 1));
        Assert.Equal("20240116120000", DateShiftService.ShiftDt("20240115120000", 1));
        Assert.Null(DateShiftService.ShiftDt(null!, 1));

        Assert.Equal(string.Empty, DateShiftService.ZeroDa(null));
        Assert.Equal(" ", DateShiftService.ZeroDa(" "));
        Assert.Equal("19000101", DateShiftService.ZeroDa("20240101"));
        Assert.Equal(string.Empty, DateShiftService.ZeroDt(null));
        Assert.Equal("19000101000000", DateShiftService.ZeroDt("20240101000000"));
        Assert.Equal(string.Empty, DateShiftService.ZeroTm(""));
        Assert.Equal("000000", DateShiftService.ZeroTm("120000"));
    }

    [Fact]
    public void FilterValidator_CoversReversedRangesAndNullCollections()
    {
        var reversed = new ResearchFilter
        {
            StudyDateFrom = new DateOnly(2024, 2, 2),
            StudyDateTo = new DateOnly(2024, 2, 1),
            SeriesDateFrom = new DateOnly(2024, 2, 2),
            SeriesDateTo = new DateOnly(2024, 2, 1),
            ReceivedFrom = new DateTimeOffset(2024, 2, 2, 0, 0, 0, TimeSpan.Zero),
            ReceivedTo = new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero),
        };
        var rangeErrors = ResearchFilterValidator.Validate(reversed, out var none);
        Assert.Equal(3, rangeErrors.Count);
        Assert.Null(none);

        var nullCollections = new ResearchFilter
        {
            Modalities = null!,
            SopClassUids = null!,
            BodyPartsExamined = null!,
            SourceAeTitles = null!,
            StudyUids = null!,
            SeriesUids = null!,
            SopInstanceUids = null!,
            RoutingStatuses = null!,
            LocalStorageStatuses = null!,
            ArchiveStatuses = null!,
        };
        var errors = ResearchFilterValidator.Validate(nullCollections, out var normalized);
        Assert.Empty(errors);
        Assert.NotNull(normalized);
        Assert.Empty(normalized!.Modalities);
        Assert.Empty(normalized.RoutingStatuses);
        Assert.Empty(normalized.LocalStorageStatuses);
        Assert.Empty(normalized.ArchiveStatuses);
    }

    [Fact]
    public async Task QueryService_CoversDateBoundsAndMissingSeriesDate()
    {
        var withSeries = new ResearchObjectFact(
            Guid.NewGuid(),
            "1.2.3.1",
            "1.2.840.10008.5.1.4.1.1.7",
            "1.2.3.10",
            "1.2.3.100",
            "CT",
            "CHEST",
            new DateOnly(2024, 1, 10),
            new DateOnly(2024, 1, 10),
            "AE",
            new DateTimeOffset(2024, 1, 15, 0, 0, 0, TimeSpan.Zero),
            RoutingStatus.Routed,
            LocalStorageStatus.Persisted,
            ArchiveStatus.NotArchived,
            100,
            "sha-1",
            true,
            "a.dcm");
        var withoutSeries = withSeries with
        {
            ObjectId = Guid.NewGuid(),
            SeriesUid = "1.2.3.101",
            StudyUid = "1.2.3.11",
            SeriesDate = null,
        };
        var service = new ResearchQueryService(
            new FakeCatalog([withSeries, withoutSeries]),
            new FakeQueryStore(),
            new ResearchOptions());

        var pastStart = await service.PreviewAsync(new ResearchFilter { StudyDateFrom = new DateOnly(2024, 1, 11) }, CancellationToken.None);
        Assert.Equal(0, pastStart.ObjectCount);
        Assert.Equal(0, pastStart.Exclusions.Missing);

        var futureEnd = await service.PreviewAsync(new ResearchFilter { StudyDateTo = new DateOnly(2024, 1, 9) }, CancellationToken.None);
        Assert.Equal(0, futureEnd.ObjectCount);

        var seriesStart = await service.PreviewAsync(new ResearchFilter { SeriesDateFrom = new DateOnly(2024, 1, 11) }, CancellationToken.None);
        Assert.Equal(0, seriesStart.ObjectCount);
        Assert.Equal(0, seriesStart.Exclusions.Missing);

        var seriesEnd = await service.PreviewAsync(new ResearchFilter { SeriesDateTo = new DateOnly(2024, 1, 9) }, CancellationToken.None);
        Assert.Equal(0, seriesEnd.ObjectCount);

        var receivedStart = await service.PreviewAsync(
            new ResearchFilter { ReceivedFrom = withSeries.ReceivedAt.AddDays(1) },
            CancellationToken.None);
        Assert.Equal(0, receivedStart.ObjectCount);

        var receivedEnd = await service.PreviewAsync(
            new ResearchFilter { ReceivedTo = withSeries.ReceivedAt.AddDays(-1) },
            CancellationToken.None);
        Assert.Equal(0, receivedEnd.ObjectCount);

        var passing = await service.PreviewAsync(
            new ResearchFilter
            {
                StudyDateFrom = new DateOnly(2024, 1, 10),
                StudyDateTo = new DateOnly(2024, 1, 10),
                SeriesDateFrom = new DateOnly(2024, 1, 10),
                SeriesDateTo = new DateOnly(2024, 1, 10),
                ReceivedFrom = withSeries.ReceivedAt,
                ReceivedTo = withSeries.ReceivedAt,
            },
            CancellationToken.None);
        Assert.Equal(1, passing.ObjectCount);
        Assert.Equal(0, passing.Exclusions.Missing);
    }

    [Fact]
    public async Task CleanupAndOverride_UsesFailClosedBranchesForInvalidPathsAndDisabledOverride()
    {
        await using var fixture = await ExportFixture.CreateAsync();
        var disabledOptions = new ResearchOptions { ExportCleanupEnabled = true, BurnedInOverrideEnabled = false };
        var disabledOverride = new BurnedInAnnotationOverrideService(fixture.JobStore, disabledOptions, fixture.Audit);
        var denied = await disabledOverride.ApproveAsync(Guid.NewGuid(), "admin", "admin", true, CancellationToken.None);
        Assert.False(denied.Success);
        Assert.Equal(ExportErrorCodes.BurnedInOverrideNotAllowed, denied.ErrorCode);

        var mappingStore = new MappingStore(fixture.Database, new StaticMappingKeyProvider(MappingEncryption.GenerateKey()));
        var remapper = new UidRemapper(mappingStore, Guid.NewGuid());
        Assert.Equal(" ", await remapper.RemapAsync(" ", DeidentEntityType.Study, CancellationToken.None));
        Assert.Equal("1.2.840.10008.1.2.1", await remapper.RemapAsync("1.2.840.10008.1.2.1", DeidentEntityType.Sop, CancellationToken.None));
        Assert.StartsWith("2.25.", await remapper.RemapAsync("1.9.9.9", DeidentEntityType.Study, CancellationToken.None), StringComparison.Ordinal);
        Assert.StartsWith("2.25.", await remapper.RemapAsync("1.9.9.9", DeidentEntityType.Study, CancellationToken.None), StringComparison.Ordinal);
        Assert.False(UidRemapper.IsValidUid(""));
        Assert.False(UidRemapper.IsValidUid(new string('1', 65)));
        Assert.False(UidRemapper.IsValidUid("not-a-uid"));

        var now = new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);
        var destinations = new[] { "", "/absolute/outside", "other/dir", "export/jobs/no-such-job" };
        foreach (var destination in destinations)
        {
            var job = new ExportJobRecord(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                "hash",
                ExportJobStatus.Failed,
                destination,
                0,
                0,
                0,
                0,
                null,
                null,
                null,
                now.AddDays(-60),
                null,
                null,
                "seeder",
                now.AddDays(-61),
                "OLD",
                "old failure",
                null);
            await fixture.JobStore.CreateJobAsync(job, [], CancellationToken.None);
        }

        var cleanup = new ExportCleanupService(
            fixture.JobStore,
            fixture.Downloads,
            fixture.Audit,
            fixture.GatewayOptions,
            new ResearchOptions { ExportCleanupEnabled = true, ExportCleanupRetentionDays = 30 });
        var result = await cleanup.RunAsync(now.AddDays(30), CancellationToken.None);
        Assert.Equal(4, result.ScannedJobs);
        Assert.Equal(3, result.SkippedJobs);
        Assert.Equal(1, result.CleanedJobs);
        Assert.True(result.SkippedJobs >= 3);
        Assert.True(result.CleanedJobs >= 1);
    }
}
