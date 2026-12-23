using System.Globalization;
using System.Net;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using ImagingFlow.Gateway.Storage;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Observability;

/// <summary>
/// 验证 M4-T4 指标端点、就绪健康分项结果、告警查询与告警评估端到端行为。
/// </summary>
public sealed class ObservabilityApiIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private const string PrometheusContentType = "text/plain; version=0.0.4; charset=utf-8";

    [Fact]
    public async Task MetricsApi_ExposesPrometheusTextAndEnforcesAuthAndFormat()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("obs-metrics");
        try
        {
            var layout = new SpoolLayout(dataRoot);
            layout.EnsureDirectories();
            await MigrateAndTruncateAsync();
            var now = DateTimeOffset.UtcNow;
            var volumeId = await SeedMetricsDataAsync(layout, now);

            var api = await StartApiAsync(dataRoot, "obs-metrics");
            await using var process = api.Process;
            using var client = api.Client;

            using var anonymous = new HttpClient { BaseAddress = new Uri(api.ListenUrl) };
            var unauthorized = await anonymous.GetAsync("/api/v1/metrics");
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

            var invalidFormat = await client.GetAsync("/api/v1/metrics?format=json");
            Assert.Equal(HttpStatusCode.BadRequest, invalidFormat.StatusCode);
            Assert.Contains(
                "QUERY_INVALID",
                await invalidFormat.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            var prometheusResponse = await client.GetAsync("/api/v1/metrics?format=prometheus");
            Assert.Equal(HttpStatusCode.OK, prometheusResponse.StatusCode);
            Assert.Equal(PrometheusContentType, prometheusResponse.Content.Headers.ContentType?.ToString());
            var body = await prometheusResponse.Content.ReadAsStringAsync();

            Assert.Contains("gateway_jobs_by_status{status=\"Pending\"} 1", body);
            Assert.Contains("gateway_jobs_by_status{status=\"Delivered\"} 1", body);
            Assert.Contains("gateway_jobs_by_status{status=\"DeadLetter\"} 1", body);
            Assert.Contains("gateway_jobs_by_status{status=\"Failed\"} 1", body);
            Assert.Contains("gateway_delivery_total 2", body);
            Assert.Contains("gateway_delivery_failures_total 1", body);
            Assert.Contains("gateway_delivery_success_rate 0.5", body);
            Assert.Contains("gateway_delivery_duration_seconds_bucket{le=\"0.5\"} 1", body);
            Assert.Contains("gateway_delivery_duration_seconds_bucket{le=\"2\"} 2", body);
            Assert.Contains("gateway_delivery_duration_seconds_bucket{le=\"+Inf\"} 2", body);
            Assert.Contains("gateway_delivery_duration_seconds_sum 2.5", body);
            Assert.Contains("gateway_delivery_duration_seconds_count 2", body);
            Assert.Contains("gateway_delivery_duration_seconds_quantile{quantile=\"0.5\"} 1.25", body);
            Assert.Contains("gateway_delivery_duration_seconds_quantile{quantile=\"0.95\"} 1.925", body);
            Assert.Contains("gateway_delivery_duration_seconds_quantile{quantile=\"0.99\"} 1.985", body);
            Assert.Contains("gateway_storage_free_bytes 18000", body);
            Assert.Contains("gateway_storage_used_bytes 2000", body);
            Assert.Contains("gateway_storage_reserved_bytes 500", body);
            Assert.Contains("gateway_reception_rejected_total{reason=\"CAPACITY_RESERVATION_FAILED\"} 1", body);
            Assert.Contains("gateway_reception_rejected_total{reason=\"CAPACITY_EXHAUSTED\"} 2", body);
            Assert.Contains("gateway_reception_rejected_total{reason=\"other\"} 1", body);
            Assert.Contains("gateway_cleanup_candidates 1", body);
            Assert.DoesNotContain("2.25.9999", body, StringComparison.Ordinal);
            Assert.DoesNotContain("CAPACITY_THRESHOLD_TRANSITION", body, StringComparison.Ordinal);

            var defaultFormat = await client.GetAsync("/api/v1/metrics");
            Assert.Equal(HttpStatusCode.OK, defaultFormat.StatusCode);
            Assert.Equal(PrometheusContentType, defaultFormat.Content.Headers.ContentType?.ToString());

            var volume = await GetVolumeAsync(volumeId);
            Assert.Equal(18000, volume.FreeBytes);
            Assert.Equal(2000, volume.SpoolUsedBytes);
            Assert.Equal(500, volume.ReservedBytes);
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    [Fact]
    public async Task MetricsApi_Returns404WhenDisabled()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("obs-metrics-disabled");
        try
        {
            var layout = new SpoolLayout(dataRoot);
            layout.EnsureDirectories();
            await MigrateAndTruncateAsync();

            var api = await StartApiAsync(
                dataRoot,
                "obs-metrics-disabled",
                new Dictionary<string, string?> { ["Observability__MetricsEndpointEnabled"] = "false" });
            await using var process = api.Process;
            using var client = api.Client;

            var metrics = await client.GetAsync("/api/v1/metrics");
            Assert.Equal(HttpStatusCode.NotFound, metrics.StatusCode);

            var alerts = await client.GetAsync("/api/v1/alerts");
            Assert.Equal(HttpStatusCode.OK, alerts.StatusCode);
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    [Fact]
    public async Task HealthReady_ReportsHealthyAndDegradedBasedOnHeartbeat()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("obs-ready");
        try
        {
            var layout = new SpoolLayout(dataRoot);
            layout.EnsureDirectories();
            await MigrateAndTruncateAsync();

            var api = await StartApiAsync(dataRoot, "obs-ready");
            await using var process = api.Process;
            using var client = api.Client;

            var liveResponse = await client.GetAsync("/health/live");
            Assert.Equal(HttpStatusCode.OK, liveResponse.StatusCode);
            var live = await ReadJsonAsync(liveResponse);
            Assert.Equal("ok", live.GetProperty("status").GetString());
            Assert.False(string.IsNullOrWhiteSpace(live.GetProperty("service").GetString()));

            // 无心跳时数据库与 Spool 正常，仅 DICOM 监听降级。
            var missingResponse = await client.GetAsync("/health/ready");
            Assert.Equal(HttpStatusCode.OK, missingResponse.StatusCode);
            var missing = await ReadJsonAsync(missingResponse);
            Assert.Equal("degraded", missing.GetProperty("status").GetString());
            var missingChecks = missing.GetProperty("checks");
            Assert.Equal("healthy", missingChecks.GetProperty("database").GetString());
            Assert.Equal("healthy", missingChecks.GetProperty("spool").GetString());
            Assert.Equal("degraded", missingChecks.GetProperty("dicom_listener").GetString());

            // 新写入的 listening 心跳为整体就绪。
            var now = DateTimeOffset.UtcNow;
            await SetHeartbeatAsync(DicomListenerHeartbeat.StatusListening, now);
            var readyResponse = await client.GetAsync("/health/ready");
            Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);
            var ready = await ReadJsonAsync(readyResponse);
            Assert.Equal("ready", ready.GetProperty("status").GetString());
            var readyChecks = ready.GetProperty("checks");
            Assert.Equal("healthy", readyChecks.GetProperty("database").GetString());
            Assert.Equal("healthy", readyChecks.GetProperty("spool").GetString());
            Assert.Equal("healthy", readyChecks.GetProperty("dicom_listener").GetString());

            // stopped 与超时心跳均降级。
            await SetHeartbeatAsync(DicomListenerHeartbeat.StatusStopped, now);
            var stoppedResponse = await client.GetAsync("/health/ready");
            Assert.Equal(HttpStatusCode.OK, stoppedResponse.StatusCode);
            var stopped = await ReadJsonAsync(stoppedResponse);
            Assert.Equal("degraded", stopped.GetProperty("status").GetString());
            Assert.Equal("degraded", stopped.GetProperty("checks").GetProperty("dicom_listener").GetString());

            await SetHeartbeatAsync(DicomListenerHeartbeat.StatusListening, now.AddMinutes(-5));
            var staleResponse = await client.GetAsync("/health/ready");
            Assert.Equal(HttpStatusCode.OK, staleResponse.StatusCode);
            var stale = await ReadJsonAsync(staleResponse);
            Assert.Equal("degraded", stale.GetProperty("status").GetString());
            Assert.Equal("degraded", stale.GetProperty("checks").GetProperty("dicom_listener").GetString());
            Assert.Equal("healthy", stale.GetProperty("checks").GetProperty("database").GetString());
            Assert.Equal("healthy", stale.GetProperty("checks").GetProperty("spool").GetString());
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    [Fact]
    public async Task AlertsApi_QueriesAlertsAndReadsStorageCriticalWithoutWritingEvents()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("obs-alerts");
        try
        {
            var layout = new SpoolLayout(dataRoot);
            layout.EnsureDirectories();
            await MigrateAndTruncateAsync();
            var now = TruncateToMilliseconds(DateTimeOffset.UtcNow);
            var volumeId = Guid.NewGuid();
            var seededEvents = await SeedAlertEventsAsync(now, volumeId, layout);

            var api = await StartApiAsync(dataRoot, "obs-alerts");
            await using var process = api.Process;
            using var client = api.Client;

            using var anonymous = new HttpClient { BaseAddress = new Uri(api.ListenUrl) };
            var unauthorized = await anonymous.GetAsync("/api/v1/alerts");
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

            var firstPageResponse = await client.GetAsync("/api/v1/alerts?page=1&pageSize=2");
            Assert.Equal(HttpStatusCode.OK, firstPageResponse.StatusCode);
            var firstPage = await ReadJsonAsync(firstPageResponse);
            Assert.Equal(1, firstPage.GetProperty("page").GetInt32());
            Assert.Equal(2, firstPage.GetProperty("pageSize").GetInt32());
            Assert.Equal(3, firstPage.GetProperty("total").GetInt32());
            var firstItems = firstPage.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(2, firstItems.Length);
            Assert.Equal("third", firstItems[0].GetProperty("message").GetString());
            Assert.Equal(AlertTypes.DeadLetterGrowth, firstItems[0].GetProperty("alertType").GetString());
            Assert.Equal(AlertSeverities.Warning, firstItems[0].GetProperty("severity").GetString());
            Assert.Equal(AlertStatuses.Open, firstItems[0].GetProperty("status").GetString());
            Assert.Equal("second", firstItems[1].GetProperty("message").GetString());
            Assert.Equal(AlertTypes.DatabaseUnavailable, firstItems[1].GetProperty("alertType").GetString());
            Assert.Equal(AlertSeverities.Critical, firstItems[1].GetProperty("severity").GetString());

            var secondPageResponse = await client.GetAsync("/api/v1/alerts?page=2&pageSize=2");
            Assert.Equal(HttpStatusCode.OK, secondPageResponse.StatusCode);
            var secondPage = await ReadJsonAsync(secondPageResponse);
            var secondItem = Assert.Single(secondPage.GetProperty("items").EnumerateArray());
            Assert.Equal("first", secondItem.GetProperty("message").GetString());
            Assert.Equal(seededEvents[0], secondItem.GetProperty("id").GetGuid());

            var storageCritical = firstPage.GetProperty("storageCritical");
            Assert.True(storageCritical.GetProperty("isCritical").GetBoolean());
            Assert.Equal("critical", storageCritical.GetProperty("status").GetString());
            Assert.Equal(volumeId, storageCritical.GetProperty("volumeId").GetGuid());
            Assert.Equal("CAPACITY_CRITICAL_TRANSITION", storageCritical.GetProperty("reasonCode").GetString());
            Assert.Equal(now.AddMinutes(-5), storageCritical.GetProperty("latestStateChangedAt").GetDateTimeOffset());

            var sortedResponse = await client.GetAsync("/api/v1/alerts?sort=severity:asc");
            Assert.Equal(HttpStatusCode.OK, sortedResponse.StatusCode);
            var sorted = await ReadJsonAsync(sortedResponse);
            var sortedFirst = sorted.GetProperty("items").EnumerateArray().First();
            Assert.Equal(AlertSeverities.Critical, sortedFirst.GetProperty("severity").GetString());

            string[] invalidQueries =
            [
                "page=0",
                "pageSize=0",
                "pageSize=201",
                "pageSize=abc",
                "sort=unknown",
            ];
            foreach (var query in invalidQueries)
            {
                var response = await client.GetAsync($"/api/v1/alerts?{query}");
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.Contains(
                    "QUERY_INVALID",
                    await response.Content.ReadAsStringAsync(),
                    StringComparison.Ordinal);
            }

            // 存储 Critical 状态直接读取 storage_protection_event，不写入 alert_event。
            await using var context = CreateContext();
            var alertCount = await context.AlertEvents.CountAsync();
            Assert.Equal(3, alertCount);
            var stateChangedCount = await context.StorageProtectionEvents
                .CountAsync(item => item.EventType == StorageProtectionEventType.StateChanged);
            Assert.Equal(2, stateChangedCount);
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    [Fact]
    public async Task AlertEvaluator_WritesDeadLetterGrowthAlertAndAuditInApiHost()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("obs-evaluator");
        try
        {
            var layout = new SpoolLayout(dataRoot);
            layout.EnsureDirectories();
            await MigrateAndTruncateAsync();
            var now = DateTimeOffset.UtcNow.AddSeconds(-5);
            await SeedDeadLetterJobsAsync(now, count: 11);

            var api = await StartApiAsync(
                dataRoot,
                "obs-evaluator",
                new Dictionary<string, string?>
                {
                    ["Observability__AlertEvaluationIntervalSeconds"] = "1",
                    ["Observability__AlertCooldownSeconds"] = "300",
                });
            await using var process = api.Process;
            using var client = api.Client;

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            JsonElement? matched = null;
            while (DateTime.UtcNow < deadline)
            {
                var response = await client.GetAsync("/api/v1/alerts?pageSize=50");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var payload = await ReadJsonAsync(response);
                var found = payload.GetProperty("items").EnumerateArray()
                    .FirstOrDefault(item =>
                        item.GetProperty("alertType").GetString() == AlertTypes.DeadLetterGrowth);
                if (found.ValueKind != JsonValueKind.Undefined)
                {
                    matched = found.Clone();
                    break;
                }

                await Task.Delay(200);
            }

            Assert.NotNull(matched);
            Assert.Equal(AlertDedupKeys.DeadLetterGrowth, matched!.Value.GetProperty("dedupKey").GetString());
            Assert.Equal(AlertSeverities.Warning, matched.Value.GetProperty("severity").GetString());
            Assert.Equal(AlertStatuses.Open, matched.Value.GetProperty("status").GetString());
            Assert.Contains(
                "11 jobs entered dead-letter within 15 minutes (threshold 10).",
                matched.Value.GetProperty("message").GetString(),
                StringComparison.Ordinal);

            // 冷却窗口内多次评估不重复写入。
            await Task.Delay(TimeSpan.FromSeconds(2));
            await using (var verifyContext = CreateContext())
            {
                var rows = await verifyContext.AlertEvents
                    .Where(item => item.AlertType == AlertTypes.DeadLetterGrowth)
                    .ToArrayAsync();
                Assert.Single(rows);
            }

            var auditResponse = await client.GetAsync("/api/v1/audit-events?action=ALERT_TRIGGERED&pageSize=50");
            Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
            var auditBody = await auditResponse.Content.ReadAsStringAsync();
            Assert.Contains("ALERT_TRIGGERED", auditBody, StringComparison.Ordinal);
            Assert.Contains("alert:dead_letter_growth", auditBody, StringComparison.Ordinal);
            Assert.Contains("system", auditBody, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    private async Task<Guid> SeedMetricsDataAsync(SpoolLayout layout, DateTimeOffset now)
    {
        var volumeId = Guid.NewGuid();
        var nodeId = Guid.NewGuid();
        var candidateObjectId = Guid.NewGuid();
        var otherObjectId = Guid.NewGuid();
        var deliveredJobId = Guid.NewGuid();

        await using var context = CreateContext();
        context.StorageVolumes.Add(new StorageVolume
        {
            Id = volumeId,
            Path = layout.SpoolPath,
            Kind = StorageVolumeKind.Local,
            Capacity = 100_000,
            FreeBytes = 18_000,
            SpoolUsedBytes = 2_000,
            ReservedBytes = 500,
            Status = StorageVolumeStatus.Warning,
            LastCheckedAt = now,
            StateChangedAt = now.AddMinutes(-1),
        });
        context.DicomNodes.Add(new DicomNode
        {
            Id = nodeId,
            Name = "Metrics Destination",
            AeTitle = "METRICS_DEST",
            Host = "127.0.0.1",
            Port = 11112,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        });
        context.DicomObjects.AddRange(
            new DicomObject
            {
                Id = candidateObjectId,
                SopInstanceUid = "2.25." + candidateObjectId.ToString("N"),
                SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
                StudyUid = "2.25.10",
                SeriesUid = "2.25.11",
                Modality = "OT",
                FilePath = SpoolLayout.GetObjectRelativePath(candidateObjectId),
                Size = 128,
                Checksum = new string('A', 64),
                SourceAeTitle = "TEST_SCU",
                ReceivedAt = now.AddDays(-200),
            },
            new DicomObject
            {
                Id = otherObjectId,
                SopInstanceUid = "2.25." + otherObjectId.ToString("N"),
                SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
                StudyUid = "2.25.20",
                SeriesUid = "2.25.21",
                Modality = "OT",
                FilePath = SpoolLayout.GetObjectRelativePath(otherObjectId),
                Size = 128,
                Checksum = new string('B', 64),
                SourceAeTitle = "TEST_SCU",
                ReceivedAt = now.AddDays(-200),
            });
        context.StorageObjects.Add(new StorageObject
        {
            ObjectId = candidateObjectId,
            LocalPath = SpoolLayout.GetObjectRelativePath(candidateObjectId),
            LocalSize = 128,
            ChecksumAlgorithm = "SHA256",
            ChecksumValue = new string('A', 64),
            LocalStorageStatus = LocalStorageStatus.Persisted,
            ArchiveStatus = ArchiveStatus.Verified,
            LocalCreatedAt = now.AddDays(-200),
        });
        context.ArchiveCopies.Add(new ArchiveCopy
        {
            Id = Guid.NewGuid(),
            ObjectId = candidateObjectId,
            VolumeId = volumeId,
            RemotePath = "archive/" + candidateObjectId.ToString("N") + ".dcm",
            Size = 128,
            Checksum = new string('A', 64),
            Status = ArchiveCopyStatus.Verified,
            VerifiedAt = now.AddDays(-199),
        });
        context.TransferJobs.AddRange(
            new TransferJob
            {
                Id = deliveredJobId,
                ObjectId = candidateObjectId,
                DestinationId = nodeId,
                Status = TransferJobStatus.Delivered,
                Attempts = 1,
                StatusChangedAt = now.AddDays(-200),
                CreatedAt = now.AddDays(-200),
            },
            new TransferJob
            {
                Id = Guid.NewGuid(),
                ObjectId = otherObjectId,
                DestinationId = nodeId,
                Status = TransferJobStatus.Pending,
                Attempts = 0,
                StatusChangedAt = now.AddMinutes(-10),
                CreatedAt = now.AddMinutes(-10),
            },
            new TransferJob
            {
                Id = Guid.NewGuid(),
                ObjectId = otherObjectId,
                DestinationId = nodeId,
                Status = TransferJobStatus.DeadLetter,
                Attempts = 2,
                StatusChangedAt = now.AddHours(-2),
                CreatedAt = now.AddHours(-3),
            },
            new TransferJob
            {
                Id = Guid.NewGuid(),
                ObjectId = otherObjectId,
                DestinationId = nodeId,
                Status = TransferJobStatus.Failed,
                Attempts = 1,
                StatusChangedAt = now.AddMinutes(-5),
                CreatedAt = now.AddMinutes(-5),
            });
        context.TransferAttempts.AddRange(
            new TransferAttempt
            {
                Id = Guid.NewGuid(),
                JobId = deliveredJobId,
                StartedAt = now.AddSeconds(-0.5),
                EndedAt = now,
                Result = TransferAttemptResult.Success,
            },
            new TransferAttempt
            {
                Id = Guid.NewGuid(),
                JobId = deliveredJobId,
                StartedAt = now.AddSeconds(-2),
                EndedAt = now,
                Result = TransferAttemptResult.Failure,
                ErrorCode = "ASSOCIATION_REJECTED",
                ErrorMessage = "rejected",
            });
        context.StorageProtectionEvents.AddRange(
            new StorageProtectionEvent
            {
                VolumeId = volumeId,
                EventType = StorageProtectionEventType.StateChanged,
                FromStatus = StorageVolumeStatus.Normal,
                ToStatus = StorageVolumeStatus.Warning,
                ReasonCode = "CAPACITY_THRESHOLD_TRANSITION",
                OccurredAt = now.AddMinutes(-30),
            },
            new StorageProtectionEvent
            {
                VolumeId = volumeId,
                EventType = StorageProtectionEventType.CapacityRejected,
                ToStatus = StorageVolumeStatus.Warning,
                ReasonCode = "CAPACITY_RESERVATION_FAILED",
                OccurredAt = now.AddMinutes(-20),
            },
            new StorageProtectionEvent
            {
                VolumeId = volumeId,
                EventType = StorageProtectionEventType.ReceiveAborted,
                ToStatus = StorageVolumeStatus.Warning,
                ReasonCode = "CAPACITY_EXHAUSTED",
                OccurredAt = now.AddMinutes(-15),
            },
            new StorageProtectionEvent
            {
                VolumeId = volumeId,
                EventType = StorageProtectionEventType.ReceiveAborted,
                ToStatus = StorageVolumeStatus.Warning,
                ReasonCode = "CAPACITY_EXHAUSTED",
                OccurredAt = now.AddMinutes(-14),
            },
            new StorageProtectionEvent
            {
                VolumeId = volumeId,
                EventType = StorageProtectionEventType.ReceiveAborted,
                ToStatus = StorageVolumeStatus.Warning,
                ReasonCode = "2.25.9999",
                OccurredAt = now.AddMinutes(-13),
            });
        await context.SaveChangesAsync();
        return volumeId;
    }

    private async Task<Guid[]> SeedAlertEventsAsync(
        DateTimeOffset now,
        Guid volumeId,
        SpoolLayout layout)
    {
        await using var context = CreateContext();
        context.StorageVolumes.Add(new StorageVolume
        {
            Id = volumeId,
            Path = layout.SpoolPath,
            Kind = StorageVolumeKind.Local,
            Capacity = 100_000,
            FreeBytes = 5_000,
            Status = StorageVolumeStatus.Critical,
            LastCheckedAt = now.AddMinutes(-1),
            StateChangedAt = now.AddMinutes(-5),
        });
        context.StorageProtectionEvents.AddRange(
            new StorageProtectionEvent
            {
                VolumeId = volumeId,
                EventType = StorageProtectionEventType.StateChanged,
                FromStatus = StorageVolumeStatus.Normal,
                ToStatus = StorageVolumeStatus.Warning,
                ReasonCode = "CAPACITY_THRESHOLD_TRANSITION",
                OccurredAt = now.AddMinutes(-40),
            },
            new StorageProtectionEvent
            {
                VolumeId = volumeId,
                EventType = StorageProtectionEventType.StateChanged,
                FromStatus = StorageVolumeStatus.Warning,
                ToStatus = StorageVolumeStatus.Critical,
                ReasonCode = "CAPACITY_CRITICAL_TRANSITION",
                OccurredAt = now.AddMinutes(-5),
            },
            new StorageProtectionEvent
            {
                VolumeId = volumeId,
                EventType = StorageProtectionEventType.CapacityRejected,
                ToStatus = StorageVolumeStatus.Critical,
                ReasonCode = "CAPACITY_RESERVATION_FAILED",
                OccurredAt = now.AddMinutes(-1),
            });
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var thirdId = Guid.NewGuid();
        context.AlertEvents.AddRange(
            new AlertEvent
            {
                Id = firstId,
                AlertType = AlertTypes.DeadLetterGrowth,
                DedupKey = AlertDedupKeys.DeadLetterGrowth,
                Severity = AlertSeverities.Warning,
                Message = "first",
                Status = AlertStatuses.Open,
                TriggeredAt = now.AddMinutes(-30),
            },
            new AlertEvent
            {
                Id = secondId,
                AlertType = AlertTypes.DatabaseUnavailable,
                DedupKey = AlertDedupKeys.DatabaseUnavailable,
                Severity = AlertSeverities.Critical,
                Message = "second",
                Status = AlertStatuses.Open,
                TriggeredAt = now.AddMinutes(-20),
            },
            new AlertEvent
            {
                Id = thirdId,
                AlertType = AlertTypes.DeadLetterGrowth,
                DedupKey = AlertDedupKeys.DeadLetterGrowth,
                Severity = AlertSeverities.Warning,
                Message = "third",
                Status = AlertStatuses.Open,
                TriggeredAt = now.AddMinutes(-10),
            });
        await context.SaveChangesAsync();
        return [firstId];
    }

    private async Task SeedDeadLetterJobsAsync(DateTimeOffset now, int count)
    {
        var nodeId = Guid.NewGuid();
        var objectId = Guid.NewGuid();
        await using var context = CreateContext();
        context.DicomNodes.Add(new DicomNode
        {
            Id = nodeId,
            Name = "Evaluator Destination",
            AeTitle = "EVAL_DEST",
            Host = "127.0.0.1",
            Port = 11112,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        });
        context.DicomObjects.Add(new DicomObject
        {
            Id = objectId,
            SopInstanceUid = "2.25." + objectId.ToString("N"),
            SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
            StudyUid = "2.25.30",
            SeriesUid = "2.25.31",
            Modality = "OT",
            FilePath = SpoolLayout.GetObjectRelativePath(objectId),
            Size = 128,
            Checksum = new string('C', 64),
            SourceAeTitle = "TEST_SCU",
            ReceivedAt = now,
        });
        for (var index = 0; index < count; index++)
        {
            context.TransferJobs.Add(new TransferJob
            {
                Id = Guid.NewGuid(),
                ObjectId = objectId,
                DestinationId = nodeId,
                Status = TransferJobStatus.DeadLetter,
                Attempts = 3,
                StatusChangedAt = now.AddSeconds(index),
                CreatedAt = now.AddSeconds(index),
            });
        }

        await context.SaveChangesAsync();
    }

    private async Task SetHeartbeatAsync(string status, DateTimeOffset updatedAt)
    {
        var payload = DicomListenerHeartbeat.Serialize(
            new DicomListenerHeartbeatSnapshot(status, "127.0.0.1", 11112, "GWTEST", updatedAt));
        await using var context = CreateContext();
        var existing = await context.SystemSettings
            .FirstOrDefaultAsync(item => item.Key == DicomListenerHeartbeat.SettingKey);
        if (existing is null)
        {
            context.SystemSettings.Add(new SystemSetting
            {
                Key = DicomListenerHeartbeat.SettingKey,
                Value = payload,
                UpdatedAt = updatedAt,
            });
        }
        else
        {
            existing.Value = payload;
            existing.UpdatedAt = updatedAt;
        }

        await context.SaveChangesAsync();
    }

    private async Task<StorageVolume> GetVolumeAsync(Guid volumeId)
    {
        await using var context = CreateContext();
        return await context.StorageVolumes.AsNoTracking().SingleAsync(item => item.Id == volumeId);
    }

    private async Task MigrateAndTruncateAsync()
    {
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
        await context.Database.ExecuteSqlRawAsync(
            "TRUNCATE TABLE alert_event, audit_event, cleanup_job, system_setting, storage_protection_event, archive_copy, transfer_attempt, transfer_job, storage_object, dicom_object, storage_volume, storage_policy, dicom_node RESTART IDENTITY CASCADE;");
    }

    private async Task<(BackgroundProcess Process, HttpClient Client, string ListenUrl)> StartApiAsync(
        string dataRoot,
        string name,
        IReadOnlyDictionary<string, string?>? extraEnvironment = null)
    {
        var apiDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.ApiHost");
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var apiPort = ProcessHelpers.GetFreePort();
        var listenUrl = $"http://127.0.0.1:{apiPort.ToString(CultureInfo.InvariantCulture)}";
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Api__ListenUrl"] = listenUrl,
            ["Gateway__InstanceName"] = $"ImagingFlow Gateway Observability {name}",
            ["Gateway__EnvironmentName"] = "Test",
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot);
        if (extraEnvironment is not null)
        {
            foreach (var pair in extraEnvironment)
            {
                environment[pair.Key] = pair.Value;
            }
        }

        var process = BackgroundProcess.Start(
            "dotnet",
            [apiDll],
            Path.GetDirectoryName(apiDll),
            environment);
        await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
        var client = await AuthIntegrationHelper.LoginAsync(listenUrl);
        return (process, client, listenUrl);
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static DateTimeOffset TruncateToMilliseconds(DateTimeOffset value)
        => new(value.Ticks - (value.Ticks % TimeSpan.TicksPerMillisecond), value.Offset);

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
