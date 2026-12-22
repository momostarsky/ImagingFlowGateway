using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class TransferJobQueryStoreTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new TransferJobQueryStore(null!));
    }

    [Fact]
    public async Task ListAsync_ReturnsEmpty_WhenNoJobs()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new TransferJobQueryStore(database);

        var result = await store.ListAsync(new TransferJobQuery(null, null, null, 50, 0), CancellationToken.None);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.TotalCount);
    }

    [Fact]
    public async Task ListAsync_FiltersAndOrdersByCreatedAtDescending_AndPagesWithTotal()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var destinationA = Guid.NewGuid();
        var destinationB = Guid.NewGuid();
        var objectA = Guid.NewGuid();
        var objectB = Guid.NewGuid();
        var job1 = await SeedJobAsync(database, objectA, destinationA, TransferJobStatus.Pending, BaseTime.AddMinutes(1));
        var job2 = await SeedJobAsync(database, objectB, destinationA, TransferJobStatus.Pending, BaseTime.AddMinutes(2));
        var job3 = await SeedJobAsync(database, objectA, destinationB, TransferJobStatus.RetryWait, BaseTime.AddMinutes(3));
        var store = new TransferJobQueryStore(database);

        var all = await store.ListAsync(new TransferJobQuery(null, null, null, 50, 0), CancellationToken.None);
        Assert.Equal(3, all.TotalCount);
        Assert.Equal([job3, job2, job1], all.Items.Select(item => item.Id));

        var page = await store.ListAsync(new TransferJobQuery(null, null, null, 1, 1), CancellationToken.None);
        Assert.Equal(3, page.TotalCount);
        Assert.Equal([job2], page.Items.Select(item => item.Id));

        var pending = await store.ListAsync(
            new TransferJobQuery(TransferJobStatus.Pending, null, null, 50, 0),
            CancellationToken.None);
        Assert.Equal(2, pending.TotalCount);
        Assert.Equal([job2, job1], pending.Items.Select(item => item.Id));

        var destinationFiltered = await store.ListAsync(
            new TransferJobQuery(null, destinationA, null, 50, 0),
            CancellationToken.None);
        Assert.Equal([job2, job1], destinationFiltered.Items.Select(item => item.Id));

        var objectFiltered = await store.ListAsync(
            new TransferJobQuery(TransferJobStatus.RetryWait, null, objectA, 50, 0),
            CancellationToken.None);
        Assert.Equal([job3], objectFiltered.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task ListAsync_SupportsSortFieldsAndDirections()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var destination = Guid.NewGuid();
        var objectId = Guid.NewGuid();
        var job1 = await SeedJobAsync(database, objectId, destination, TransferJobStatus.Pending, BaseTime.AddMinutes(1));
        var job2 = await SeedJobAsync(database, objectId, destination, TransferJobStatus.RetryWait, BaseTime.AddMinutes(3));
        var job3 = await SeedJobAsync(database, objectId, destination, TransferJobStatus.Delivered, BaseTime.AddMinutes(2));
        await using (var context = database.CreateDbContext())
        {
            var changedAt = new Dictionary<Guid, DateTimeOffset>
            {
                [job1] = BaseTime.AddMinutes(9),
                [job2] = BaseTime.AddMinutes(7),
                [job3] = BaseTime.AddMinutes(8),
            };
            foreach (var job in context.TransferJobs.Where(entry => changedAt.Keys.Contains(entry.Id)))
            {
                job.StatusChangedAt = changedAt[job.Id];
            }

            await context.SaveChangesAsync();
        }

        var store = new TransferJobQueryStore(database);

        var byCreatedAscending = await store.ListAsync(
            new TransferJobQuery(null, null, null, 50, 0, TransferJobSortField.CreatedAt, SortDescending: false),
            CancellationToken.None);
        Assert.Equal([job1, job3, job2], byCreatedAscending.Items.Select(item => item.Id));

        var byStatusChangedAscending = await store.ListAsync(
            new TransferJobQuery(null, null, null, 50, 0, TransferJobSortField.StatusChangedAt, SortDescending: false),
            CancellationToken.None);
        Assert.Equal(3, byStatusChangedAscending.TotalCount);
        Assert.Equal([job2, job3, job1], byStatusChangedAscending.Items.Select(item => item.Id));

        var byIdAscending = await store.ListAsync(
            new TransferJobQuery(null, null, null, 50, 0, TransferJobSortField.Id, SortDescending: false),
            CancellationToken.None);
        Assert.Equal(new[] { job1, job2, job3 }.OrderBy(id => id), byIdAscending.Items.Select(item => item.Id));

        var byIdDescending = await store.ListAsync(
            new TransferJobQuery(null, null, null, 2, 1, TransferJobSortField.Id, SortDescending: true),
            CancellationToken.None);
        Assert.Equal(new[] { job1, job2, job3 }.OrderByDescending(id => id).Skip(1).Take(2), byIdDescending.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task ListAsync_ComputesPaused_OnlyForPendingAndRetryWaitSettings()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var destination = Guid.NewGuid();
        var objectId = Guid.NewGuid();
        var pausedPending = await SeedJobAsync(database, objectId, destination, TransferJobStatus.Pending, BaseTime.AddMinutes(1));
        var unpausedPending = await SeedJobAsync(database, objectId, destination, TransferJobStatus.Pending, BaseTime.AddMinutes(2));
        var pausedRetry = await SeedJobAsync(database, objectId, destination, TransferJobStatus.RetryWait, BaseTime.AddMinutes(3));
        var pausedDelivered = await SeedJobAsync(database, objectId, destination, TransferJobStatus.Delivered, BaseTime.AddMinutes(4));
        await using (var context = database.CreateDbContext())
        {
            context.SystemSettings.AddRange(
                new SystemSetting
                {
                    Key = TransferJobPauseKeys.ForJob(pausedPending),
                    Value = TransferJobPauseKeys.PausedValue,
                    UpdatedAt = BaseTime,
                },
                new SystemSetting
                {
                    Key = TransferJobPauseKeys.ForJob(pausedRetry),
                    Value = TransferJobPauseKeys.PausedValue,
                    UpdatedAt = BaseTime,
                },
                new SystemSetting
                {
                    Key = TransferJobPauseKeys.ForJob(pausedDelivered),
                    Value = TransferJobPauseKeys.PausedValue,
                    UpdatedAt = BaseTime,
                });
            await context.SaveChangesAsync();
        }

        var store = new TransferJobQueryStore(database);
        var all = await store.ListAsync(new TransferJobQuery(null, null, null, 50, 0), CancellationToken.None);
        var pausedById = all.Items.ToDictionary(item => item.Id, item => item.Paused);

        Assert.True(pausedById[pausedPending]);
        Assert.False(pausedById[unpausedPending]);
        Assert.True(pausedById[pausedRetry]);
        Assert.False(pausedById[pausedDelivered]);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(201, 0)]
    [InlineData(10, -1)]
    public async Task ListAsync_Throws_ForOutOfRangePagination(int limit, int offset)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new TransferJobQueryStore(database);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => store.ListAsync(new TransferJobQuery(null, null, null, limit, offset), CancellationToken.None));
    }

    [Fact]
    public async Task GetAsync_ReturnsNull_WhenJobMissing()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new TransferJobQueryStore(database);

        var details = await store.GetAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Null(details);
    }

    [Fact]
    public async Task GetAsync_ReturnsJobDetailsSummariesAndOrderedAttemptHistory()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var objectId = Guid.NewGuid();
        var nodeId = Guid.NewGuid();
        var routeRuleId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        await using (var context = database.CreateDbContext())
        {
            context.DicomObjects.Add(new DicomObject
            {
                Id = objectId,
                SopInstanceUid = "1.2.840.1.1",
                SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
                StudyUid = "1.2.3",
                SeriesUid = "1.2.3.4",
                Modality = "CT",
                FilePath = "spool/objects/aa/bb/x.dcm",
                Size = 4096,
                Checksum = "SHA256",
                SourceAeTitle = "SCU",
                ReceivedAt = BaseTime.AddHours(-1),
            });
            context.DicomNodes.Add(new DicomNode
            {
                Id = nodeId,
                Name = "PACS",
                AeTitle = "PACS",
                Host = "10.0.0.5",
                Port = 11112,
                Role = DicomNodeRole.Remote,
                Enabled = false,
            });
            context.TransferJobs.Add(new TransferJob
            {
                Id = jobId,
                ObjectId = objectId,
                DestinationId = nodeId,
                Status = TransferJobStatus.RetryWait,
                Attempts = 2,
                NextRetryAt = BaseTime.AddMinutes(5),
                LastErrorCode = "C_STORE_TIMEOUT",
                LastErrorMessage = "timeout",
                StatusChangedAt = BaseTime.AddMinutes(-1),
                CreatedAt = BaseTime.AddMinutes(-10),
                RouteRuleId = routeRuleId,
                RouteSnapshotHash = "HASH123",
            });
            context.TransferAttempts.AddRange(
                new TransferAttempt
                {
                    JobId = jobId,
                    Result = TransferAttemptResult.Failure,
                    ErrorCode = "C_STORE_TIMEOUT",
                    ErrorMessage = "second",
                    StartedAt = BaseTime.AddMinutes(-2),
                    EndedAt = BaseTime.AddMinutes(-1),
                },
                new TransferAttempt
                {
                    JobId = jobId,
                    Result = TransferAttemptResult.Unknown,
                    ErrorCode = "ASSOCIATION_ABORTED",
                    ErrorMessage = "first",
                    StartedAt = BaseTime.AddMinutes(-8),
                    EndedAt = BaseTime.AddMinutes(-7),
                });
            context.SystemSettings.Add(new SystemSetting
            {
                Key = TransferJobPauseKeys.ForJob(jobId),
                Value = TransferJobPauseKeys.PausedValue,
                UpdatedAt = BaseTime,
            });
            await context.SaveChangesAsync();
        }

        var store = new TransferJobQueryStore(database);
        var details = await store.GetAsync(jobId, CancellationToken.None);

        Assert.NotNull(details);
        Assert.Equal(jobId, details.Id);
        Assert.Equal(objectId, details.ObjectId);
        Assert.Equal(nodeId, details.DestinationId);
        Assert.Equal(TransferJobStatus.RetryWait, details.Status);
        Assert.Equal(2, details.Attempts);
        Assert.Equal(BaseTime.AddMinutes(5), details.NextRetryAt);
        Assert.Equal("C_STORE_TIMEOUT", details.LastErrorCode);
        Assert.Equal("timeout", details.LastErrorMessage);
        Assert.True(details.Paused);
        Assert.Equal(BaseTime.AddMinutes(-1), details.StatusChangedAt);
        Assert.Equal(BaseTime.AddMinutes(-10), details.CreatedAt);

        Assert.NotNull(details.DicomObject);
        Assert.Equal("1.2.840.1.1", details.DicomObject.SopInstanceUid);
        Assert.Equal("CT", details.DicomObject.Modality);
        Assert.Equal(4096, details.DicomObject.Size);
        Assert.Equal("SHA256", details.DicomObject.Checksum);

        Assert.NotNull(details.Destination);
        Assert.Equal("PACS", details.Destination.Name);
        Assert.Equal("10.0.0.5", details.Destination.Host);
        Assert.Equal(11112, details.Destination.Port);
        Assert.False(details.Destination.Enabled);

        Assert.Equal(routeRuleId, details.Routing.RouteRuleId);
        Assert.Equal("HASH123", details.Routing.RouteSnapshotHash);

        Assert.Equal(2, details.AttemptHistory.Count);
        Assert.Equal("first", details.AttemptHistory[0].ErrorMessage);
        Assert.Equal("second", details.AttemptHistory[1].ErrorMessage);
        Assert.Equal(TransferAttemptResult.Unknown, details.AttemptHistory[0].Result);
        Assert.Equal(BaseTime.AddMinutes(-7), details.AttemptHistory[0].EndedAt);
    }

    [Fact]
    public async Task GetAsync_ToleratesMissingObjectDestinationAndAttempts()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(
            database,
            Guid.NewGuid(),
            Guid.NewGuid(),
            TransferJobStatus.Pending,
            BaseTime);
        var store = new TransferJobQueryStore(database);

        var details = await store.GetAsync(jobId, CancellationToken.None);

        Assert.NotNull(details);
        Assert.Null(details.DicomObject);
        Assert.Null(details.Destination);
        Assert.Empty(details.AttemptHistory);
        Assert.False(details.Paused);
        Assert.Null(details.Routing.RouteRuleId);
        Assert.Null(details.Routing.RouteSnapshotHash);
    }

    private static async Task<Guid> SeedJobAsync(
        CStorePersistenceTests.InMemoryGatewayDatabase database,
        Guid objectId,
        Guid destinationId,
        TransferJobStatus status,
        DateTimeOffset createdAt)
    {
        var jobId = Guid.NewGuid();
        await using var context = database.CreateDbContext();
        context.TransferJobs.Add(new TransferJob
        {
            Id = jobId,
            ObjectId = objectId,
            DestinationId = destinationId,
            Status = status,
            Attempts = 1,
            CreatedAt = createdAt,
            StatusChangedAt = createdAt,
            LastErrorCode = "ERR",
            LastErrorMessage = "message",
        });
        await context.SaveChangesAsync();
        return jobId;
    }
}
