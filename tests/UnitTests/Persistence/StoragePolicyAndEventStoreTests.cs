using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class StoragePolicyAndEventStoreTests
{
    [Fact]
    public void StoragePolicyValidation_CreateDefault_UsesStorageOptions()
    {
        var options = new StorageOptions
        {
            RetentionDays = 45,
            CleanupEnabled = true,
            AllowCleanupWithoutArchive = false,
        };

        var policy = StoragePolicyValidation.CreateDefault(options);

        Assert.Equal(45, policy.RetentionDays);
        Assert.Null(policy.SyncWindowStart);
        Assert.Null(policy.SyncWindowEnd);
        Assert.True(policy.CleanupEnabled);
        Assert.False(policy.AllowCleanupWithoutArchive);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void StoragePolicyValidation_RejectsNonPositiveRetentionDays(int retentionDays)
    {
        var policy = new StoragePolicySnapshot(retentionDays, null, null, false, false);

        var result = StoragePolicyValidation.Validate(policy, confirmHighRisk: false);

        Assert.NotNull(result);
        Assert.Equal(StoragePolicyUpdateStatus.ValidationFailed, result.Status);
        Assert.Equal(StoragePolicyValidation.ValidationFailedErrorCode, result.ErrorCode);
    }

    [Fact]
    public void StoragePolicyValidation_RejectsPartialSyncWindow()
    {
        var policy = new StoragePolicySnapshot(
            30,
            new TimeOnly(1, 0),
            null,
            false,
            false);

        var result = StoragePolicyValidation.Validate(policy, confirmHighRisk: false);

        Assert.NotNull(result);
        Assert.Equal(StoragePolicyUpdateStatus.ValidationFailed, result.Status);
    }

    [Fact]
    public void StoragePolicyValidation_RejectsSyncWindowStartNotEarlierThanEnd()
    {
        var policy = new StoragePolicySnapshot(
            30,
            new TimeOnly(4, 0),
            new TimeOnly(4, 0),
            false,
            false);

        var result = StoragePolicyValidation.Validate(policy, confirmHighRisk: false);

        Assert.NotNull(result);
        Assert.Equal(StoragePolicyUpdateStatus.ValidationFailed, result.Status);
    }

    [Fact]
    public void StoragePolicyValidation_RequiresHighRiskConfirmation()
    {
        var policy = new StoragePolicySnapshot(30, null, null, true, true);

        var result = StoragePolicyValidation.Validate(policy, confirmHighRisk: false);

        Assert.NotNull(result);
        Assert.Equal(StoragePolicyUpdateStatus.HighRiskConfirmationRequired, result.Status);
        Assert.Equal(StoragePolicyValidation.HighRiskConfirmationErrorCode, result.ErrorCode);
    }

    [Fact]
    public void StoragePolicyValidation_AcceptsValidPolicy()
    {
        var policy = new StoragePolicySnapshot(
            30,
            new TimeOnly(1, 0),
            new TimeOnly(4, 0),
            true,
            true);

        Assert.Null(StoragePolicyValidation.Validate(policy, confirmHighRisk: true));
    }

    [Fact]
    public async Task StoragePolicyStore_GetOrCreate_SeedsDefaultsOnce()
    {
        var factory = CreateFactory();
        var audit = new FakeAuditEventWriter();
        var store = new StoragePolicyStore(
            factory,
            new StorageOptions { RetentionDays = 42, CleanupEnabled = true },
            audit);

        var first = await store.GetOrCreateAsync(CancellationToken.None);
        var second = await store.GetOrCreateAsync(CancellationToken.None);

        Assert.Equal(42, first.RetentionDays);
        Assert.True(first.CleanupEnabled);
        Assert.Equal(first, second);
        await using var context = await factory.CreateDbContextAsync();
        Assert.Equal(1, await context.StoragePolicies.CountAsync());
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task StoragePolicyStore_Update_RejectsValidationAndHighRiskWithoutSavingOrAuditing()
    {
        var factory = CreateFactory();
        var audit = new FakeAuditEventWriter();
        var store = new StoragePolicyStore(factory, new StorageOptions(), audit);
        await store.GetOrCreateAsync(CancellationToken.None);

        var invalid = await store.UpdateAsync(
            new StoragePolicySnapshot(0, null, null, false, false),
            confirmHighRisk: false,
            CancellationToken.None);
        var highRisk = await store.UpdateAsync(
            new StoragePolicySnapshot(30, null, null, true, true),
            confirmHighRisk: false,
            CancellationToken.None);

        Assert.Equal(StoragePolicyUpdateStatus.ValidationFailed, invalid.Status);
        Assert.Equal(StoragePolicyUpdateStatus.HighRiskConfirmationRequired, highRisk.Status);
        Assert.Empty(audit.Entries);
        await using var context = await factory.CreateDbContextAsync();
        var stored = await context.StoragePolicies.SingleAsync();
        Assert.False(stored.AllowCleanupWithoutArchive);
    }

    [Fact]
    public async Task StoragePolicyStore_Update_PersistsPolicyAndWritesAudit()
    {
        var factory = CreateFactory();
        var audit = new FakeAuditEventWriter();
        var store = new StoragePolicyStore(factory, new StorageOptions(), audit);
        var candidate = new StoragePolicySnapshot(
            60,
            new TimeOnly(2, 0),
            new TimeOnly(5, 30),
            true,
            true);

        var result = await store.UpdateAsync(candidate, confirmHighRisk: true, CancellationToken.None);

        Assert.Equal(StoragePolicyUpdateStatus.Success, result.Status);
        Assert.Equal(candidate, result.Policy);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal(StoragePolicyStore.AuditAction, entry.Action);
        Assert.Equal(StoragePolicyStore.AuditActor, entry.Actor);
        Assert.StartsWith(StoragePolicyStore.AuditResource, entry.Resource, StringComparison.Ordinal);
        var loaded = await store.GetOrCreateAsync(CancellationToken.None);
        Assert.Equal(candidate, loaded);
    }

    [Fact]
    public async Task StorageProtectionEventStore_QueriesFiltersOrdersAndPages()
    {
        var factory = CreateFactory();
        var baseTime = new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
        await using (var context = await factory.CreateDbContextAsync())
        {
            context.StorageProtectionEvents.AddRange(
                CreateEvent(StorageProtectionEventType.StateChanged, baseTime.AddMinutes(-10), "STATE_OLD"),
                CreateEvent(StorageProtectionEventType.CapacityRejected, baseTime.AddMinutes(0), "CAP_A"),
                CreateEvent(StorageProtectionEventType.CapacityRejected, baseTime.AddMinutes(5), "CAP_B"),
                CreateEvent(StorageProtectionEventType.ReceiveAborted, baseTime.AddMinutes(10), "ABORT_C"),
                CreateEvent(StorageProtectionEventType.StateChanged, baseTime.AddMinutes(20), "STATE_NEW"));
            await context.SaveChangesAsync();
        }

        var store = new StorageProtectionEventStore(factory);

        var all = await store.QueryAsync(
            new StorageProtectionEventQuery(null, null, null, StorageEventQueryLimits.DefaultLimit),
            CancellationToken.None);
        Assert.Equal(5, all.Total);
        Assert.Equal(5, all.Items.Count);
        Assert.Equal("STATE_NEW", all.Items[0].ReasonCode);
        Assert.NotNull(all.Items[0].Id);

        var filteredByType = await store.QueryAsync(
            new StorageProtectionEventQuery(null, null, StorageProtectionEventType.CapacityRejected, 10),
            CancellationToken.None);
        Assert.Equal(2, filteredByType.Total);
        Assert.Equal(["CAP_B", "CAP_A"], filteredByType.Items.Select(item => item.ReasonCode!).ToArray());

        var ranged = await store.QueryAsync(
            new StorageProtectionEventQuery(baseTime.AddMinutes(1), baseTime.AddMinutes(15), null, 10),
            CancellationToken.None);
        Assert.Equal(2, ranged.Total);
        Assert.Equal(["ABORT_C", "CAP_B"], ranged.Items.Select(item => item.ReasonCode!).ToArray());

        var ascending = await store.QueryAsync(
            new StorageProtectionEventQuery(
                null,
                null,
                null,
                Limit: 2,
                Offset: 1,
                StorageProtectionEventSortField.OccurredAt,
                SortDescending: false),
            CancellationToken.None);
        Assert.Equal(5, ascending.Total);
        Assert.Equal(["CAP_A", "CAP_B"], ascending.Items.Select(item => item.ReasonCode!).ToArray());

        var byEventType = await store.QueryAsync(
            new StorageProtectionEventQuery(
                null,
                null,
                null,
                Limit: 10,
                Offset: 0,
                StorageProtectionEventSortField.EventType,
                SortDescending: false),
            CancellationToken.None);
        Assert.Equal(
            [
                StorageProtectionEventType.StateChanged,
                StorageProtectionEventType.StateChanged,
                StorageProtectionEventType.CapacityRejected,
                StorageProtectionEventType.CapacityRejected,
                StorageProtectionEventType.ReceiveAborted,
            ],
            byEventType.Items.Select(item => item.EventType).ToArray());

        var empty = await store.QueryAsync(
            new StorageProtectionEventQuery(
                baseTime.AddDays(1),
                null,
                null,
                StorageEventQueryLimits.DefaultLimit),
            CancellationToken.None);
        Assert.Equal(0, empty.Total);
        Assert.Empty(empty.Items);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.QueryAsync(
            new StorageProtectionEventQuery(null, null, null, 0),
            CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.QueryAsync(
            new StorageProtectionEventQuery(null, null, null, StorageEventQueryLimits.MaxLimit + 1),
            CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.QueryAsync(
            new StorageProtectionEventQuery(null, null, null, 10, Offset: -1),
            CancellationToken.None));

        var latestRejection = await store.GetLatestRejectionAsync(CancellationToken.None);
        Assert.NotNull(latestRejection);
        Assert.Equal("ABORT_C", latestRejection.ReasonCode);
        Assert.Equal(StorageProtectionEventType.ReceiveAborted, latestRejection.EventType);
    }

    [Fact]
    public async Task StorageProtectionEventStore_GetLatestRejection_ReturnsNullWhenNoRejection()
    {
        var factory = CreateFactory();
        await using (var context = await factory.CreateDbContextAsync())
        {
            context.StorageProtectionEvents.Add(
                CreateEvent(StorageProtectionEventType.StateChanged, DateTimeOffset.UtcNow, "STATE"));
            await context.SaveChangesAsync();
        }

        var store = new StorageProtectionEventStore(factory);

        Assert.Null(await store.GetLatestRejectionAsync(CancellationToken.None));
    }

    [Fact]
    public async Task CleanupFactStore_AssemblesFactsFromStorageObjectsTransfersAndArchiveCopies()
    {
        var factory = CreateFactory();
        var now = DateTimeOffset.UtcNow;
        var candidateId = Guid.NewGuid();
        var archivedFieldId = Guid.NewGuid();
        var missingId = Guid.NewGuid();
        var volumeId = Guid.NewGuid();
        await using (var context = await factory.CreateDbContextAsync())
        {
            context.DicomObjects.AddRange(
                new DicomObject { Id = candidateId, SopInstanceUid = "1.2.3.1" },
                new DicomObject { Id = archivedFieldId, SopInstanceUid = "1.2.3.2" },
                new DicomObject { Id = missingId, SopInstanceUid = "1.2.3.3" });
            context.StorageObjects.AddRange(
                new StorageObject
                {
                    Id = Guid.NewGuid(),
                    ObjectId = candidateId,
                    LocalPath = "a.dcm",
                    LocalSize = 100,
                    ChecksumValue = "A",
                    LocalStorageStatus = LocalStorageStatus.Persisted,
                    ArchiveStatus = ArchiveStatus.NotArchived,
                    LocalCreatedAt = now.AddDays(-100),
                },
                new StorageObject
                {
                    Id = Guid.NewGuid(),
                    ObjectId = archivedFieldId,
                    LocalPath = "b.dcm",
                    LocalSize = 200,
                    ChecksumValue = "B",
                    LocalStorageStatus = LocalStorageStatus.Persisted,
                    ArchiveStatus = ArchiveStatus.Archived,
                    LocalCreatedAt = now.AddDays(-100),
                    ArchiveVerifiedAt = now.AddDays(-1),
                },
                new StorageObject
                {
                    Id = Guid.NewGuid(),
                    ObjectId = missingId,
                    LocalPath = "c.dcm",
                    LocalSize = 300,
                    ChecksumValue = "C",
                    LocalStorageStatus = LocalStorageStatus.Missing,
                    ArchiveStatus = ArchiveStatus.NotArchived,
                    LocalCreatedAt = now.AddDays(-100),
                });
            context.TransferJobs.AddRange(
                new TransferJob { Id = Guid.NewGuid(), ObjectId = candidateId, DestinationId = Guid.NewGuid(), Status = TransferJobStatus.Delivered },
                new TransferJob { Id = Guid.NewGuid(), ObjectId = archivedFieldId, DestinationId = Guid.NewGuid(), Status = TransferJobStatus.Pending });
            context.ArchiveCopies.Add(new ArchiveCopy
            {
                Id = Guid.NewGuid(),
                ObjectId = candidateId,
                VolumeId = volumeId,
                RemotePath = "remote/a.dcm",
                Size = 100,
                Checksum = "A",
                Status = ArchiveCopyStatus.Verified,
                VerifiedAt = now.AddHours(-1),
            });
            await context.SaveChangesAsync();
        }

        var store = new CleanupFactStore(factory);
        var facts = (await store.GetFactsAsync(CancellationToken.None)).ToDictionary(item => item.ObjectId);

        Assert.Equal(3, facts.Count);
        Assert.Equal("1.2.3.1", facts[candidateId].SopInstanceUid);
        Assert.True(facts[candidateId].HasVerifiedArchive);
        Assert.Equal([TransferJobStatus.Delivered], facts[candidateId].TransferStatuses);
        Assert.True(facts[archivedFieldId].HasVerifiedArchive);
        Assert.Equal([TransferJobStatus.Pending], facts[archivedFieldId].TransferStatuses);
        Assert.False(facts[missingId].HasVerifiedArchive);
        Assert.Empty(facts[missingId].TransferStatuses);
        Assert.Equal(LocalStorageStatus.Missing, facts[missingId].LocalStorageStatus);
    }

    private static StorageProtectionEvent CreateEvent(
        StorageProtectionEventType eventType,
        DateTimeOffset occurredAt,
        string reasonCode)
        => new()
        {
            Id = Guid.NewGuid(),
            EventType = eventType,
            ReasonCode = reasonCode,
            OccurredAt = occurredAt,
            CapacityBytes = 1000,
            FreeBytes = 500,
        };

    private static TestDbContextFactory CreateFactory()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new TestDbContextFactory(options);
    }

    private sealed class TestDbContextFactory : IDbContextFactory<GatewayDbContext>
    {
        private readonly DbContextOptions<GatewayDbContext> _options;

        public TestDbContextFactory(DbContextOptions<GatewayDbContext> options) => _options = options;

        public GatewayDbContext CreateDbContext() => new(_options);

        public Task<GatewayDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }

    private sealed class FakeAuditEventWriter : IAuditEventWriter
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
