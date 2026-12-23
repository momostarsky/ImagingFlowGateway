using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class ObservabilityPersistenceStoreTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private static readonly double[] ExpectedDurations = [0.0, 1.0, 2.5];

    [Fact]
    public async Task AlertStore_TryWrite_SuppressesWithinCooldownAndAllowsOutsideWindow()
    {
        var factory = CreateFactory();
        var store = new AlertStore(factory);
        var first = await store.TryWriteAsync(
            new AlertEventWriteRequest(
                AlertTypes.DeadLetterGrowth,
                AlertDedupKeys.DeadLetterGrowth,
                AlertSeverities.Warning,
                "first",
                BaseTime),
            TimeSpan.FromMinutes(5),
            CancellationToken.None);
        var suppressed = await store.TryWriteAsync(
            new AlertEventWriteRequest(
                AlertTypes.DeadLetterGrowth,
                AlertDedupKeys.DeadLetterGrowth,
                AlertSeverities.Warning,
                "duplicate",
                BaseTime.AddMinutes(4)),
            TimeSpan.FromMinutes(5),
            CancellationToken.None);
        var afterWindow = await store.TryWriteAsync(
            new AlertEventWriteRequest(
                AlertTypes.DeadLetterGrowth,
                AlertDedupKeys.DeadLetterGrowth,
                AlertSeverities.Warning,
                "after-window",
                BaseTime.AddMinutes(6)),
            TimeSpan.FromMinutes(5),
            CancellationToken.None);
        var noCooldown = await store.TryWriteAsync(
            new AlertEventWriteRequest(
                AlertTypes.DatabaseUnavailable,
                AlertDedupKeys.DatabaseUnavailable,
                AlertSeverities.Critical,
                "no-cooldown",
                BaseTime),
            TimeSpan.Zero,
            CancellationToken.None);

        Assert.NotNull(first);
        Assert.Equal(AlertStatuses.Open, first!.Status);
        Assert.Null(suppressed);
        Assert.NotNull(afterWindow);
        Assert.NotNull(noCooldown);
        await using var context = await factory.CreateDbContextAsync();
        Assert.Equal(3, await context.AlertEvents.CountAsync());
    }

    [Fact]
    public async Task AlertStore_RejectsInvalidArguments()
    {
        var store = new AlertStore(CreateFactory());
        var request = new AlertEventWriteRequest(
            AlertTypes.DeadLetterGrowth,
            AlertDedupKeys.DeadLetterGrowth,
            AlertSeverities.Warning,
            "message",
            BaseTime);

        Assert.Throws<ArgumentNullException>(() => new AlertStore(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.TryWriteAsync(null!, TimeSpan.Zero, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => store.TryWriteAsync(request, TimeSpan.FromSeconds(-1), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.QueryAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => store.QueryAsync(new AlertEventQuery(0, 10), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => store.QueryAsync(new AlertEventQuery(1, 0), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => store.QueryAsync(new AlertEventQuery(1, 201), CancellationToken.None));
    }

    [Fact]
    public async Task AlertStore_Query_SupportsAllSortFieldsAndPaging()
    {
        var factory = CreateFactory();
        var store = new AlertStore(factory);
        var entries = new[]
        {
            await WriteAsync(store, AlertTypes.DeadLetterGrowth, AlertDedupKeys.DeadLetterGrowth, AlertSeverities.Warning, BaseTime.AddMinutes(3)),
            await WriteAsync(store, AlertTypes.DatabaseUnavailable, AlertDedupKeys.DatabaseUnavailable, AlertSeverities.Critical, BaseTime.AddMinutes(1)),
            await WriteAsync(store, AlertTypes.DeadLetterGrowth, "dedup-3", AlertSeverities.Warning, BaseTime.AddMinutes(2)),
        };

        var alertTypeDesc = await store.QueryAsync(
            new AlertEventQuery(1, 10, AlertEventSortField.AlertType, true), CancellationToken.None);
        var alertTypeAsc = await store.QueryAsync(
            new AlertEventQuery(1, 10, AlertEventSortField.AlertType, false), CancellationToken.None);
        var severityDesc = await store.QueryAsync(
            new AlertEventQuery(1, 10, AlertEventSortField.Severity, true), CancellationToken.None);
        var severityAsc = await store.QueryAsync(
            new AlertEventQuery(1, 10, AlertEventSortField.Severity, false), CancellationToken.None);
        var triggeredDesc = await store.QueryAsync(
            new AlertEventQuery(1, 10, AlertEventSortField.TriggeredAt, true), CancellationToken.None);
        var triggeredAsc = await store.QueryAsync(
            new AlertEventQuery(1, 10, AlertEventSortField.TriggeredAt, false), CancellationToken.None);
        var secondPage = await store.QueryAsync(
            new AlertEventQuery(2, 1, AlertEventSortField.TriggeredAt, true), CancellationToken.None);

        Assert.Equal(3, alertTypeDesc.Total);
        Assert.Equal(AlertTypes.DeadLetterGrowth, alertTypeDesc.Items[0].AlertType);
        Assert.Equal(AlertTypes.DatabaseUnavailable, alertTypeAsc.Items[0].AlertType);
        Assert.Equal(AlertSeverities.Warning, severityDesc.Items[0].Severity);
        Assert.Equal(AlertSeverities.Critical, severityAsc.Items[0].Severity);
        Assert.Equal(entries[0].Id, triggeredDesc.Items[0].Id);
        Assert.Equal(entries[1].Id, triggeredAsc.Items[0].Id);
        Assert.Equal(entries[2].Id, secondPage.Items[0].Id);
        Assert.Single(secondPage.Items);
        Assert.Equal(3, secondPage.Total);
    }

    [Fact]
    public async Task SystemSettingStore_GetSet_InsertsAndUpdatesValue()
    {
        var factory = CreateFactory();
        var store = new SystemSettingStore(factory);

        Assert.Null(await store.GetAsync("worker.dicom_listener", CancellationToken.None));
        await store.SetAsync("worker.dicom_listener", "v1", BaseTime, CancellationToken.None);
        Assert.Equal("v1", await store.GetAsync("worker.dicom_listener", CancellationToken.None));
        await store.SetAsync("worker.dicom_listener", "v2", BaseTime.AddSeconds(1), CancellationToken.None);

        Assert.Equal("v2", await store.GetAsync("worker.dicom_listener", CancellationToken.None));
        await using var context = await factory.CreateDbContextAsync();
        var setting = await context.SystemSettings.SingleAsync();
        Assert.Equal(BaseTime.AddSeconds(1), setting.UpdatedAt);
    }

    [Fact]
    public async Task SystemSettingStore_RejectsInvalidArguments()
    {
        var store = new SystemSettingStore(CreateFactory());

        Assert.Throws<ArgumentNullException>(() => new SystemSettingStore(null!));
        await Assert.ThrowsAsync<ArgumentException>(
            () => store.GetAsync(" ", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(
            () => store.SetAsync(string.Empty, "value", BaseTime, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.SetAsync("key", null!, BaseTime, CancellationToken.None));
    }

    [Fact]
    public async Task SystemSettingStore_SetAsync_RetriesUpdate_AfterConcurrentInsertConflict()
    {
        var databaseName = Guid.NewGuid().ToString("N");
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseInMemoryDatabase(databaseName)
            .Options;
        await using (var seed = new GatewayDbContext(options))
        {
            seed.SystemSettings.Add(new SystemSetting { Key = "k", Value = "old", UpdatedAt = BaseTime });
            await seed.SaveChangesAsync();
        }

        var retryOptions = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseInMemoryDatabase(databaseName)
            .AddInterceptors(new ThrowingOnceSaveChangesInterceptor())
            .Options;
        var store = new SystemSettingStore(new TestDbContextFactory(retryOptions));

        await store.SetAsync("k", "new", BaseTime.AddMinutes(1), CancellationToken.None);

        await using var verify = new GatewayDbContext(options);
        var setting = await verify.SystemSettings.SingleAsync();
        Assert.Equal("new", setting.Value);
        Assert.Equal(BaseTime.AddMinutes(1), setting.UpdatedAt);
    }

    [Fact]
    public async Task SystemSettingStore_SetAsync_Rethrows_WhenRetryCannotFindRow()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .AddInterceptors(new ThrowingOnceSaveChangesInterceptor())
            .Options;
        var store = new SystemSettingStore(new TestDbContextFactory(options));

        await Assert.ThrowsAsync<DbUpdateException>(
            () => store.SetAsync("new-key", "value", BaseTime, CancellationToken.None));
    }

    [Fact]
    public async Task ObservabilityMetricsStore_AggregatesJobsAttemptsAndRejections()
    {
        var factory = CreateFactory();
        await using (var context = await factory.CreateDbContextAsync())
        {
            var objectId = Guid.NewGuid();
            var destinationId = Guid.NewGuid();
            var jobDelivered = new TransferJob
            {
                ObjectId = objectId,
                DestinationId = destinationId,
                Status = TransferJobStatus.Delivered,
                StatusChangedAt = BaseTime,
            };
            context.TransferJobs.AddRange(
                jobDelivered,
                new TransferJob
                {
                    ObjectId = objectId,
                    DestinationId = destinationId,
                    Status = TransferJobStatus.DeadLetter,
                    StatusChangedAt = BaseTime.AddMinutes(10),
                },
                new TransferJob
                {
                    ObjectId = objectId,
                    DestinationId = destinationId,
                    Status = TransferJobStatus.DeadLetter,
                    StatusChangedAt = BaseTime.AddMinutes(-10),
                });
            context.TransferAttempts.AddRange(
                new TransferAttempt
                {
                    JobId = jobDelivered.Id,
                    StartedAt = BaseTime,
                    EndedAt = BaseTime.AddMilliseconds(2500),
                    Result = TransferAttemptResult.Success,
                },
                new TransferAttempt
                {
                    JobId = jobDelivered.Id,
                    StartedAt = BaseTime,
                    EndedAt = BaseTime,
                    Result = TransferAttemptResult.Success,
                },
                new TransferAttempt
                {
                    JobId = jobDelivered.Id,
                    StartedAt = BaseTime.AddSeconds(5),
                    EndedAt = BaseTime.AddSeconds(4),
                    Result = TransferAttemptResult.Failure,
                },
                new TransferAttempt
                {
                    JobId = jobDelivered.Id,
                    StartedAt = BaseTime,
                    EndedAt = null,
                    Result = TransferAttemptResult.Failure,
                },
                new TransferAttempt
                {
                    JobId = jobDelivered.Id,
                    StartedAt = BaseTime,
                    EndedAt = BaseTime.AddSeconds(1),
                    Result = TransferAttemptResult.Failure,
                });
            context.StorageProtectionEvents.AddRange(
                new StorageProtectionEvent
                {
                    EventType = StorageProtectionEventType.CapacityRejected,
                    ReasonCode = " cap_a ",
                    OccurredAt = BaseTime,
                },
                new StorageProtectionEvent
                {
                    EventType = StorageProtectionEventType.ReceiveAborted,
                    ReasonCode = "CAP_A",
                    OccurredAt = BaseTime,
                },
                new StorageProtectionEvent
                {
                    EventType = StorageProtectionEventType.CapacityRejected,
                    ReasonCode = "",
                    OccurredAt = BaseTime,
                },
                new StorageProtectionEvent
                {
                    EventType = StorageProtectionEventType.ReceiveAborted,
                    ReasonCode = "   ",
                    OccurredAt = BaseTime,
                },
                new StorageProtectionEvent
                {
                    EventType = StorageProtectionEventType.StateChanged,
                    ReasonCode = "IGNORED",
                    OccurredAt = BaseTime,
                });
            await context.SaveChangesAsync();
        }

        var store = new ObservabilityMetricsStore(factory);
        var data = await store.GetMetricsDataAsync(CancellationToken.None);
        var deadLetters = await store.CountDeadLettersSinceAsync(BaseTime.AddMinutes(5), CancellationToken.None);

        Assert.Equal(1, data.JobsByStatus[TransferJobStatus.Delivered]);
        Assert.Equal(2, data.JobsByStatus[TransferJobStatus.DeadLetter]);
        Assert.Equal(5, data.DeliveryAttemptsTotal);
        Assert.Equal(3, data.DeliveryAttemptsFailed);
        Assert.Equal(ExpectedDurations, data.DeliveryDurationsSeconds.OrderBy(value => value).ToArray());
        Assert.Equal(2, data.ReceptionRejectedByReason["UNKNOWN"]);
        Assert.Contains("cap_a", data.ReceptionRejectedByReason.Keys, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("IGNORED", data.ReceptionRejectedByReason.Keys);
        Assert.Equal(1, deadLetters);
        Assert.Throws<ArgumentNullException>(() => new ObservabilityMetricsStore(null!));
    }

    [Fact]
    public async Task StorageProtectionEventStore_GetLatestStateChanged_ReturnsNewestOrNull()
    {
        var factory = CreateFactory();
        var emptyStore = new StorageProtectionEventStore(factory);
        Assert.Null(await emptyStore.GetLatestStateChangedAsync(CancellationToken.None));

        Guid newestId;
        await using (var context = await factory.CreateDbContextAsync())
        {
            var older = new StorageProtectionEvent
            {
                EventType = StorageProtectionEventType.StateChanged,
                OccurredAt = BaseTime,
            };
            var newer = new StorageProtectionEvent
            {
                EventType = StorageProtectionEventType.StateChanged,
                OccurredAt = BaseTime.AddMinutes(5),
            };
            newestId = newer.Id;
            context.StorageProtectionEvents.AddRange(
                older,
                newer,
                new StorageProtectionEvent
                {
                    EventType = StorageProtectionEventType.CapacityRejected,
                    OccurredAt = BaseTime.AddMinutes(10),
                });
            await context.SaveChangesAsync();
        }

        var latest = await emptyStore.GetLatestStateChangedAsync(CancellationToken.None);

        Assert.NotNull(latest);
        Assert.Equal(newestId, latest!.Id);
        Assert.Equal(StorageProtectionEventType.StateChanged, latest.EventType);
    }

    private static async Task<AlertEventRecord> WriteAsync(
        AlertStore store,
        string alertType,
        string dedupKey,
        string severity,
        DateTimeOffset triggeredAt)
    {
        var record = await store.TryWriteAsync(
            new AlertEventWriteRequest(alertType, dedupKey, severity, "message", triggeredAt),
            TimeSpan.Zero,
            CancellationToken.None);
        return Assert.IsType<AlertEventRecord>(record);
    }

    private static TestDbContextFactory CreateFactory()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new TestDbContextFactory(options);
    }

    private sealed class TestDbContextFactory(DbContextOptions<GatewayDbContext> options)
        : IDbContextFactory<GatewayDbContext>
    {
        public GatewayDbContext CreateDbContext() => new(options);

        public Task<GatewayDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }

    private sealed class ThrowingOnceSaveChangesInterceptor : SaveChangesInterceptor
    {
        private int _remainingFailures = 1;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _remainingFailures, 0) == 1)
            {
                throw new DbUpdateException("simulated concurrent insert");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
