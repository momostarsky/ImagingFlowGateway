using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class JobPauseStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 11, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new JobPauseStore(null!));
    }

    [Fact]
    public async Task PauseAsync_ReturnsNotFound_WhenJobMissing()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new JobPauseStore(database);

        var outcome = await store.PauseAsync(Guid.NewGuid(), "alice", Now, CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.NotFound, outcome);
        await using var context = database.CreateDbContext();
        Assert.Equal(0, await context.SystemSettings.CountAsync());
        Assert.Equal(0, await context.AuditEvents.CountAsync());
    }

    [Theory]
    [InlineData(TransferJobStatus.InProgress)]
    [InlineData(TransferJobStatus.Delivered)]
    [InlineData(TransferJobStatus.Failed)]
    [InlineData(TransferJobStatus.DeadLetter)]
    [InlineData(TransferJobStatus.Unknown)]
    [InlineData(TransferJobStatus.Cancelled)]
    public async Task PauseAsync_ReturnsInvalidState_ForNonPauseableStatus(TransferJobStatus status)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, status);
        var store = new JobPauseStore(database);

        var outcome = await store.PauseAsync(jobId, "alice", Now, CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.InvalidState, outcome);
        await using var context = database.CreateDbContext();
        Assert.Equal(0, await context.SystemSettings.CountAsync());
        Assert.Equal(0, await context.AuditEvents.CountAsync());
        Assert.Equal(status, (await context.TransferJobs.SingleAsync()).Status);
    }

    [Theory]
    [InlineData(TransferJobStatus.Pending)]
    [InlineData(TransferJobStatus.RetryWait)]
    public async Task PauseAsync_WritesPauseSettingAndAudit_WithoutChangingStatus(TransferJobStatus status)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, status);
        var store = new JobPauseStore(database);

        var outcome = await store.PauseAsync(jobId, "  alice  ", Now, CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.Success, outcome);
        await using var context = database.CreateDbContext();
        var job = await context.TransferJobs.SingleAsync();
        Assert.Equal(status, job.Status);
        var setting = await context.SystemSettings.SingleAsync();
        Assert.Equal(TransferJobPauseKeys.ForJob(jobId), setting.Key);
        Assert.Equal(TransferJobPauseKeys.PausedValue, setting.Value);
        Assert.Equal(Now, setting.UpdatedAt);
        var audit = await context.AuditEvents.SingleAsync();
        Assert.Equal("alice", audit.Actor);
        Assert.Equal(TransferJobOperationAuditActions.Paused, audit.Action);
        Assert.Equal($"transfer_job:{jobId:D}", audit.Resource);
        Assert.Equal(Now, audit.Timestamp);
        Assert.Equal(AuditOutcome.Success, audit.Outcome);
    }

    [Fact]
    public async Task PauseAsync_IsIdempotent_WhenAlreadyPaused()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, TransferJobStatus.Pending);
        var store = new JobPauseStore(database);

        var first = await store.PauseAsync(jobId, "alice", Now, CancellationToken.None);
        var second = await store.PauseAsync(jobId, "bob", Now.AddSeconds(1), CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.Success, first);
        Assert.Equal(TransferJobOperationOutcome.Idempotent, second);
        await using var context = database.CreateDbContext();
        Assert.Equal(1, await context.SystemSettings.CountAsync());
        var audit = await context.AuditEvents.SingleAsync();
        Assert.Equal("alice", audit.Actor);
        Assert.Equal(Now, audit.Timestamp);
    }

    [Fact]
    public async Task ResumeAsync_ReturnsNotFound_WhenJobMissing()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new JobPauseStore(database);

        var outcome = await store.ResumeAsync(Guid.NewGuid(), "alice", Now, CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.NotFound, outcome);
    }

    [Theory]
    [InlineData(TransferJobStatus.InProgress)]
    [InlineData(TransferJobStatus.DeadLetter)]
    [InlineData(TransferJobStatus.Cancelled)]
    public async Task ResumeAsync_ReturnsInvalidState_ForNonPauseableStatus(TransferJobStatus status)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, status, paused: true);
        var store = new JobPauseStore(database);

        var outcome = await store.ResumeAsync(jobId, "alice", Now, CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.InvalidState, outcome);
        await using var context = database.CreateDbContext();
        Assert.Equal(1, await context.SystemSettings.CountAsync());
        Assert.Equal(0, await context.AuditEvents.CountAsync());
    }

    [Fact]
    public async Task ResumeAsync_IsIdempotent_WhenNotPaused()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, TransferJobStatus.Pending);
        var store = new JobPauseStore(database);

        var outcome = await store.ResumeAsync(jobId, "alice", Now, CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.Idempotent, outcome);
        await using var context = database.CreateDbContext();
        Assert.Equal(0, await context.SystemSettings.CountAsync());
        Assert.Equal(0, await context.AuditEvents.CountAsync());
    }

    [Fact]
    public async Task ResumeAsync_RemovesPauseSettingAndWritesAudit()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, TransferJobStatus.RetryWait, paused: true);
        var store = new JobPauseStore(database);

        var outcome = await store.ResumeAsync(jobId, " bob ", Now, CancellationToken.None);

        Assert.Equal(TransferJobOperationOutcome.Success, outcome);
        await using var context = database.CreateDbContext();
        Assert.Equal(0, await context.SystemSettings.CountAsync());
        var audit = await context.AuditEvents.SingleAsync();
        Assert.Equal("bob", audit.Actor);
        Assert.Equal(TransferJobOperationAuditActions.Resumed, audit.Action);
        Assert.Equal($"transfer_job:{jobId:D}", audit.Resource);
        Assert.Equal(Now, audit.Timestamp);
        Assert.Equal(AuditOutcome.Success, audit.Outcome);
    }

    [Fact]
    public async Task ClearAsync_RemovesPauseSettingWithoutAudit_AndIsNoOpWhenAbsent()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, TransferJobStatus.Pending, paused: true);
        var store = new JobPauseStore(database);

        await store.ClearAsync(jobId, CancellationToken.None);
        await store.ClearAsync(jobId, CancellationToken.None);

        await using var context = database.CreateDbContext();
        Assert.Equal(0, await context.SystemSettings.CountAsync());
        Assert.Equal(0, await context.AuditEvents.CountAsync());
    }

    [Fact]
    public async Task PauseClearPause_AllowsPausingAgainAfterClear()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, TransferJobStatus.Pending);
        var store = new JobPauseStore(database);

        Assert.Equal(TransferJobOperationOutcome.Success, await store.PauseAsync(jobId, "alice", Now, CancellationToken.None));
        await store.ClearAsync(jobId, CancellationToken.None);
        Assert.Equal(
            TransferJobOperationOutcome.Success,
            await store.PauseAsync(jobId, "alice", Now.AddMinutes(1), CancellationToken.None));

        await using var context = database.CreateDbContext();
        Assert.Equal(1, await context.SystemSettings.CountAsync());
        Assert.Equal(2, await context.AuditEvents.CountAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task PauseResume_Throw_ForBlankActor(string? actor)
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var jobId = await SeedJobAsync(database, TransferJobStatus.Pending);
        var store = new JobPauseStore(database);

        await Assert.ThrowsAsync<ArgumentException>(
            () => store.PauseAsync(jobId, actor!, Now, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(
            () => store.ResumeAsync(jobId, actor!, Now, CancellationToken.None));
    }

    private static async Task<Guid> SeedJobAsync(
        CStorePersistenceTests.InMemoryGatewayDatabase database,
        TransferJobStatus status,
        bool paused = false)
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
            ReceivedAt = Now.AddHours(-1),
        });
        context.TransferJobs.Add(new TransferJob
        {
            Id = jobId,
            ObjectId = objectId,
            DestinationId = nodeId,
            Status = status,
            StatusChangedAt = Now.AddHours(-1),
            CreatedAt = Now.AddHours(-1),
        });
        if (paused)
        {
            context.SystemSettings.Add(new SystemSetting
            {
                Key = TransferJobPauseKeys.ForJob(jobId),
                Value = TransferJobPauseKeys.PausedValue,
                UpdatedAt = Now.AddMinutes(-1),
            });
        }

        await context.SaveChangesAsync();
        return jobId;
    }
}
