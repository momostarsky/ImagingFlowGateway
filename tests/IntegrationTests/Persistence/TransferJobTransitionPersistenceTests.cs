using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Persistence;

public sealed class TransferJobTransitionPersistenceTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    [Fact]
    public async Task ConcurrentTransitions_OnlyOneSucceeds_AndAttemptMatchesStatus()
    {
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var (jobId, objectId, destinationId) = await SeedInProgressJobAsync();
        var store = new TransferJobTransitionStore(new TestContextFactory(CreateContext));
        var occurredAt = TruncateToMicroseconds(DateTimeOffset.UtcNow);

        var delivered = new TransferJobTransitionUpdate(
            jobId,
            TransferJobStatus.InProgress,
            TransferJobStatus.Delivered,
            TransferJobTransitionReasons.DeliverySucceeded,
            "WORKER",
            occurredAt,
            null,
            null,
            null,
            IncrementAttempts: true,
            new TransferJobTransitionAttempt(TransferAttemptResult.Success, null, null, occurredAt, occurredAt),
            TransferJobAuditActions.Delivered,
            AuditOutcome.Success);
        var failed = delivered with
        {
            TargetStatus = TransferJobStatus.Failed,
            ReasonCode = TransferJobTransitionReasons.DeliveryPermanent,
            ErrorCode = "DELIVERY_ERROR",
            ErrorMessage = "concurrent failure",
            Attempt = new TransferJobTransitionAttempt(
                TransferAttemptResult.Failure,
                "DELIVERY_ERROR",
                "concurrent failure",
                occurredAt,
                occurredAt),
            AuditAction = TransferJobAuditActions.DeliveryFailed,
            AuditOutcome = AuditOutcome.Failure,
        };

        var results = await Task.WhenAll(
            store.TryApplyAsync(delivered, CancellationToken.None),
            store.TryApplyAsync(failed, CancellationToken.None));

        Assert.Equal(1, results.Count(applied => applied));

        await using var verification = CreateContext();
        var job = await verification.TransferJobs.SingleAsync(candidate => candidate.Id == jobId);
        Assert.Equal(objectId, job.ObjectId);
        Assert.Equal(destinationId, job.DestinationId);
        Assert.Equal(1, job.Attempts);
        Assert.True(job.Status is TransferJobStatus.Delivered or TransferJobStatus.Failed);
        Assert.Equal(occurredAt, job.StatusChangedAt);

        var attempt = await verification.TransferAttempts.SingleAsync(candidate => candidate.JobId == jobId);
        var audit = await verification.AuditEvents.SingleAsync(
            candidate => candidate.Resource == $"transfer_job:{jobId:D}");
        if (job.Status == TransferJobStatus.Delivered)
        {
            Assert.Equal(TransferAttemptResult.Success, attempt.Result);
            Assert.Equal(TransferJobAuditActions.Delivered, audit.Action);
            Assert.Equal(AuditOutcome.Success, audit.Outcome);
            Assert.Null(job.LastErrorCode);
        }
        else
        {
            Assert.Equal(TransferJobStatus.Failed, job.Status);
            Assert.Equal(TransferAttemptResult.Failure, attempt.Result);
            Assert.Equal("DELIVERY_ERROR", attempt.ErrorCode);
            Assert.Equal(TransferJobAuditActions.DeliveryFailed, audit.Action);
            Assert.Equal(AuditOutcome.Failure, audit.Outcome);
            Assert.Equal("DELIVERY_ERROR", job.LastErrorCode);
        }
    }

    [Fact]
    public async Task TryApplyAsync_PersistsConditionalUpdateAndClearsLease()
    {
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var (jobId, _, _) = await SeedInProgressJobAsync();
        var store = new TransferJobTransitionStore(new TestContextFactory(CreateContext));
        var occurredAt = TruncateToMicroseconds(DateTimeOffset.UtcNow);
        var nextRetryAt = occurredAt.AddMinutes(2);

        var applied = await store.TryApplyAsync(
            new TransferJobTransitionUpdate(
                jobId,
                TransferJobStatus.InProgress,
                TransferJobStatus.RetryWait,
                TransferJobTransitionReasons.DeliveryRetryable,
                "WORKER",
                occurredAt,
                nextRetryAt,
                "DELIVERY_TIMEOUT",
                "timed out",
                IncrementAttempts: true,
                new TransferJobTransitionAttempt(TransferAttemptResult.Failure, "DELIVERY_TIMEOUT", "timed out"),
                TransferJobAuditActions.DeliveryFailed,
                AuditOutcome.Failure),
            CancellationToken.None);

        Assert.True(applied);
        await using var verification = CreateContext();
        var job = await verification.TransferJobs.SingleAsync(candidate => candidate.Id == jobId);
        Assert.Equal(TransferJobStatus.RetryWait, job.Status);
        Assert.Equal(1, job.Attempts);
        Assert.Equal(nextRetryAt, job.NextRetryAt);
        Assert.Equal("DELIVERY_TIMEOUT", job.LastErrorCode);
        Assert.Equal("timed out", job.LastErrorMessage);
        Assert.Null(job.LeaseOwner);
        Assert.Null(job.LeaseExpiresAt);
        Assert.Equal(1, await verification.TransferAttempts.CountAsync(candidate => candidate.JobId == jobId));
        Assert.Equal(
            1,
            await verification.AuditEvents.CountAsync(candidate => candidate.Resource == $"transfer_job:{jobId:D}"));
    }

    private async Task<(Guid JobId, Guid ObjectId, Guid DestinationId)> SeedInProgressJobAsync()
    {
        var nodeId = Guid.NewGuid();
        var objectId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        await using var context = CreateContext();
        context.DicomNodes.Add(new DicomNode
        {
            Id = nodeId,
            Name = "Destination",
            AeTitle = $"D{Guid.NewGuid():N}"[..16],
            Host = "127.0.0.1",
            Port = 11112,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        });
        context.DicomObjects.Add(new DicomObject
        {
            Id = objectId,
            SopInstanceUid = $"1.2.826.0.1.3680043.8.498.{Guid.NewGuid():N}",
            SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
            StudyUid = "1.2.3",
            SeriesUid = "1.2.3.1",
            Modality = "CT",
            FilePath = $"spool/objects/{objectId:N}.dcm",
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
            Status = TransferJobStatus.InProgress,
            Attempts = 0,
            LeaseOwner = "WORKER",
            LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
            StatusChangedAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();
        return (jobId, objectId, nodeId);
    }

    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value)
        => new(value.Ticks - value.Ticks % TimeSpan.TicksPerMicrosecond, value.Offset);

    private sealed class TestContextFactory(Func<GatewayDbContext> createContext) : IDbContextFactory<GatewayDbContext>
    {
        public GatewayDbContext CreateDbContext() => createContext();
    }
}
