using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Security;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using ImagingFlow.Gateway.UnitTests.Research;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class M6PersistenceStoreTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructors_RejectNullDependencies()
    {
        Assert.Throws<ArgumentNullException>(() => new ResearchObjectCatalog(null!, new GatewayOptions()));
        Assert.Throws<ArgumentNullException>(() => new ResearchObjectCatalog(new EmptyFactory(), null!));
        Assert.Throws<ArgumentNullException>(() => new ExportJobStore(null!));
        Assert.Throws<ArgumentNullException>(() => new ResearchQueryStore(null!));
        Assert.Throws<ArgumentNullException>(() => new DeidentificationProfileStore(null!));
        Assert.Throws<ArgumentNullException>(() => new MappingStore(null!, new StaticKeyProvider(MappingEncryption.GenerateKey())));
        Assert.Throws<ArgumentNullException>(() => new MappingStore(new EmptyFactory(), null!));
        Assert.Throws<ArgumentNullException>(() => new MappingKeyProvider(null!, new ResearchOptions()));
        Assert.Throws<ArgumentNullException>(() => new MappingKeyProvider(new GatewayOptions(), null!));
    }

    [Fact]
    public void MappingKeyProvider_SupportsRootedPathAndCachesKey()
    {
        using var directory = new TemporaryDirectory();
        var key = MappingEncryption.GenerateKey();
        var path = Path.Combine(directory.Path, "absolute.key");
        MappingEncryption.WriteKeyFile(path, key);
        var provider = new MappingKeyProvider(
            new GatewayOptions { DataRootPath = directory.Path },
            new ResearchOptions { MappingKeyPath = path });
        Assert.Equal(key, provider.GetMappingKey());
        Assert.Equal(key, provider.GetMappingKey());
    }

    [Fact]
    public async Task ResearchObjectCatalog_ReturnsStorageFactsAndFileExistence()
    {
        await using var database = new SqliteGatewayDatabase();
        using var directory = new TemporaryDirectory();
        var existingRelative = Path.Combine("spool", "existing.dcm");
        Directory.CreateDirectory(Path.Combine(directory.Path, "spool"));
        await File.WriteAllTextAsync(Path.Combine(directory.Path, existingRelative), "dicom");

        var persistedId = Guid.NewGuid();
        var missingId = Guid.NewGuid();
        var noStorageId = Guid.NewGuid();
        var rootedId = Guid.NewGuid();
        await database.WithContextAsync(async context =>
        {
            context.DicomObjects.AddRange(
                new DicomObject
                {
                    Id = persistedId,
                    SopInstanceUid = "1.2.3.1",
                    SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
                    StudyUid = "1.2.3.10",
                    SeriesUid = "1.2.3.100",
                    Modality = "CT",
                    StudyDate = new DateOnly(2024, 2, 14),
                    BodyPartExamined = "CHEST",
                    SourceAeTitle = "MODALITY",
                    FilePath = "spool/ignored.dcm",
                    Size = 123,
                    Checksum = "hash-1",
                    RoutingStatus = RoutingStatus.Routed,
                },
                new DicomObject
                {
                    Id = missingId,
                    SopInstanceUid = "1.2.3.2",
                    SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
                    StudyUid = "1.2.3.10",
                    SeriesUid = "1.2.3.100",
                    FilePath = "spool/missing.dcm",
                    Size = 10,
                    Checksum = "hash-2",
                },
                new DicomObject
                {
                    Id = noStorageId,
                    SopInstanceUid = "1.2.3.3",
                    SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
                    StudyUid = "1.2.3.20",
                    SeriesUid = "1.2.3.200",
                    FilePath = "/absolute/not-checked.dcm",
                    Size = 20,
                    Checksum = "hash-3",
                },
                new DicomObject
                {
                    Id = rootedId,
                    SopInstanceUid = "1.2.3.4",
                    SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
                    StudyUid = "1.2.3.30",
                    SeriesUid = "1.2.3.300",
                    FilePath = "spool/rooted.dcm",
                    Size = 30,
                    Checksum = "hash-4",
                });
            context.StorageObjects.AddRange(
                new StorageObject
                {
                    ObjectId = persistedId,
                    LocalPath = existingRelative,
                    LocalSize = 123,
                    ChecksumValue = "hash-1",
                    LocalStorageStatus = LocalStorageStatus.Persisted,
                    ArchiveStatus = ArchiveStatus.Archived,
                    LocalCreatedAt = BaseTime,
                },
                new StorageObject
                {
                    ObjectId = missingId,
                    LocalPath = "spool/missing.dcm",
                    LocalSize = 10,
                    ChecksumValue = "hash-2",
                    LocalStorageStatus = LocalStorageStatus.Deleted,
                    LocalCreatedAt = BaseTime,
                },
                new StorageObject
                {
                    ObjectId = rootedId,
                    LocalPath = "/absolute/rooted.dcm",
                    LocalSize = 30,
                    ChecksumValue = "hash-4",
                    LocalStorageStatus = LocalStorageStatus.Persisted,
                    LocalCreatedAt = BaseTime,
                });
            await context.SaveChangesAsync();
        });

        var catalog = new ResearchObjectCatalog(database, new GatewayOptions { DataRootPath = directory.Path });
        var facts = await catalog.LoadAllAsync(CancellationToken.None);
        Assert.Equal(4, facts.Count);

        var persisted = facts.Single(fact => fact.ObjectId == persistedId);
        Assert.True(persisted.FileExists);
        Assert.Equal(LocalStorageStatus.Persisted, persisted.LocalStorageStatus);
        Assert.Equal(ArchiveStatus.Archived, persisted.ArchiveStatus);
        Assert.Equal(existingRelative, persisted.FilePath);
        Assert.Equal("CT", persisted.Modality);
        Assert.Equal(new DateOnly(2024, 2, 14), persisted.StudyDate);

        var missing = facts.Single(fact => fact.ObjectId == missingId);
        Assert.False(missing.FileExists);
        Assert.Equal(LocalStorageStatus.Deleted, missing.LocalStorageStatus);
        Assert.Equal(ArchiveStatus.NotArchived, missing.ArchiveStatus);

        var noStorage = facts.Single(fact => fact.ObjectId == noStorageId);
        Assert.False(noStorage.FileExists);
        Assert.Null(noStorage.LocalStorageStatus);
        Assert.Null(noStorage.ArchiveStatus);
        Assert.Equal("/absolute/not-checked.dcm", noStorage.FilePath);

        var rooted = facts.Single(fact => fact.ObjectId == rootedId);
        Assert.False(rooted.FileExists);
        Assert.Equal("/absolute/rooted.dcm", rooted.FilePath);
    }

    [Fact]
    public async Task ExportJobStore_CrudAndCleanupQueriesCoverZeroAndMissingRows()
    {
        await using var database = new SqliteGatewayDatabase();
        var store = new ExportJobStore(database);
        var job = CreateJob(Guid.NewGuid(), ExportJobStatus.Completed, BaseTime.AddMinutes(-10), null);
        var items = new[]
        {
            new ExportItemRecord(Guid.NewGuid(), job.Id, Guid.NewGuid(), "files/a.dcm", "2.25.1", ExportItemStatus.Exported, null, null, "{\"passed\":true}", false, "hash"),
            new ExportItemRecord(Guid.NewGuid(), job.Id, Guid.NewGuid(), "", "", ExportItemStatus.Failed, "DEID_CANARY_HIT", "hit", "{\"passed\":false}", true, null),
        };
        await store.CreateJobAsync(job, items, CancellationToken.None);
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.CreateJobAsync(null!, items, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.CreateJobAsync(job, null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.UpdateJobAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.UpdateItemAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.AddCleanupRecordAsync(null!, CancellationToken.None));

        Assert.Equal(job.Id, (await store.GetJobAsync(job.Id, CancellationToken.None))!.Id);
        Assert.Null(await store.GetJobAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Single(await store.ListJobsAsync(CancellationToken.None));
        var listedItems = await store.ListItemsAsync(job.Id, CancellationToken.None);
        Assert.Equal(2, listedItems.Count);
        Assert.Empty(await store.ListItemsAsync(Guid.NewGuid(), CancellationToken.None));

        await store.UpdateJobAsync(job with { ExportedObjects = 1, FailedObjects = 1 }, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateJobAsync(job with { Id = Guid.NewGuid() }, CancellationToken.None));
        await store.UpdateItemAsync(items[1] with { ErrorMessage = "updated" }, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateItemAsync(items[0] with { Id = Guid.NewGuid() }, CancellationToken.None));
        var updated = await store.GetJobAsync(job.Id, CancellationToken.None);
        Assert.Equal(1, updated!.ExportedObjects);
        Assert.Equal("updated", (await store.ListItemsAsync(job.Id, CancellationToken.None)).Single(item => item.Id == items[1].Id).ErrorMessage);

        var candidateRunning = CreateJob(Guid.NewGuid(), ExportJobStatus.Running, null, null);
        var candidateRecent = CreateJob(Guid.NewGuid(), ExportJobStatus.Failed, BaseTime, null);
        var candidateCleaned = CreateJob(Guid.NewGuid(), ExportJobStatus.Cancelled, BaseTime.AddMinutes(-20), BaseTime.AddMinutes(-5));
        var candidateActive = CreateJob(Guid.NewGuid(), ExportJobStatus.PausedByStorageProtection, BaseTime.AddMinutes(-15), null);
        await store.CreateJobAsync(candidateRunning, [], CancellationToken.None);
        await store.CreateJobAsync(candidateRecent, [], CancellationToken.None);
        await store.CreateJobAsync(candidateCleaned, [], CancellationToken.None);
        await store.CreateJobAsync(candidateActive, [], CancellationToken.None);

        var candidates = await store.ListCleanupCandidatesAsync(BaseTime.AddMinutes(-5), CancellationToken.None);
        Assert.Contains(candidates, row => row.Id == job.Id);
        Assert.DoesNotContain(candidates, row => row.Id == candidateRunning.Id);
        Assert.DoesNotContain(candidates, row => row.Id == candidateRecent.Id);
        Assert.DoesNotContain(candidates, row => row.Id == candidateCleaned.Id);
        Assert.DoesNotContain(candidates, row => row.Id == candidateActive.Id);

        var recordId = Guid.NewGuid();
        await store.AddCleanupRecordAsync(
            new ExportCleanupRecordData(recordId, job.Id, "export/jobs/x", 42, "ExportRetentionExpired", CleanupRecordOutcome.Pending, BaseTime, null),
            CancellationToken.None);
        await store.SaveCleanupOutcomeAsync(recordId, CleanupRecordOutcome.Deleted, BaseTime.AddMinutes(1), CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveCleanupOutcomeAsync(Guid.NewGuid(), CleanupRecordOutcome.Deleted, BaseTime, CancellationToken.None));
        await store.MarkJobCleanedAsync(job.Id, BaseTime.AddMinutes(2), CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.MarkJobCleanedAsync(Guid.NewGuid(), BaseTime, CancellationToken.None));
        Assert.Equal(BaseTime.AddMinutes(2), (await store.GetJobAsync(job.Id, CancellationToken.None))!.CleanedAt);
        await using var context = database.CreateDbContext();
        var record = await context.ExportCleanupRecords.AsNoTracking().SingleAsync(row => row.Id == recordId);
        Assert.Equal(CleanupRecordOutcome.Deleted, record.Outcome);
        Assert.Equal(BaseTime.AddMinutes(1), record.DeletedAt);
    }

    [Fact]
    public async Task ResearchQueryStore_RoundTripsAndFallsBackOnCorruptMatchedIds()
    {
        await using var database = new SqliteGatewayDatabase();
        var store = new ResearchQueryStore(database);
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.SaveAsync(null!, CancellationToken.None));
        var matched = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var snapshot = new ResearchQuerySnapshot(
            Guid.NewGuid(),
            "export",
            "{\"modality\":[\"CT\"]}",
            "{\"mode\":\"strict\"}",
            matched,
            "{\"quarantined\":1}",
            1,
            1,
            2,
            4096,
            "admin",
            BaseTime);
        await store.SaveAsync(snapshot, CancellationToken.None);
        var loaded = await store.GetAsync(snapshot.Id, CancellationToken.None);
        Assert.NotNull(loaded);
        Assert.Equal(matched, loaded!.MatchedObjectIds);
        Assert.Equal(snapshot.FilterSnapshot, loaded.FilterSnapshot);
        Assert.Null(await store.GetAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Single(await store.ListAsync(CancellationToken.None));

        var corruptId = Guid.NewGuid();
        await using (var context = database.CreateDbContext())
        {
            context.ResearchQueries.Add(new ResearchQuery
            {
                Id = corruptId,
                Name = "corrupt",
                MatchedObjectIds = "not-json",
                CreatedAt = BaseTime.AddMinutes(1),
            });
            await context.SaveChangesAsync();
        }

        var corrupt = await store.GetAsync(corruptId, CancellationToken.None);
        Assert.NotNull(corrupt);
        Assert.Empty(corrupt!.MatchedObjectIds);
        Assert.Equal(2, (await store.ListAsync(CancellationToken.None)).Count);

        await using (var context = database.CreateDbContext())
        {
            context.ResearchQueries.Add(new ResearchQuery
            {
                Id = Guid.NewGuid(),
                Name = "null-json",
                MatchedObjectIds = "null",
                CreatedAt = BaseTime.AddMinutes(2),
            });
            await context.SaveChangesAsync();
        }

        Assert.Equal(3, (await store.ListAsync(CancellationToken.None)).Count);
    }

    [Fact]
    public async Task DeidentificationProfileStore_VersionsProfilesAndHandlesMissingRows()
    {
        await using var database = new SqliteGatewayDatabase();
        var store = new DeidentificationProfileStore(database);
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.CreateVersionAsync(null!, CancellationToken.None));
        Assert.Empty(await store.ListAsync(CancellationToken.None));
        Assert.Null(await store.GetAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Null(await store.GetLatestByNameAsync("missing", CancellationToken.None));

        var draft = new DeidentificationProfileDraft(
            "custom-profile",
            DeidentificationProfileType.LongitudinalShift,
            "basic",
            "{\"retain\":false}",
            30,
            "ps315-annex-e.v1",
            "hash-v1");
        var first = await store.CreateVersionAsync(draft, CancellationToken.None);
        Assert.Equal(1, first.Version);
        var second = await store.CreateVersionAsync(draft with { DateShiftDays = 60, RuleSnapshotHash = "hash-v2" }, CancellationToken.None);
        Assert.Equal(2, second.Version);

        Assert.Equal(first.Id, (await store.GetAsync(first.Id, CancellationToken.None))!.Id);
        var latest = await store.GetLatestByNameAsync("custom-profile", CancellationToken.None);
        Assert.NotNull(latest);
        Assert.Equal(second.Id, latest!.Id);
        var listed = await store.ListAsync(CancellationToken.None);
        Assert.Equal(2, listed.Count);
        Assert.Equal(second.Id, listed[0].Id);
    }

    [Fact]
    public async Task MappingStore_ValidatesArgumentsAndRoundTripsEntityFilters()
    {
        await using var database = new SqliteGatewayDatabase();
        var key = MappingEncryption.GenerateKey();
        var store = new MappingStore(database, new StaticKeyProvider(key));
        var jobId = Guid.NewGuid();
        await Assert.ThrowsAsync<ArgumentException>(() => store.GetTargetAsync(jobId, DeidentEntityType.Patient, " ", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(jobId, DeidentEntityType.Patient, "", "target", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(jobId, DeidentEntityType.Patient, "source", " ", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.FindByTargetAsync(jobId, DeidentEntityType.Patient, " ", CancellationToken.None));

        Assert.Equal("target", await store.SaveAsync(jobId, DeidentEntityType.Study, "1.2.3", "target", CancellationToken.None));
        Assert.Equal("target", await store.SaveAsync(jobId, DeidentEntityType.Study, "1.2.3", "ignored", CancellationToken.None));
        Assert.Single(await store.ListAsync(jobId, DeidentEntityType.Study, CancellationToken.None));
        Assert.Empty(await store.ListAsync(jobId, DeidentEntityType.Series, CancellationToken.None));
        Assert.NotNull(await store.FindByTargetAsync(jobId, DeidentEntityType.Study, "target", CancellationToken.None));
        Assert.Null(await store.FindByTargetAsync(jobId, DeidentEntityType.Study, "missing", CancellationToken.None));
    }

    private static ExportJobRecord CreateJob(Guid id, ExportJobStatus status, DateTimeOffset? finishedAt, DateTimeOffset? cleanedAt) => new(
        id,
        Guid.NewGuid(),
        Guid.NewGuid(),
        "profile-hash",
        status,
        $"export/jobs/{id:D}",
        1,
        0,
        0,
        1024,
        null,
        null,
        null,
        finishedAt,
        null,
        cleanedAt,
        "admin",
        BaseTime.AddHours(-2),
        null,
        null,
        null);

    private sealed class EmptyFactory : IDbContextFactory<GatewayDbContext>
    {
        public GatewayDbContext CreateDbContext() => throw new NotSupportedException();

        public Task<GatewayDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class StaticKeyProvider(byte[] key) : IMappingKeyProvider
    {
        public byte[] GetMappingKey() => key;
    }

    private sealed class SqliteGatewayDatabase : IDbContextFactory<GatewayDbContext>, IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<GatewayDbContext> _options;

        public SqliteGatewayDatabase()
        {
            _connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
            _connection.Open();
            _options = new DbContextOptionsBuilder<GatewayDbContext>()
                .UseSqlite(_connection)
                .ReplaceService<IModelCustomizer, DateTimeOffsetSqliteModelCustomizer>()
                .Options;
            using var context = new GatewayDbContext(_options);
            context.Database.EnsureCreated();
        }

        public GatewayDbContext CreateDbContext() => new(_options);

        public Task<GatewayDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());

        public async Task WithContextAsync(Func<GatewayDbContext, Task> action)
        {
            await using var context = CreateDbContext();
            await action(context);
        }

        public ValueTask DisposeAsync() => _connection.DisposeAsync();
    }

    private sealed class DateTimeOffsetSqliteModelCustomizer : IModelCustomizer
    {
        private readonly ModelCustomizer _inner;

        public DateTimeOffsetSqliteModelCustomizer(ModelCustomizerDependencies dependencies)
        {
            _inner = new ModelCustomizer(dependencies);
        }

        public void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            _inner.Customize(modelBuilder, context);
            var converter = new ValueConverter<DateTimeOffset, long>(
                value => value.UtcTicks,
                value => new DateTimeOffset(value, TimeSpan.Zero));
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(DateTimeOffset) || property.ClrType == typeof(DateTimeOffset?))
                    {
                        property.SetValueConverter(converter);
                    }
                }
            }
        }
    }
}
