using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class DicomObjectQueryStoreTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new DicomObjectQueryStore(null!));
    }

    [Fact]
    public async Task QueryAsync_ReturnsEmpty_WhenNoObjects()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomObjectQueryStore(database);

        var result = await store.QueryAsync(new DicomObjectQuery(null, 50, 0), CancellationToken.None);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.Total);
    }

    [Fact]
    public async Task QueryAsync_FiltersByRoutingStatus_AndPagesInReceivedOrder()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var firstId = new Guid("00000000-0000-0000-0000-000000000001");
        var secondId = new Guid("00000000-0000-0000-0000-000000000002");
        var routedRuleId = Guid.NewGuid();
        await SeedObjectAsync(database, firstId, BaseTime.AddMinutes(1), RoutingStatus.Routed, routedRuleId, jobCount: 2);
        await SeedObjectAsync(database, secondId, BaseTime.AddMinutes(2), RoutingStatus.Routed, routedRuleId, jobCount: 1);
        await SeedObjectAsync(database, Guid.NewGuid(), BaseTime.AddMinutes(3), RoutingStatus.NoRoute, null);
        var store = new DicomObjectQueryStore(database);

        var all = await store.QueryAsync(new DicomObjectQuery(null, 50, 0), CancellationToken.None);
        Assert.Equal(3, all.Total);
        Assert.Equal(
            [BaseTime.AddMinutes(3), BaseTime.AddMinutes(2), BaseTime.AddMinutes(1)],
            all.Items.Select(item => item.ReceivedAt));

        var routed = await store.QueryAsync(new DicomObjectQuery(RoutingStatus.Routed, 50, 0), CancellationToken.None);
        Assert.Equal(2, routed.Total);
        Assert.Equal([secondId, firstId], routed.Items.Select(item => item.Id));

        var noRoute = await store.QueryAsync(new DicomObjectQuery(RoutingStatus.NoRoute, 50, 0), CancellationToken.None);
        Assert.Equal(1, noRoute.Total);
        Assert.Equal(RoutingStatus.NoRoute, noRoute.Items[0].RoutingStatus);
        Assert.Null(noRoute.Items[0].RouteRuleId);

        var page = await store.QueryAsync(new DicomObjectQuery(RoutingStatus.Routed, 1, 1), CancellationToken.None);
        Assert.Equal(2, page.Total);
        Assert.Equal([firstId], page.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task QueryAsync_SupportsSortFieldsAndDirections()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var lowId = new Guid("00000000-0000-0000-0000-000000000001");
        var midId = new Guid("00000000-0000-0000-0000-000000000002");
        var highId = new Guid("00000000-0000-0000-0000-000000000003");
        await SeedObjectAsync(database, lowId, BaseTime.AddMinutes(1), RoutingStatus.Routed, Guid.NewGuid());
        await SeedObjectAsync(database, midId, BaseTime.AddMinutes(3), RoutingStatus.Routed, Guid.NewGuid());
        await SeedObjectAsync(database, highId, BaseTime.AddMinutes(2), RoutingStatus.Routed, Guid.NewGuid());
        await using (var context = database.CreateDbContext())
        {
            var sizes = new Dictionary<Guid, long> { [lowId] = 300, [midId] = 100, [highId] = 200 };
            foreach (var item in context.DicomObjects.Where(entry => sizes.Keys.Contains(entry.Id)))
            {
                item.Size = sizes[item.Id];
            }

            await context.SaveChangesAsync();
        }

        var store = new DicomObjectQueryStore(database);

        var byTimeAscending = await store.QueryAsync(
            new DicomObjectQuery(null, 50, 0, DicomObjectSortField.ReceivedAt, SortDescending: false),
            CancellationToken.None);
        Assert.Equal([lowId, highId, midId], byTimeAscending.Items.Select(item => item.Id));

        var bySizeAscending = await store.QueryAsync(
            new DicomObjectQuery(null, 2, 1, DicomObjectSortField.SizeBytes, SortDescending: false),
            CancellationToken.None);
        Assert.Equal(3, bySizeAscending.Total);
        Assert.Equal([highId, lowId], bySizeAscending.Items.Select(item => item.Id));

        var bySizeDescending = await store.QueryAsync(
            new DicomObjectQuery(null, 50, 0, DicomObjectSortField.SizeBytes, SortDescending: true),
            CancellationToken.None);
        Assert.Equal([lowId, highId, midId], bySizeDescending.Items.Select(item => item.Id));

        var byIdAscending = await store.QueryAsync(
            new DicomObjectQuery(null, 50, 0, DicomObjectSortField.Id, SortDescending: false),
            CancellationToken.None);
        Assert.Equal([lowId, midId, highId], byIdAscending.Items.Select(item => item.Id));

        var byIdDescending = await store.QueryAsync(
            new DicomObjectQuery(null, 50, 0, DicomObjectSortField.Id, SortDescending: true),
            CancellationToken.None);
        Assert.Equal([highId, midId, lowId], byIdDescending.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task QueryAsync_IncludesStorageStateAndJobCountInSummary()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var objectId = Guid.NewGuid();
        var ruleId = Guid.NewGuid();
        await SeedObjectAsync(
            database,
            objectId,
            BaseTime,
            RoutingStatus.Routed,
            ruleId,
            LocalStorageStatus.Persisted,
            ArchiveStatus.Archived,
            jobCount: 3);
        var store = new DicomObjectQueryStore(database);

        var result = await store.QueryAsync(new DicomObjectQuery(null, 50, 0), CancellationToken.None);

        var summary = Assert.Single(result.Items);
        Assert.Equal(objectId, summary.Id);
        Assert.Equal("SOP-1", summary.SopInstanceUid);
        Assert.Equal("1.2.840.10008.5.1.4.1.1.7", summary.SopClassUid);
        Assert.Equal("STUDY-1", summary.StudyUid);
        Assert.Equal("SERIES-1", summary.SeriesUid);
        Assert.Equal("CT", summary.Modality);
        Assert.Equal(1024, summary.SizeBytes);
        Assert.Equal("ABCDEF", summary.Sha256);
        Assert.Equal("SCU", summary.SourceAeTitle);
        Assert.Equal(BaseTime, summary.ReceivedAt);
        Assert.Equal(RoutingStatus.Routed, summary.RoutingStatus);
        Assert.Equal(ruleId, summary.RouteRuleId);
        Assert.Equal(LocalStorageStatus.Persisted, summary.LocalStorageStatus);
        Assert.Equal(ArchiveStatus.Archived, summary.ArchiveStatus);
        Assert.Equal(3, summary.JobCount);
    }

    [Fact]
    public async Task GetAsync_ReturnsSummary_AndNullWhenMissing()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var objectId = Guid.NewGuid();
        await SeedObjectAsync(database, objectId, BaseTime, RoutingStatus.NoRoute, null);
        var store = new DicomObjectQueryStore(database);

        var summary = await store.GetAsync(objectId, CancellationToken.None);

        Assert.NotNull(summary);
        Assert.Equal(objectId, summary!.Id);
        Assert.Equal(RoutingStatus.NoRoute, summary.RoutingStatus);
        Assert.Equal(LocalStorageStatus.Persisted, summary.LocalStorageStatus);
        Assert.Equal(0, summary.JobCount);
        Assert.Null(await store.GetAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(201, 0)]
    [InlineData(10, -1)]
    public async Task QueryAsync_Throws_ForInvalidLimitOrOffset(int limit, int offset)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomObjectQueryStore(database);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => store.QueryAsync(new DicomObjectQuery(null, limit, offset), CancellationToken.None));
    }

    [Fact]
    public async Task QueryAsync_Throws_ForNullQuery()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomObjectQueryStore(database);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.QueryAsync(null!, CancellationToken.None));
    }

    private static async Task SeedObjectAsync(
        CStorePersistenceTests.InMemoryGatewayDatabase database,
        Guid objectId,
        DateTimeOffset receivedAt,
        RoutingStatus routingStatus,
        Guid? routeRuleId,
        LocalStorageStatus storageStatus = LocalStorageStatus.Persisted,
        ArchiveStatus archiveStatus = ArchiveStatus.NotArchived,
        int jobCount = 0)
    {
        await using var context = database.CreateDbContext();
        context.DicomObjects.Add(new DicomObject
        {
            Id = objectId,
            SopInstanceUid = "SOP-1",
            SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
            StudyUid = "STUDY-1",
            SeriesUid = "SERIES-1",
            Modality = "CT",
            FilePath = "spool/objects/ab/cd/x.dcm",
            Size = 1024,
            Checksum = "ABCDEF",
            SourceAeTitle = "SCU",
            ReceivedAt = receivedAt,
            RoutingStatus = routingStatus,
            RouteRuleId = routeRuleId,
        });
        context.StorageObjects.Add(new StorageObject
        {
            Id = Guid.NewGuid(),
            ObjectId = objectId,
            LocalPath = "spool/objects/ab/cd/x.dcm",
            LocalSize = 1024,
            ChecksumValue = "ABCDEF",
            LocalStorageStatus = storageStatus,
            ArchiveStatus = archiveStatus,
            LocalCreatedAt = receivedAt,
        });
        for (var index = 0; index < jobCount; index++)
        {
            context.TransferJobs.Add(new TransferJob
            {
                Id = Guid.NewGuid(),
                ObjectId = objectId,
                DestinationId = Guid.NewGuid(),
                Status = TransferJobStatus.Pending,
                CreatedAt = receivedAt,
                StatusChangedAt = receivedAt,
                RouteRuleId = routeRuleId,
                RouteSnapshotHash = routeRuleId is null ? null : "HASH",
            });
        }

        await context.SaveChangesAsync();
    }
}
