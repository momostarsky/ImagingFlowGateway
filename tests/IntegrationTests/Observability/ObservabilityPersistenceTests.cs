using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using ImagingFlow.Gateway.Storage;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ImagingFlow.Gateway.IntegrationTests.Observability;

/// <summary>
/// 验证 M4-T4 告警存储冷却去重、系统设置心跳读写、数据库健康探测与指标聚合和数据库一致。
/// </summary>
public sealed class ObservabilityPersistenceTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AlertStore_DeduplicatesWithinCooldownAndQueriesPagedSortedResults()
    {
        await MigrateAndTruncateAsync();
        var store = new AlertStore(new TestContextFactory(CreateContext));

        var first = await store.TryWriteAsync(
            new AlertEventWriteRequest(
                AlertTypes.DeadLetterGrowth,
                AlertDedupKeys.DeadLetterGrowth,
                AlertSeverities.Warning,
                "11 jobs entered dead-letter within 15 minutes (threshold 10).",
                BaseTime),
            TimeSpan.FromMinutes(5),
            CancellationToken.None);
        Assert.NotNull(first);
        Assert.Equal(AlertStatuses.Open, first!.Status);

        var suppressed = await store.TryWriteAsync(
            new AlertEventWriteRequest(
                AlertTypes.DeadLetterGrowth,
                AlertDedupKeys.DeadLetterGrowth,
                AlertSeverities.Warning,
                "suppressed duplicate",
                BaseTime.AddSeconds(60)),
            TimeSpan.FromMinutes(5),
            CancellationToken.None);
        Assert.Null(suppressed);

        var otherKey = await store.TryWriteAsync(
            new AlertEventWriteRequest(
                AlertTypes.DatabaseUnavailable,
                AlertDedupKeys.DatabaseUnavailable,
                AlertSeverities.Critical,
                "Database is unreachable.",
                BaseTime.AddSeconds(60)),
            TimeSpan.FromMinutes(5),
            CancellationToken.None);
        Assert.NotNull(otherKey);

        var afterCooldown = await store.TryWriteAsync(
            new AlertEventWriteRequest(
                AlertTypes.DeadLetterGrowth,
                AlertDedupKeys.DeadLetterGrowth,
                AlertSeverities.Warning,
                "still unacceptable",
                BaseTime.AddSeconds(301)),
            TimeSpan.FromMinutes(5),
            CancellationToken.None);
        Assert.NotNull(afterCooldown);

        var zeroCooldown = await store.TryWriteAsync(
            new AlertEventWriteRequest(
                AlertTypes.DeadLetterGrowth,
                AlertDedupKeys.DeadLetterGrowth,
                AlertSeverities.Warning,
                "no cooldown duplicate allowed",
                BaseTime.AddSeconds(302)),
            TimeSpan.Zero,
            CancellationToken.None);
        Assert.NotNull(zeroCooldown);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.TryWriteAsync(
            new AlertEventWriteRequest(
                AlertTypes.DeadLetterGrowth,
                AlertDedupKeys.DeadLetterGrowth,
                AlertSeverities.Warning,
                "negative cooldown",
                BaseTime),
            TimeSpan.FromSeconds(-1),
            CancellationToken.None));

        var latestPage = await store.QueryAsync(
            new AlertEventQuery(1, 2),
            CancellationToken.None);
        Assert.Equal(4, latestPage.Total);
        Assert.Equal(2, latestPage.Items.Count);
        Assert.Equal("no cooldown duplicate allowed", latestPage.Items[0].Message);
        Assert.Equal("still unacceptable", latestPage.Items[1].Message);

        var secondPage = await store.QueryAsync(
            new AlertEventQuery(2, 2),
            CancellationToken.None);
        Assert.Equal(2, secondPage.Items.Count);
        Assert.Equal(AlertTypes.DatabaseUnavailable, secondPage.Items[0].AlertType);
        Assert.Equal("11 jobs entered dead-letter within 15 minutes (threshold 10).", secondPage.Items[1].Message);

        var oldestFirst = await store.QueryAsync(
            new AlertEventQuery(1, 10, AlertEventSortField.TriggeredAt, Descending: false),
            CancellationToken.None);
        Assert.Equal(
            ["11 jobs entered dead-letter within 15 minutes (threshold 10).", "Database is unreachable.", "still unacceptable", "no cooldown duplicate allowed"],
            oldestFirst.Items.Select(item => item.Message).ToArray());

        var severityAscending = await store.QueryAsync(
            new AlertEventQuery(1, 10, AlertEventSortField.Severity, Descending: false),
            CancellationToken.None);
        Assert.Equal(AlertSeverities.Critical, severityAscending.Items[0].Severity);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.QueryAsync(
            new AlertEventQuery(0, 10),
            CancellationToken.None));
    }

    [Fact]
    public async Task SystemSettingStore_UpsertsAndReadsBack()
    {
        await MigrateAndTruncateAsync();
        var store = new SystemSettingStore(new TestContextFactory(CreateContext));

        Assert.Null(await store.GetAsync(DicomListenerHeartbeat.SettingKey, CancellationToken.None));

        var payload = DicomListenerHeartbeat.Serialize(
            new DicomListenerHeartbeatSnapshot(
                DicomListenerHeartbeat.StatusListening,
                "127.0.0.1",
                11112,
                "GW",
                BaseTime));
        await store.SetAsync(DicomListenerHeartbeat.SettingKey, payload, BaseTime, CancellationToken.None);

        var read = await store.GetAsync(DicomListenerHeartbeat.SettingKey, CancellationToken.None);
        Assert.Equal(payload, read);
        Assert.True(DicomListenerHeartbeat.TryParse(read, out var parsed));
        Assert.Equal(DicomListenerHeartbeat.StatusListening, parsed.Status);

        var stoppedPayload = DicomListenerHeartbeat.Serialize(
            new DicomListenerHeartbeatSnapshot(
                DicomListenerHeartbeat.StatusStopped,
                "127.0.0.1",
                11112,
                "GW",
                BaseTime.AddSeconds(30)));
        await store.SetAsync(DicomListenerHeartbeat.SettingKey, stoppedPayload, BaseTime.AddSeconds(30), CancellationToken.None);

        var updated = await store.GetAsync(DicomListenerHeartbeat.SettingKey, CancellationToken.None);
        Assert.Equal(stoppedPayload, updated);

        await using var context = CreateContext();
        var rows = await context.SystemSettings.AsNoTracking().ToArrayAsync();
        var row = Assert.Single(rows);
        Assert.Equal(DicomListenerHeartbeat.SettingKey, row.Key);
        Assert.Equal(BaseTime.AddSeconds(30), row.UpdatedAt);
    }

    [Fact]
    public async Task DatabaseHealthProbe_ReportsMigrationsAndReachability()
    {
        await MigrateAndTruncateAsync();
        var probe = new DatabaseHealthProbe(new TestContextFactory(CreateContext));

        var healthy = await probe.CheckAsync(CancellationToken.None);
        Assert.True(healthy.CanConnect);
        Assert.True(healthy.MigrationsUpToDate);
        Assert.Null(healthy.ErrorCode);

        var pendingDbName = $"ifgw_pending_{Guid.NewGuid():N}"[..28];
        var builder = new NpgsqlConnectionStringBuilder(fixture.ConnectionString);
        var serverConnectionString = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
        {
            Database = "postgres",
        }.ConnectionString;
        await using (var connection = new NpgsqlConnection(serverConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{pendingDbName}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        builder.Database = pendingDbName;
        var pendingProbe = new DatabaseHealthProbe(
            new TestContextFactory(() =>
            {
                var options = new DbContextOptionsBuilder<GatewayDbContext>()
                    .UseGatewayPostgres(builder.ConnectionString)
                    .Options;
                return new GatewayDbContext(options);
            }));
        var pending = await pendingProbe.CheckAsync(CancellationToken.None);
        Assert.True(pending.CanConnect);
        Assert.False(pending.MigrationsUpToDate);
        Assert.Equal("MIGRATIONS_PENDING", pending.ErrorCode);

        var unreachableBuilder = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
        {
            Host = "127.0.0.1",
            Port = 1,
            Timeout = 1,
        };
        var unreachableProbe = new DatabaseHealthProbe(
            new TestContextFactory(() =>
            {
                var options = new DbContextOptionsBuilder<GatewayDbContext>()
                    .UseGatewayPostgres(unreachableBuilder.ConnectionString)
                    .Options;
                return new GatewayDbContext(options);
            }));
        var unreachable = await unreachableProbe.CheckAsync(CancellationToken.None);
        Assert.False(unreachable.CanConnect);
        Assert.False(unreachable.MigrationsUpToDate);
        Assert.Equal("DATABASE_UNREACHABLE", unreachable.ErrorCode);
    }

    [Fact]
    public async Task ObservabilityMetricsStore_AggregatesDatabaseState()
    {
        await MigrateAndTruncateAsync();
        var nodeId = Guid.NewGuid();
        var volumeId = Guid.NewGuid();
        var objectIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();

        await using (var context = CreateContext())
        {
            context.DicomNodes.Add(new DicomNode
            {
                Id = nodeId,
                Name = "Metrics Destination",
                AeTitle = "DLMETRICS",
                Host = "127.0.0.1",
                Port = 11112,
                Role = DicomNodeRole.Remote,
                Enabled = true,
            });
            context.StorageVolumes.Add(new StorageVolume
            {
                Id = volumeId,
                Path = "spool://metrics",
                Kind = StorageVolumeKind.Local,
                Capacity = 1000,
                FreeBytes = 500,
                Status = StorageVolumeStatus.Normal,
                LastCheckedAt = BaseTime,
            });
            foreach (var objectId in objectIds)
            {
                context.DicomObjects.Add(new DicomObject
                {
                    Id = objectId,
                    SopInstanceUid = $"2.25.{objectId:N}",
                    SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
                    StudyUid = "2.25.1",
                    SeriesUid = "2.25.2",
                    Modality = "OT",
                    FilePath = SpoolLayout.GetObjectRelativePath(objectId),
                    Size = 128,
                    Checksum = new string('B', 64),
                    SourceAeTitle = "TEST_SCU",
                    ReceivedAt = BaseTime,
                });
            }

            context.TransferJobs.AddRange(
                new TransferJob
                {
                    ObjectId = objectIds[0],
                    DestinationId = nodeId,
                    Status = TransferJobStatus.Pending,
                    Attempts = 0,
                    StatusChangedAt = BaseTime,
                    CreatedAt = BaseTime,
                },
                new TransferJob
                {
                    ObjectId = objectIds[1],
                    DestinationId = nodeId,
                    Status = TransferJobStatus.Pending,
                    Attempts = 0,
                    StatusChangedAt = BaseTime,
                    CreatedAt = BaseTime,
                },
                new TransferJob
                {
                    ObjectId = objectIds[2],
                    DestinationId = nodeId,
                    Status = TransferJobStatus.Delivered,
                    Attempts = 1,
                    StatusChangedAt = BaseTime,
                    CreatedAt = BaseTime,
                },
                new TransferJob
                {
                    ObjectId = objectIds[3],
                    DestinationId = nodeId,
                    Status = TransferJobStatus.DeadLetter,
                    Attempts = 2,
                    StatusChangedAt = BaseTime.AddMinutes(-2),
                    CreatedAt = BaseTime.AddMinutes(-30),
                });
            context.TransferJobs.Add(new TransferJob
            {
                ObjectId = objectIds[3],
                DestinationId = nodeId,
                Status = TransferJobStatus.DeadLetter,
                Attempts = 2,
                StatusChangedAt = BaseTime.AddMinutes(-30),
                CreatedAt = BaseTime.AddMinutes(-40),
            });

            var attempts = new (TransferAttemptResult Result, double? Seconds)[]
            {
                (TransferAttemptResult.Success, 0.5),
                (TransferAttemptResult.Failure, 2.0),
                (TransferAttemptResult.Failure, null),
            };
            foreach (var (result, seconds) in attempts)
            {
                context.TransferAttempts.Add(new TransferAttempt
                {
                    JobId = context.TransferJobs.Local.First(job => job.Status == TransferJobStatus.Pending).Id,
                    StartedAt = seconds.HasValue
                        ? BaseTime.AddSeconds(-seconds.Value)
                        : BaseTime,
                    EndedAt = seconds.HasValue ? BaseTime : null,
                    Result = result,
                });
            }

            context.StorageProtectionEvents.AddRange(
                new StorageProtectionEvent
                {
                    VolumeId = volumeId,
                    EventType = StorageProtectionEventType.CapacityRejected,
                    ToStatus = StorageVolumeStatus.Warning,
                    ReasonCode = "CAPACITY_RESERVATION_FAILED",
                    OccurredAt = BaseTime,
                },
                new StorageProtectionEvent
                {
                    VolumeId = volumeId,
                    EventType = StorageProtectionEventType.ReceiveAborted,
                    ToStatus = StorageVolumeStatus.Critical,
                    ReasonCode = "cap2_unknown",
                    OccurredAt = BaseTime,
                },
                new StorageProtectionEvent
                {
                    VolumeId = volumeId,
                    EventType = StorageProtectionEventType.CapacityRejected,
                    ToStatus = StorageVolumeStatus.Warning,
                    ReasonCode = null,
                    OccurredAt = BaseTime,
                },
                new StorageProtectionEvent
                {
                    VolumeId = volumeId,
                    EventType = StorageProtectionEventType.StateChanged,
                    FromStatus = StorageVolumeStatus.Normal,
                    ToStatus = StorageVolumeStatus.Warning,
                    ReasonCode = "CAPACITY_THRESHOLD_TRANSITION",
                    OccurredAt = BaseTime,
                });
            await context.SaveChangesAsync();
        }

        var store = new ObservabilityMetricsStore(new TestContextFactory(CreateContext));
        var data = await store.GetMetricsDataAsync(CancellationToken.None);

        Assert.Equal(2, data.JobsByStatus[TransferJobStatus.Pending]);
        Assert.Equal(1, data.JobsByStatus[TransferJobStatus.Delivered]);
        Assert.Equal(2, data.JobsByStatus[TransferJobStatus.DeadLetter]);
        Assert.Equal(3, data.DeliveryAttemptsTotal);
        Assert.Equal(2, data.DeliveryAttemptsFailed);
        Assert.Equal(2, data.DeliveryDurationsSeconds.Count);
        Assert.Contains(0.5, data.DeliveryDurationsSeconds);
        Assert.Contains(2.0, data.DeliveryDurationsSeconds);
        Assert.Equal(1, data.ReceptionRejectedByReason["CAPACITY_RESERVATION_FAILED"]);
        Assert.Equal(1, data.ReceptionRejectedByReason["UNKNOWN"]);
        Assert.Equal(1, data.ReceptionRejectedByReason["cap2_unknown"]);

        var recentDeadLetters = await store.CountDeadLettersSinceAsync(BaseTime.AddMinutes(-5), CancellationToken.None);
        Assert.Equal(1, recentDeadLetters);
        var allDeadLetters = await store.CountDeadLettersSinceAsync(BaseTime.AddMinutes(-60), CancellationToken.None);
        Assert.Equal(2, allDeadLetters);
    }

    private async Task MigrateAndTruncateAsync()
    {
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
        await context.Database.ExecuteSqlRawAsync(
            "TRUNCATE TABLE alert_event, system_setting, storage_protection_event, transfer_attempt, transfer_job, storage_object, dicom_object, storage_volume, dicom_node RESTART IDENTITY CASCADE;");
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private sealed class TestContextFactory(Func<GatewayDbContext> factory) : IDbContextFactory<GatewayDbContext>
    {
        public GatewayDbContext CreateDbContext() => factory();
    }
}
