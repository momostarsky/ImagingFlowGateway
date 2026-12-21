using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class TransferJobStoreTests
{
    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new TransferJobStore(null!));
    }

    [Fact]
    public async Task ClaimNextAsync_ReturnsNull_WhenNoJobs()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new TransferJobStore(database);

        var claim = await store.ClaimNextAsync(DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Null(claim);
    }

    [Fact]
    public async Task ClaimNextAsync_ClaimsPendingJob_AndMarksInProgress()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (objectId, nodeId, jobId) = await SeedAsync(database, TransferJobStatus.Pending, null);
        var store = new TransferJobStore(database);

        var claim = await store.ClaimNextAsync(DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.NotNull(claim);
        Assert.Equal(jobId, claim.JobId);
        Assert.Equal(objectId, claim.ObjectId);
        Assert.Equal(nodeId, claim.DestinationId);
        Assert.Equal(0, claim.Attempts);
        Assert.Equal("1.2.3.4", claim.SopInstanceUid);
        Assert.Equal("spool/objects/ab/cd/x.dcm", claim.FilePath);
        Assert.Equal("ABCDEF", claim.Checksum);
        Assert.Equal(1024, claim.SizeBytes);

        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync();
        Assert.Equal(TransferJobStatus.InProgress, job.Status);
    }

    [Fact]
    public async Task ClaimNextAsync_SkipsRetryWaitJob_UntilNextRetryAtReached()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var now = DateTimeOffset.UtcNow;
        await SeedAsync(database, TransferJobStatus.RetryWait, now.AddMinutes(5));
        var store = new TransferJobStore(database);

        var early = await store.ClaimNextAsync(now, CancellationToken.None);
        var due = await store.ClaimNextAsync(now.AddMinutes(6), CancellationToken.None);

        Assert.Null(early);
        Assert.NotNull(due);
    }

    [Fact]
    public async Task ClaimNextAsync_ClaimsRetryWaitJob_WhenNextRetryAtNull()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        await SeedAsync(database, TransferJobStatus.RetryWait, null);
        var store = new TransferJobStore(database);

        var claim = await store.ClaimNextAsync(DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.NotNull(claim);
    }

    [Fact]
    public async Task ClaimNextAsync_SkipsDeliveredAndFailedJobs()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        await SeedAsync(database, TransferJobStatus.Delivered, null);
        await SeedAsync(database, TransferJobStatus.Failed, null);
        var store = new TransferJobStore(database);

        var claim = await store.ClaimNextAsync(DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Null(claim);
    }

    [Fact]
    public async Task CompleteAsync_RecordsAttemptAndAudit_ForDelivered()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (_, _, jobId) = await SeedAsync(database, TransferJobStatus.InProgress, null);
        var store = new TransferJobStore(database);

        await store.CompleteAsync(
            jobId,
            new TransferJobCompletion(TransferJobStatus.Delivered, TransferAttemptResult.Success, null, null, null),
            CancellationToken.None);

        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync();
        Assert.Equal(TransferJobStatus.Delivered, job.Status);
        Assert.Equal(1, job.Attempts);
        Assert.Null(job.NextRetryAt);

        var attempt = await context.TransferAttempts.SingleAsync();
        Assert.Equal(jobId, attempt.JobId);
        Assert.Equal(TransferAttemptResult.Success, attempt.Result);
        Assert.NotNull(attempt.EndedAt);

        var audit = await context.AuditEvents.SingleAsync();
        Assert.Equal("C_STORE_DELIVERED", audit.Action);
        Assert.Equal(AuditOutcome.Success, audit.Outcome);
    }

    [Fact]
    public async Task CompleteAsync_RecordsRetryWait_WithNextRetryAt()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (_, _, jobId) = await SeedAsync(database, TransferJobStatus.InProgress, null);
        var store = new TransferJobStore(database);
        var nextRetry = DateTimeOffset.UtcNow.AddSeconds(15);

        await store.CompleteAsync(
            jobId,
            new TransferJobCompletion(TransferJobStatus.RetryWait, TransferAttemptResult.Failure, "DELIVERY_TIMEOUT", "timed out", nextRetry),
            CancellationToken.None);

        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync();
        Assert.Equal(TransferJobStatus.RetryWait, job.Status);
        Assert.Equal(nextRetry, job.NextRetryAt);

        var attempt = await context.TransferAttempts.SingleAsync();
        Assert.Equal(TransferAttemptResult.Failure, attempt.Result);
        Assert.Equal("DELIVERY_TIMEOUT", attempt.ErrorCode);
        Assert.Equal("timed out", attempt.ErrorMessage);

        var audit = await context.AuditEvents.SingleAsync();
        Assert.Equal("C_STORE_DELIVERY_FAILED", audit.Action);
        Assert.Equal(AuditOutcome.Failure, audit.Outcome);
    }

    [Fact]
    public async Task CompleteAsync_IgnoresUnknownJob()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new TransferJobStore(database);

        await store.CompleteAsync(
            Guid.NewGuid(),
            new TransferJobCompletion(TransferJobStatus.Failed, TransferAttemptResult.Failure, "X", "y", null),
            CancellationToken.None);

        await using var context = database.CreateDbContext();
        Assert.Equal(0, await context.TransferAttempts.CountAsync());
    }

    [Fact]
    public async Task CompleteAsync_Throws_ForNullCompletion()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new TransferJobStore(database);

        await Assert.ThrowsAsync<ArgumentNullException>(() => store.CompleteAsync(Guid.NewGuid(), null!, CancellationToken.None));
    }

    [Fact]
    public async Task GetNodeAsync_ReturnsNode()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (_, nodeId, _) = await SeedAsync(database, TransferJobStatus.Pending, null);
        var store = new TransferJobStore(database);

        var node = await store.GetNodeAsync(nodeId, CancellationToken.None);

        Assert.NotNull(node);
        Assert.Equal("DEST", node.AeTitle);
        Assert.Equal("127.0.0.1", node.Host);
        Assert.Equal(11112, node.Port);
        Assert.True(node.Enabled);
    }

    [Fact]
    public async Task GetNodeAsync_ReturnsNull_WhenMissing()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new TransferJobStore(database);

        Assert.Null(await store.GetNodeAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task GetObjectAsync_ReturnsObject()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var (objectId, _, _) = await SeedAsync(database, TransferJobStatus.Pending, null);
        var store = new TransferJobStore(database);

        var dicomObject = await store.GetObjectAsync(objectId, CancellationToken.None);

        Assert.NotNull(dicomObject);
        Assert.Equal("1.2.3.4", dicomObject.SopInstanceUid);
        Assert.Equal("spool/objects/ab/cd/x.dcm", dicomObject.FilePath);
        Assert.Equal("ABCDEF", dicomObject.Checksum);
        Assert.Equal(1024, dicomObject.SizeBytes);
    }

    [Fact]
    public async Task GetObjectAsync_ReturnsNull_WhenMissing()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new TransferJobStore(database);

        Assert.Null(await store.GetObjectAsync(Guid.NewGuid(), CancellationToken.None));
    }

    private static async Task<(Guid ObjectId, Guid NodeId, Guid JobId)> SeedAsync(
        CStorePersistenceTests.InMemoryGatewayDatabase database,
        TransferJobStatus status,
        DateTimeOffset? nextRetryAt)
    {
        var objectId = Guid.NewGuid();
        var nodeId = Guid.NewGuid();
        var jobId = Guid.NewGuid();

        await using var context = database.CreateDbContext();
        context.DicomNodes.Add(new DicomNode
        {
            Id = nodeId,
            Name = "Destination",
            AeTitle = "DEST",
            Host = "127.0.0.1",
            Port = 11112,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        });
        context.DicomObjects.Add(new DicomObject
        {
            Id = objectId,
            SopInstanceUid = "1.2.3.4",
            SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
            StudyUid = "1.2.3",
            SeriesUid = "1.2.3.1",
            Modality = "CT",
            FilePath = "spool/objects/ab/cd/x.dcm",
            Size = 1024,
            Checksum = "ABCDEF",
            SourceAeTitle = "SCU",
            ReceivedAt = DateTimeOffset.UtcNow,
        });
        context.TransferJobs.Add(new TransferJob
        {
            Id = jobId,
            ObjectId = objectId,
            DestinationId = nodeId,
            Status = status,
            Attempts = 0,
            NextRetryAt = nextRetryAt,
        });
        await context.SaveChangesAsync();

        return (objectId, nodeId, jobId);
    }
}
