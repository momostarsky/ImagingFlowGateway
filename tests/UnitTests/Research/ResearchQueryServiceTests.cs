using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Diagnostics;
using ImagingFlow.Gateway.Research.Filter;
using ImagingFlow.Gateway.TestSupport;

namespace ImagingFlow.Gateway.UnitTests.Research;

public sealed class ResearchQueryServiceTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FilterValidator_RejectsInvalidRangesListsAndUids_AndNormalizesDuplicates()
    {
        var invalid = new ResearchFilter
        {
            StudyDateFrom = new DateOnly(2024, 2, 1),
            StudyDateTo = new DateOnly(2024, 1, 1),
            ReceivedFrom = BaseTime,
            ReceivedTo = BaseTime.AddHours(-1),
            Modalities = [" ", "CT"],
            StudyUids = ["not-a-uid"],
            SopInstanceUids = [new string('1', 65)],
            RoutingStatuses = [RoutingStatus.Routed, RoutingStatus.Routed],
        };
        var errors = ResearchFilterValidator.Validate(invalid, out var normalized);
        Assert.Null(normalized);
        Assert.Contains(errors, error => error.Contains("studyDateFrom", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("receivedFrom", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("modalities", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("studyUids", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("sopInstanceUids", StringComparison.Ordinal));

        var valid = new ResearchFilter
        {
            Modalities = ["CT", " ct ", "MR"],
            SopClassUids = ["1.2.840.10008.5.1.4.1.1.2"],
            RoutingStatuses = [RoutingStatus.Routed, RoutingStatus.Routed],
            LocalStorageStatuses = [LocalStorageStatus.Persisted],
            ArchiveStatuses = [ArchiveStatus.Archived],
            BodyPartsExamined = ["CHEST"],
            SourceAeTitles = ["MOD_AE"],
        };
        Assert.Empty(ResearchFilterValidator.Validate(valid, out var normalizedFilter));
        Assert.NotNull(normalizedFilter);
        Assert.Equal(["CT", "MR"], normalizedFilter!.Modalities!);
        Assert.Single(normalizedFilter.RoutingStatuses!);
        Assert.Equal(["1.2.840.10008.5.1.4.1.1.2"], normalizedFilter.SopClassUids);

        var json = ResearchFilterJson.Serialize(normalizedFilter);
        var roundTrip = ResearchFilterJson.Deserialize(json);
        Assert.Equal(normalizedFilter.Modalities, roundTrip!.Modalities);
        Assert.Equal(normalizedFilter.RoutingStatuses, roundTrip!.RoutingStatuses);
        Assert.Equal(normalizedFilter.ArchiveStatuses, roundTrip!.ArchiveStatuses);
    }

    [Fact]
    public async Task Preview_AppliesMetadataFiltersExclusionPriorityAndCounts()
    {
        var facts = new List<ResearchObjectFact>
        {
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 1, 15), 100, LocalStorageStatus.Persisted, true, ArchiveStatus.NotArchived, RoutingStatus.Routed),
            Fact(Guid.NewGuid(), "MR", "BRAIN", new DateOnly(2024, 1, 16), 200, LocalStorageStatus.Persisted, true, ArchiveStatus.Archived, RoutingStatus.Routed),
            Fact(Guid.NewGuid(), "CT", "CHEST", null, 300, LocalStorageStatus.Persisted, true, ArchiveStatus.NotArchived, RoutingStatus.Routed),
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 2, 1), 400, LocalStorageStatus.Quarantined, true, null, RoutingStatus.Routed),
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 2, 1), 500, LocalStorageStatus.Persisted, false, null, RoutingStatus.Routed),
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 2, 1), 600, LocalStorageStatus.Persisted, true, null, RoutingStatus.Routed),
        };
        var catalog = new FakeCatalog(facts);
        var store = new FakeQueryStore();
        var service = new ResearchQueryService(catalog, store, new ResearchOptions(), new FixedTimeProvider(BaseTime));

        var filter = new ResearchFilter
        {
            Modalities = ["ct"],
            BodyPartsExamined = ["chest"],
            SourceAeTitles = ["mod_ae"],
            RoutingStatuses = [RoutingStatus.Routed],
        };
        var preview = await service.PreviewAsync(filter, CancellationToken.None);
        Assert.True(preview.Success);
        Assert.Equal(3, preview.ObjectCount);
        Assert.Equal(3, preview.StudyCount);
        Assert.Equal(3, preview.SeriesCount);
        Assert.Equal(1000, preview.EstimatedBytes);
        Assert.Equal(1, preview.Exclusions.Quarantined);
        Assert.Equal(0, preview.Exclusions.Missing);
        Assert.Equal(0, preview.Exclusions.NonPersisted);
        Assert.Equal(1, preview.Exclusions.FileMissing);
        Assert.Single(preview.Warnings);

        var dateFiltered = await service.PreviewAsync(new ResearchFilter { StudyDateFrom = new DateOnly(2024, 1, 16) }, CancellationToken.None);
        Assert.True(dateFiltered.Success);
        Assert.Equal(2, dateFiltered.ObjectCount);
        Assert.Equal(800, dateFiltered.EstimatedBytes);

        var invalid = await service.PreviewAsync(new ResearchFilter { StudyDateFrom = new DateOnly(2024, 2, 1), StudyDateTo = new DateOnly(2024, 1, 1) }, CancellationToken.None);
        Assert.False(invalid.Success);
        Assert.Equal(ResearchErrorCodes.FilterInvalid, invalid.ErrorCode);

        var excludedOnly = await service.PreviewAsync(new ResearchFilter { Modalities = ["MR"], StudyDateFrom = new DateOnly(2024, 1, 1) }, CancellationToken.None);
        Assert.True(excludedOnly.Success);
        Assert.Equal(1, excludedOnly.ObjectCount);
    }

    [Theory]
    [InlineData(1, 0, ResearchErrorCodes.LimitObjectsExceeded)]
    [InlineData(1000, 100, ResearchErrorCodes.LimitBytesExceeded)]
    public async Task Preview_AndFreeze_EnforceObjectAndByteLimits(int maxObjects, long maxBytes, string expectedCode)
    {
        var facts = new List<ResearchObjectFact>
        {
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 1, 15), 60, LocalStorageStatus.Persisted, true, null, RoutingStatus.Routed),
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 1, 15), 60, LocalStorageStatus.Persisted, true, null, RoutingStatus.Routed),
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 1, 15), 60, LocalStorageStatus.Persisted, true, null, RoutingStatus.Routed),
        };
        var options = new ResearchOptions { MaxQueryObjects = maxObjects, MaxQueryBytes = maxBytes };
        var service = new ResearchQueryService(new FakeCatalog(facts), new FakeQueryStore(), options, new FixedTimeProvider(BaseTime));

        var preview = await service.PreviewAsync(new ResearchFilter(), CancellationToken.None);
        Assert.False(preview.Success);
        Assert.Equal(expectedCode, preview.ErrorCode);

        var frozen = await service.FreezeAsync(new ResearchFilter(), "q", "admin", CancellationToken.None);
        Assert.False(frozen.Success);
        Assert.Equal(expectedCode, frozen.ErrorCode);
    }

    [Fact]
    public async Task Freeze_PersistsSnapshotWithExclusions_AndRejectsEmptySet()
    {
        var facts = new List<ResearchObjectFact>
        {
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 1, 15), 150, LocalStorageStatus.Persisted, true, null, RoutingStatus.Routed),
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 1, 15), 150, LocalStorageStatus.Persisted, false, null, RoutingStatus.Routed),
        };
        var store = new FakeQueryStore();
        var service = new ResearchQueryService(new FakeCatalog(facts), store, new ResearchOptions(), new FixedTimeProvider(BaseTime));

        var empty = await service.FreezeAsync(new ResearchFilter { Modalities = ["MR"] }, "empty", "admin", CancellationToken.None);
        Assert.False(empty.Success);
        Assert.Equal(ResearchErrorCodes.QueryEmpty, empty.ErrorCode);

        var frozen = await service.FreezeAsync(new ResearchFilter(), " chest cohort ", "admin", CancellationToken.None);
        Assert.True(frozen.Success);
        Assert.NotNull(frozen.Snapshot);
        Assert.Equal("chest cohort", frozen.Snapshot!.Name);
        Assert.Single(frozen.Snapshot.MatchedObjectIds);
        Assert.Equal(1, frozen.Snapshot.MatchedStudyCount);
        Assert.Equal(1, frozen.Snapshot.MatchedObjectCount);
        Assert.Equal(150, frozen.Snapshot.EstimatedBytes);
        Assert.Contains("fileMissing", frozen.Snapshot.ExcludedReasons, StringComparison.Ordinal);
        Assert.Single(store.Snapshots);
        Assert.Equal(BaseTime, store.Snapshots[0].CreatedAt);

        var nullFilter = await service.PreviewAsync(null!, CancellationToken.None);
        Assert.False(nullFilter.Success);
    }

    [Fact]
    public void FilterValidator_CoversEveryFieldBoundaryAndJsonErrors()
    {
        Assert.Single(ResearchFilterValidator.Validate(null, out _));
        var invalid = new ResearchFilter
        {
            SeriesDateFrom = new DateOnly(2024, 3, 1),
            SeriesDateTo = new DateOnly(2024, 2, 1),
            Modalities = [null!, new string('M', 17)],
            SopClassUids = ["bad"],
            BodyPartsExamined = [new string('B', 65)],
            SourceAeTitles = [new string('A', 17)],
            StudyUids = ["bad"],
            SeriesUids = ["bad"],
            SopInstanceUids = [""],
        };
        var errors = ResearchFilterValidator.Validate(invalid, out var normalized);
        Assert.Null(normalized);
        Assert.Contains(errors, error => error.Contains("seriesDateFrom", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("modalities must not contain empty", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("modalities contains", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("sopClassUids contains an invalid UID", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("bodyPartsExamined contains", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("sourceAeTitles contains", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("studyUids contains an invalid UID", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("seriesUids contains an invalid UID", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("sopInstanceUids must not contain empty", StringComparison.Ordinal));
        Assert.True(ResearchFilterValidator.IsValidUid("1.2.3"));
        Assert.False(ResearchFilterValidator.IsValidUid(""));
        Assert.False(ResearchFilterValidator.IsValidUid("1..2"));

        var minimal = new ResearchFilter();
        Assert.Empty(ResearchFilterValidator.Validate(minimal, out var minimalNormalized));
        Assert.Equal([], minimalNormalized!.Modalities);
        Assert.Equal([], minimalNormalized.RoutingStatuses);
        Assert.Equal([], minimalNormalized.LocalStorageStatuses);
        Assert.Equal([], minimalNormalized.ArchiveStatuses);

        var json = ResearchFilterJson.Serialize(minimalNormalized);
        Assert.Equal(minimalNormalized.StudyUids, ResearchFilterJson.Deserialize(json)!.StudyUids);
        Assert.Null(ResearchFilterJson.Deserialize(" "));
        Assert.Null(ResearchFilterJson.Deserialize("not-json"));
        Assert.Null(ResearchFilterJson.Deserialize("{\"routingStatuses\":[\"BOGUS\"]}"));
        Assert.Throws<ArgumentNullException>(() => ResearchFilterJson.Serialize(null!));
    }

    [Fact]
    public async Task QueryService_CoversEveryFilterPredicateSortingAndExclusionReason()
    {
        var id = Guid.NewGuid();
        var facts = new List<ResearchObjectFact>
        {
            new(
                id,
                "1.3.6.1.4.1.55555.1.1",
                "1.2.840.10008.5.1.4.1.1.2",
                "1.3.6.1.4.1.55555.2.1",
                "1.3.6.1.4.1.55555.3.1",
                "CT",
                "CHEST",
                new DateOnly(2024, 1, 15),
                new DateOnly(2024, 1, 16),
                "MOD_AE",
                BaseTime.AddHours(-1),
                RoutingStatus.Routed,
                LocalStorageStatus.Persisted,
                ArchiveStatus.Archived,
                100,
                new string('a', 64),
                true,
                "objects/1.dcm"),
            new(
                Guid.NewGuid(),
                "1.3.6.1.4.1.55555.1.2",
                "1.2.840.10008.5.1.4.1.1.4",
                "1.3.6.1.4.1.55555.2.2",
                "1.3.6.1.4.1.55555.3.2",
                null,
                null,
                null,
                null,
                null,
                BaseTime.AddHours(-2),
                RoutingStatus.NoRoute,
                null,
                null,
                200,
                new string('b', 64),
                false,
                "objects/2.dcm"),
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 1, 15), 300, LocalStorageStatus.Missing, true, ArchiveStatus.NotArchived, RoutingStatus.Routed),
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 1, 15), 400, LocalStorageStatus.Quarantined, true, ArchiveStatus.NotArchived, RoutingStatus.Routed),
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 1, 15), 500, null, true, ArchiveStatus.NotArchived, RoutingStatus.Routed),
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 1, 15), 600, LocalStorageStatus.Deleted, true, ArchiveStatus.Archived, RoutingStatus.Routed),
            Fact(Guid.NewGuid(), "CT", "CHEST", new DateOnly(2024, 1, 15), 700, LocalStorageStatus.Persisted, false, ArchiveStatus.NotArchived, RoutingStatus.Routed),
        };
        var service = new ResearchQueryService(new FakeCatalog(facts), new FakeQueryStore(), new ResearchOptions(), new FixedTimeProvider(BaseTime));
        Assert.Throws<ArgumentNullException>(() => new ResearchQueryService(null!, new FakeQueryStore(), new ResearchOptions()));
        Assert.Throws<ArgumentNullException>(() => new ResearchQueryService(new FakeCatalog(facts), null!, new ResearchOptions()));
        Assert.Throws<ArgumentNullException>(() => new ResearchQueryService(new FakeCatalog(facts), new FakeQueryStore(), null!));

        ResearchFilter MatchAll() => new()
        {
            StudyDateFrom = new DateOnly(2024, 1, 15),
            StudyDateTo = new DateOnly(2024, 1, 15),
            SeriesDateFrom = new DateOnly(2024, 1, 16),
            SeriesDateTo = new DateOnly(2024, 1, 16),
            Modalities = ["ct"],
            SopClassUids = ["1.2.840.10008.5.1.4.1.1.2"],
            BodyPartsExamined = ["chest"],
            SourceAeTitles = ["mod_ae"],
            ReceivedFrom = BaseTime.AddHours(-3),
            ReceivedTo = BaseTime.AddHours(-1),
            RoutingStatuses = [RoutingStatus.Routed],
            LocalStorageStatuses = [LocalStorageStatus.Persisted],
            ArchiveStatuses = [ArchiveStatus.Archived],
            StudyUids = ["1.3.6.1.4.1.55555.2.1"],
            SeriesUids = ["1.3.6.1.4.1.55555.3.1"],
            SopInstanceUids = ["1.3.6.1.4.1.55555.1.1"],
        };
        var matchAll = await service.PreviewAsync(MatchAll(), CancellationToken.None);
        Assert.True(matchAll.Success, matchAll.ErrorMessage);
        Assert.Equal(1, matchAll.ObjectCount);
        Assert.Equal(100, matchAll.EstimatedBytes);
        Assert.Empty(matchAll.Warnings);

        var filters = new (Action<ResearchFilter> Mutate, int Expected)[]
        {
            (f => { f.StudyDateFrom = new DateOnly(2024, 1, 16); f.StudyDateTo = new DateOnly(2024, 1, 17); }, 0),
            (f => f.StudyDateFrom = null, 1),
            (f => { f.StudyDateFrom = new DateOnly(2024, 1, 13); f.StudyDateTo = new DateOnly(2024, 1, 14); }, 0),
            (f => f.StudyDateTo = null, 1),
            (f => { f.SeriesDateFrom = new DateOnly(2024, 1, 17); f.SeriesDateTo = new DateOnly(2024, 1, 18); }, 0),
            (f => { f.SeriesDateFrom = new DateOnly(2024, 1, 14); f.SeriesDateTo = new DateOnly(2024, 1, 15); }, 0),
            (f => f.SeriesDateFrom = null, 1),
            (f => f.Modalities = ["MR"], 0),
            (f => f.SopClassUids = ["1.2.3"], 0),
            (f => f.BodyPartsExamined = ["BRAIN"], 0),
            (f => f.SourceAeTitles = ["OTHER_AE"], 0),
            (f => { f.ReceivedFrom = BaseTime; f.ReceivedTo = BaseTime.AddHours(1); }, 0),
            (f => f.ReceivedTo = BaseTime.AddHours(-2), 0),
            (f => f.RoutingStatuses = [RoutingStatus.NoRoute], 0),
            (f => f.LocalStorageStatuses = [LocalStorageStatus.Missing], 0),
            (f => f.ArchiveStatuses = [ArchiveStatus.NotArchived], 0),
            (f => f.StudyUids = ["9.9.9"], 0),
            (f => f.SeriesUids = ["9.9.9"], 0),
            (f => f.SopInstanceUids = ["9.9.9"], 0),
        };
        foreach (var (mutate, expected) in filters)
        {
            var filter = MatchAll();
            mutate(filter);
            var preview = await service.PreviewAsync(filter, CancellationToken.None);
            Assert.True(preview.Success, preview.ErrorMessage);
            Assert.Equal(expected, preview.ObjectCount);
        }

        var onlyNullFacts = await service.PreviewAsync(new ResearchFilter
        {
            Modalities = ["MR"],
            BodyPartsExamined = ["BRAIN"],
            SourceAeTitles = ["OTHER_AE"],
            StudyDateFrom = new DateOnly(2024, 1, 1),
            SeriesDateFrom = new DateOnly(2024, 1, 1),
            LocalStorageStatuses = [LocalStorageStatus.Persisted],
            ArchiveStatuses = [ArchiveStatus.Archived],
        }, CancellationToken.None);
        Assert.Equal(0, onlyNullFacts.ObjectCount);

        var exclusions = await service.PreviewAsync(new ResearchFilter(), CancellationToken.None);
        Assert.True(exclusions.Success);
        Assert.Equal(1, exclusions.ObjectCount);
        Assert.Equal(1, exclusions.Exclusions.Missing);
        Assert.Equal(1, exclusions.Exclusions.Quarantined);
        Assert.Equal(3, exclusions.Exclusions.NonPersisted);
        Assert.Equal(1, exclusions.Exclusions.FileMissing);

        var emptyFreeze = await service.FreezeAsync(new ResearchFilter { StudyDateFrom = new DateOnly(2025, 1, 1) }, "empty", " ", CancellationToken.None);
        Assert.False(emptyFreeze.Success);
        Assert.Equal(ResearchErrorCodes.QueryEmpty, emptyFreeze.ErrorCode);
        var invalidFreeze = await service.FreezeAsync(new ResearchFilter { Modalities = [" "] }, "invalid", " ", CancellationToken.None);
        Assert.False(invalidFreeze.Success);
        Assert.Equal(ResearchErrorCodes.FilterInvalid, invalidFreeze.ErrorCode);
        var frozen = await service.FreezeAsync(new ResearchFilter(), "all", " ", CancellationToken.None);
        Assert.True(frozen.Success);
        Assert.Equal("unknown", frozen.Snapshot!.CreatedBy);
        Assert.Contains("missing", frozen.Snapshot.ExcludedReasons, StringComparison.Ordinal);
        Assert.Contains("quarantined", frozen.Snapshot.ExcludedReasons, StringComparison.Ordinal);
        Assert.Contains("nonPersisted", frozen.Snapshot.ExcludedReasons, StringComparison.Ordinal);
        Assert.Contains("fileMissing", frozen.Snapshot.ExcludedReasons, StringComparison.Ordinal);
    }

    [Fact]
    public void PhiContentScanner_AllowsAnonymousUidsButBlocksOtherSensitivePatterns()
    {
        var scanner = new DiagnosticsPhiContentScanner();
        Assert.Empty(scanner.Scan("manifest.csv", "anon_patient_key,anon_sop_uid\nabcdef0123456789,2.25.12345678901234567890\n"));
        Assert.NotEmpty(scanner.Scan("manifest.csv", "source_uid,1.2.840.10008.5.1.4.1.1.2\n"));
        Assert.NotEmpty(scanner.Scan("report.json", "patient_name: DOE^JOHN"));
        Assert.NotEmpty(scanner.Scan("report.json", "patient_id: MRN-12345678"));
    }

    private static ResearchObjectFact Fact(
        Guid id,
        string modality,
        string bodyPart,
        DateOnly? studyDate,
        long size,
        LocalStorageStatus? localStorage,
        bool fileExists,
        ArchiveStatus? archive,
        RoutingStatus routing)
        => new(
            id,
            $"1.3.6.1.4.1.55555.1.{id:N}",
            "1.2.840.10008.5.1.4.1.1.2",
            $"1.3.6.1.4.1.55555.2.{id:N}",
            $"1.3.6.1.4.1.55555.3.{id:N}",
            modality,
            bodyPart,
            studyDate,
            studyDate,
            "MOD_AE",
            BaseTime.AddHours(-1),
            routing,
            localStorage,
            archive,
            size,
            new string('a', 64),
            fileExists,
            $"objects/{id:N}.dcm");
}

internal sealed class FakeCatalog(IReadOnlyList<ResearchObjectFact> facts) : IResearchObjectCatalog
{
    public Task<IReadOnlyList<ResearchObjectFact>> LoadAllAsync(CancellationToken cancellationToken)
        => Task.FromResult(facts);
}

internal sealed class FakeQueryStore : IResearchQueryStore
{
    public List<ResearchQuerySnapshot> Snapshots { get; } = [];

    public Task SaveAsync(ResearchQuerySnapshot snapshot, CancellationToken cancellationToken)
    {
        Snapshots.Add(snapshot);
        return Task.CompletedTask;
    }

    public Task<ResearchQuerySnapshot?> GetAsync(Guid id, CancellationToken cancellationToken)
        => Task.FromResult(Snapshots.FirstOrDefault(snapshot => snapshot.Id == id));

    public Task<IReadOnlyList<ResearchQuerySnapshot>> ListAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ResearchQuerySnapshot>>(Snapshots);
}
