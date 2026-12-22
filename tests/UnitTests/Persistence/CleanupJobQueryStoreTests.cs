using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class CleanupJobQueryStoreTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new CleanupJobStore(null!));
    }

    [Fact]
    public async Task QueryAsync_ReturnsEmpty_WhenNoJobs()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new CleanupJobStore(database);

        var result = await store.QueryAsync(
            new CleanupJobQuery(CleanupJobQueryLimits.DefaultListLimit, 0),
            CancellationToken.None);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.Total);
    }

    [Fact]
    public async Task QueryAsync_OrdersByStartedAtDescending_AndPagesWithTotal()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new CleanupJobStore(database);
        var first = await store.CreateAsync(
            CleanupJobMode.DryRun,
            1,
            100,
            CleanupJobStatus.Completed,
            BaseTime.AddMinutes(1),
            CancellationToken.None);
        var second = await store.CreateAsync(
            CleanupJobMode.VerifiedCleanup,
            2,
            200,
            CleanupJobStatus.Completed,
            BaseTime.AddMinutes(2),
            CancellationToken.None);
        var third = await store.CreateAsync(
            CleanupJobMode.HighRiskNoArchive,
            3,
            300,
            CleanupJobStatus.Failed,
            BaseTime.AddMinutes(3),
            CancellationToken.None);

        var all = await store.QueryAsync(
            new CleanupJobQuery(CleanupJobQueryLimits.DefaultListLimit, 0),
            CancellationToken.None);
        Assert.Equal(3, all.Total);
        Assert.Equal([third.Id, second.Id, first.Id], all.Items.Select(item => item.Id));
        Assert.Equal(CleanupJobMode.HighRiskNoArchive, all.Items[0].Mode);
        Assert.Equal(3, all.Items[0].CandidateCount);
        Assert.Equal(300, all.Items[0].CandidateBytes);

        var page = await store.QueryAsync(
            new CleanupJobQuery(1, 1),
            CancellationToken.None);
        Assert.Equal(3, page.Total);
        Assert.Equal([second.Id], page.Items.Select(item => item.Id));

        var beyond = await store.QueryAsync(
            new CleanupJobQuery(10, 50),
            CancellationToken.None);
        Assert.Equal(3, beyond.Total);
        Assert.Empty(beyond.Items);
    }

    [Fact]
    public async Task QueryAsync_SupportsSortFieldsAndDirections()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new CleanupJobStore(database);
        var completed = await store.CreateAsync(
            CleanupJobMode.DryRun,
            1,
            100,
            CleanupJobStatus.Completed,
            BaseTime.AddMinutes(2),
            CancellationToken.None);
        var failed = await store.CreateAsync(
            CleanupJobMode.DryRun,
            1,
            100,
            CleanupJobStatus.Failed,
            BaseTime.AddMinutes(3),
            CancellationToken.None);
        var pending = await store.CreateAsync(
            CleanupJobMode.DryRun,
            1,
            100,
            CleanupJobStatus.Pending,
            BaseTime.AddMinutes(1),
            CancellationToken.None);

        var byStartedAscending = await store.QueryAsync(
            new CleanupJobQuery(50, 0, CleanupJobSortField.StartedAt, SortDescending: false),
            CancellationToken.None);
        Assert.Equal([pending.Id, completed.Id, failed.Id], byStartedAscending.Items.Select(item => item.Id));

        var byStatusAscending = await store.QueryAsync(
            new CleanupJobQuery(50, 0, CleanupJobSortField.Status, SortDescending: false),
            CancellationToken.None);
        Assert.Equal(
            [CleanupJobStatus.Pending, CleanupJobStatus.Completed, CleanupJobStatus.Failed],
            byStatusAscending.Items.Select(item => item.Status));

        var byIdAscending = await store.QueryAsync(
            new CleanupJobQuery(50, 0, CleanupJobSortField.Id, SortDescending: false),
            CancellationToken.None);
        Assert.Equal(
            new[] { completed.Id, failed.Id, pending.Id }.OrderBy(id => id),
            byIdAscending.Items.Select(item => item.Id));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(201, 0)]
    [InlineData(10, -1)]
    public async Task QueryAsync_Throws_ForInvalidLimitOrOffset(int limit, int offset)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new CleanupJobStore(database);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => store.QueryAsync(new CleanupJobQuery(limit, offset), CancellationToken.None));
    }

    [Fact]
    public async Task QueryAsync_Throws_ForNullQuery()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new CleanupJobStore(database);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.QueryAsync(null!, CancellationToken.None));
    }
}
