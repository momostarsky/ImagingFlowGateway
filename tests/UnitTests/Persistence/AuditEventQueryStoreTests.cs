using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class AuditEventQueryStoreTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new AuditEventQueryStore(null!));
    }

    [Fact]
    public async Task QueryAsync_ReturnsEmpty_WhenNoEvents()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new AuditEventQueryStore(database);

        var result = await store.QueryAsync(
            new AuditEventQuery(null, null, null, null, null, null, 50, 0),
            CancellationToken.None);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.Total);
    }

    [Fact]
    public async Task QueryAsync_OrdersByTimestampDescending_AndPagesWithTotal()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var firstId = await SeedEventAsync(database, "admin", "node.create", "node:1", BaseTime.AddMinutes(1), AuditOutcome.Success);
        var secondId = await SeedEventAsync(database, "operator", "route.update", "route:1", BaseTime.AddMinutes(2), AuditOutcome.Success);
        var thirdId = await SeedEventAsync(database, "auditor", "node.delete", "node:2", BaseTime.AddMinutes(3), AuditOutcome.Denied);
        var store = new AuditEventQueryStore(database);

        var all = await store.QueryAsync(
            new AuditEventQuery(null, null, null, null, null, null, 50, 0),
            CancellationToken.None);
        Assert.Equal(3, all.Total);
        Assert.Equal([thirdId, secondId, firstId], all.Items.Select(item => item.Id));

        var page = await store.QueryAsync(
            new AuditEventQuery(null, null, null, null, null, null, 1, 1),
            CancellationToken.None);
        Assert.Equal(3, page.Total);
        Assert.Equal([secondId], page.Items.Select(item => item.Id));

        var beyond = await store.QueryAsync(
            new AuditEventQuery(null, null, null, null, null, null, 10, 50),
            CancellationToken.None);
        Assert.Equal(3, beyond.Total);
        Assert.Empty(beyond.Items);
    }

    [Fact]
    public async Task QueryAsync_FiltersByAllCriteria()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var matchingId = await SeedEventAsync(database, "admin", "node.create", "node:1", BaseTime.AddMinutes(5), AuditOutcome.Success);
        await SeedEventAsync(database, "admin", "node.create", "node:1", BaseTime.AddMinutes(-5), AuditOutcome.Success);
        await SeedEventAsync(database, "admin", "node.create", "node:1", BaseTime.AddMinutes(5), AuditOutcome.Failure);
        await SeedEventAsync(database, "operator", "node.create", "node:1", BaseTime.AddMinutes(5), AuditOutcome.Success);
        await SeedEventAsync(database, "admin", "route.create", "node:1", BaseTime.AddMinutes(5), AuditOutcome.Success);
        await SeedEventAsync(database, "admin", "node.create", "node:2", BaseTime.AddMinutes(5), AuditOutcome.Success);
        var store = new AuditEventQueryStore(database);

        var filtered = await store.QueryAsync(
            new AuditEventQuery(
                BaseTime,
                BaseTime.AddMinutes(10),
                "admin",
                "node.create",
                "node:1",
                AuditOutcome.Success,
                50,
                0),
            CancellationToken.None);

        Assert.Equal(1, filtered.Total);
        Assert.Equal(matchingId, Assert.Single(filtered.Items).Id);

        var byRange = await store.QueryAsync(
            new AuditEventQuery(
                BaseTime,
                BaseTime.AddMinutes(10),
                null,
                null,
                null,
                null,
                50,
                0),
            CancellationToken.None);
        Assert.Equal(5, byRange.Total);

        var byOutcome = await store.QueryAsync(
            new AuditEventQuery(null, null, null, null, null, AuditOutcome.Failure, 50, 0),
            CancellationToken.None);
        Assert.Equal(1, byOutcome.Total);
        Assert.Equal("admin", Assert.Single(byOutcome.Items).Actor);
    }

    [Fact]
    public async Task QueryAsync_SupportsSortFieldsAndDirections()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var alphaId = await SeedEventAsync(database, "zeta", "alpha", "res:1", BaseTime.AddMinutes(1), AuditOutcome.Success);
        var betaId = await SeedEventAsync(database, "alpha", "zeta", "res:2", BaseTime.AddMinutes(2), AuditOutcome.Failure);
        var gammaId = await SeedEventAsync(database, "beta", "beta", "res:3", BaseTime.AddMinutes(3), AuditOutcome.Denied);
        var store = new AuditEventQueryStore(database);

        var byActor = await store.QueryAsync(
            new AuditEventQuery(
                null,
                null,
                null,
                null,
                null,
                null,
                50,
                0,
                AuditEventSortField.Actor,
                SortDescending: false),
            CancellationToken.None);
        Assert.Equal([betaId, gammaId, alphaId], byActor.Items.Select(item => item.Id));

        var byAction = await store.QueryAsync(
            new AuditEventQuery(
                null,
                null,
                null,
                null,
                null,
                null,
                50,
                0,
                AuditEventSortField.Action,
                SortDescending: true),
            CancellationToken.None);
        Assert.Equal([betaId, gammaId, alphaId], byAction.Items.Select(item => item.Id));

        var byTimeAscending = await store.QueryAsync(
            new AuditEventQuery(
                null,
                null,
                null,
                null,
                null,
                null,
                50,
                0,
                AuditEventSortField.Timestamp,
                SortDescending: false),
            CancellationToken.None);
        Assert.Equal([alphaId, betaId, gammaId], byTimeAscending.Items.Select(item => item.Id));

        var byIdDescending = await store.QueryAsync(
            new AuditEventQuery(
                null,
                null,
                null,
                null,
                null,
                null,
                50,
                0,
                AuditEventSortField.Id,
                SortDescending: true),
            CancellationToken.None);
        var expectedIdOrder = new[] { alphaId, betaId, gammaId }.OrderByDescending(id => id).ToArray();
        Assert.Equal(expectedIdOrder, byIdDescending.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task QueryAsync_MapsAllRecordFields()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var id = await SeedEventAsync(database, "auditor", "audit.read", "audit:*", BaseTime, AuditOutcome.Denied);
        var store = new AuditEventQueryStore(database);

        var result = await store.QueryAsync(
            new AuditEventQuery(null, null, null, null, null, null, 50, 0),
            CancellationToken.None);

        var record = Assert.Single(result.Items);
        Assert.Equal(id, record.Id);
        Assert.Equal("auditor", record.Actor);
        Assert.Equal("audit.read", record.Action);
        Assert.Equal("audit:*", record.Resource);
        Assert.Equal(BaseTime, record.Timestamp);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(201, 0)]
    [InlineData(10, -1)]
    public async Task QueryAsync_Throws_ForInvalidLimitOrOffset(int limit, int offset)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new AuditEventQueryStore(database);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.QueryAsync(
            new AuditEventQuery(null, null, null, null, null, null, limit, offset),
            CancellationToken.None));
    }

    [Fact]
    public async Task QueryAsync_Throws_ForNullQuery()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new AuditEventQueryStore(database);

        await Assert.ThrowsAsync<ArgumentNullException>(() => store.QueryAsync(null!, CancellationToken.None));
    }

    private static async Task<Guid> SeedEventAsync(
        CStorePersistenceTests.InMemoryGatewayDatabase database,
        string actor,
        string action,
        string resource,
        DateTimeOffset timestamp,
        AuditOutcome outcome)
    {
        var id = Guid.NewGuid();
        await using var context = database.CreateDbContext();
        context.AuditEvents.Add(new AuditEvent
        {
            Id = id,
            Actor = actor,
            Action = action,
            Resource = resource,
            Timestamp = timestamp,
            Outcome = outcome,
        });
        await context.SaveChangesAsync();
        return id;
    }
}
