using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using ImagingFlow.Gateway.Storage;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Api;

public sealed class StorageApiIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task StatusAndEventsApis_ExposeSnapshotThresholdsAndLatestRejection()
    {
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var workRoot = CreateWorkRoot("storage-api-status");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();

        try
        {
            var factory = new TestContextFactory(CreateContext);
            var volumeStore = new StorageVolumeStore(factory);
            var volume = await volumeStore.EnsureVolumeAsync(layout.SpoolPath, CancellationToken.None);
            var checkedAt = TruncateToMilliseconds(DateTimeOffset.UtcNow).AddSeconds(-5);
            var stateChangedAt = checkedAt.AddSeconds(-10);
            await volumeStore.UpdateSnapshotAsync(
                volume.Id,
                capacityBytes: 100_000,
                freeBytes: 18_000,
                spoolUsedBytes: 2_000,
                reservedBytes: 500,
                StorageVolumeStatus.Warning,
                checkedAt,
                stateChangedAt,
                CancellationToken.None);

            var eventWriter = new StorageProtectionEventWriter(factory);
            var oldRejectionAt = checkedAt.AddMinutes(-20);
            var stateChangedEventAt = checkedAt.AddMinutes(-10);
            var latestRejectionAt = checkedAt.AddMinutes(-1);
            await eventWriter.WriteAsync(
                new StorageProtectionEventEntry(
                    volume.Id,
                    StorageProtectionEventType.ReceiveAborted,
                    StorageVolumeStatus.Warning,
                    StorageVolumeStatus.Critical,
                    "RECEIVE_GUARD_ABORTED",
                    "older rejection",
                    100_000,
                    12_000,
                    1_000,
                    10,
                    10_000,
                    "2.25.1000",
                    oldRejectionAt),
                CancellationToken.None);
            await eventWriter.WriteAsync(
                new StorageProtectionEventEntry(
                    volume.Id,
                    StorageProtectionEventType.StateChanged,
                    StorageVolumeStatus.Normal,
                    StorageVolumeStatus.Warning,
                    "CAPACITY_THRESHOLD_TRANSITION",
                    "state changed",
                    100_000,
                    18_000,
                    500,
                    20,
                    20_000,
                    null,
                    stateChangedEventAt),
                CancellationToken.None);
            await eventWriter.WriteAsync(
                new StorageProtectionEventEntry(
                    volume.Id,
                    StorageProtectionEventType.CapacityRejected,
                    null,
                    StorageVolumeStatus.Warning,
                    "CAPACITY_RESERVATION_FAILED",
                    "insufficient capacity",
                    100_000,
                    18_000,
                    500,
                    10,
                    10_000,
                    "2.25.1234",
                    latestRejectionAt),
                CancellationToken.None);

            var api = await StartApiAsync(dataRoot, "storage-api-status");
            await using var apiProcess = api.Process;
            using var client = api.Client;

            var status = await client.GetFromJsonAsync<StorageStatusDto>("/api/v1/storage/status", JsonOptions);
            Assert.NotNull(status);
            Assert.Equal(volume.Id, status!.VolumeId);
            Assert.Equal(layout.SpoolPath, status.Path);
            Assert.Equal("Warning", status.Status);
            Assert.True(status.ReceptionAllowed);
            Assert.Equal(100_000, status.CapacityBytes);
            Assert.Equal(18_000, status.FreeBytes);
            Assert.Equal(18d, status.FreePercent, 3);
            Assert.Equal(2_000, status.SpoolUsedBytes);
            Assert.Equal(500, status.ReservedBytes);
            Assert.Equal(checkedAt, status.LastCheckedAt);
            Assert.Equal(stateChangedAt, status.StateChangedAt);
            Assert.Equal(20, status.Thresholds.WarningFreePercent, 3);
            Assert.Equal(10, status.Thresholds.CriticalFreePercent, 3);
            Assert.NotNull(status.LastRejection);
            Assert.Equal("CapacityRejected", status.LastRejection!.EventType);
            Assert.Equal("CAPACITY_RESERVATION_FAILED", status.LastRejection.ReasonCode);
            Assert.Equal("2.25.1234", status.LastRejection.SopInstanceUid);
            Assert.Equal(latestRejectionAt, status.LastRejection.OccurredAt);

            var capacityEvents = await client.GetFromJsonAsync<StorageEventListResponse>(
                "/api/v1/storage/events?eventType=CapacityRejected&pageSize=10",
                JsonOptions);
            Assert.NotNull(capacityEvents);
            Assert.Equal(1, capacityEvents!.Total);
            Assert.Equal(1, capacityEvents.Page);
            Assert.Equal(10, capacityEvents.PageSize);
            var capacityEvent = Assert.Single(capacityEvents.Items);
            Assert.NotNull(capacityEvent.Id);
            Assert.Equal(volume.Id, capacityEvent.VolumeId);
            Assert.Equal("CapacityRejected", capacityEvent.EventType);
            Assert.Equal("CAPACITY_RESERVATION_FAILED", capacityEvent.ReasonCode);
            Assert.Equal("2.25.1234", capacityEvent.SopInstanceUid);
            Assert.Equal(latestRejectionAt, capacityEvent.OccurredAt);

            var latest = await client.GetFromJsonAsync<StorageEventListResponse>(
                "/api/v1/storage/events?pageSize=1",
                JsonOptions);
            Assert.NotNull(latest);
            Assert.Equal(1, latest!.PageSize);
            Assert.Equal("CapacityRejected", Assert.Single(latest.Items).EventType);

            var filteredFrom = Uri.EscapeDataString(
                checkedAt.AddMinutes(-5).ToString("O", CultureInfo.InvariantCulture));
            var recent = await client.GetFromJsonAsync<StorageEventListResponse>(
                $"/api/v1/storage/events?from={filteredFrom}",
                JsonOptions);
            Assert.NotNull(recent);
            Assert.Equal("CapacityRejected", Assert.Single(recent!.Items).EventType);

            var invalidLimit = await client.GetAsync("/api/v1/storage/events?pageSize=0");
            Assert.Equal(HttpStatusCode.BadRequest, invalidLimit.StatusCode);
            Assert.Contains(
                "STORAGE_VALIDATION_FAILED",
                await invalidLimit.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            var invalidType = await client.GetAsync("/api/v1/storage/events?eventType=NotARealType");
            Assert.Equal(HttpStatusCode.BadRequest, invalidType.StatusCode);
            Assert.Contains(
                "STORAGE_VALIDATION_FAILED",
                await invalidType.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task StoragePoliciesApi_SeedsDefaultsValidatesAndAuditsUpdates()
    {
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
            await context.StoragePolicies.ExecuteDeleteAsync();
        }

        var workRoot = CreateWorkRoot("storage-api-policy");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();

        try
        {
            var api = await StartApiAsync(dataRoot, "storage-api-policy", retentionDays: 45);
            await using var apiProcess = api.Process;
            using var client = api.Client;

            var defaults = await client.GetFromJsonAsync<StoragePolicyDto>(
                "/api/v1/storage/policies",
                JsonOptions);
            Assert.NotNull(defaults);
            Assert.Equal(45, defaults!.RetentionDays);
            Assert.Null(defaults.SyncWindowStart);
            Assert.Null(defaults.SyncWindowEnd);
            Assert.False(defaults.CleanupEnabled);
            Assert.False(defaults.AllowCleanupWithoutArchive);

            var highRiskWithoutConfirm = await client.PutAsJsonAsync(
                "/api/v1/storage/policies",
                new
                {
                    retentionDays = 30,
                    syncWindowStart = (string?)null,
                    syncWindowEnd = (string?)null,
                    cleanupEnabled = true,
                    allowCleanupWithoutArchive = true,
                    confirmHighRisk = false,
                });
            Assert.Equal(HttpStatusCode.BadRequest, highRiskWithoutConfirm.StatusCode);
            Assert.Contains(
                "HIGH_RISK_CONFIRMATION_REQUIRED",
                await highRiskWithoutConfirm.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            var invalidRetention = await client.PutAsJsonAsync(
                "/api/v1/storage/policies",
                new
                {
                    retentionDays = 0,
                    syncWindowStart = (string?)null,
                    syncWindowEnd = (string?)null,
                    cleanupEnabled = true,
                    allowCleanupWithoutArchive = false,
                    confirmHighRisk = false,
                });
            Assert.Equal(HttpStatusCode.BadRequest, invalidRetention.StatusCode);
            Assert.Contains(
                "STORAGE_VALIDATION_FAILED",
                await invalidRetention.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            var updateResponse = await client.PutAsJsonAsync(
                "/api/v1/storage/policies",
                new
                {
                    retentionDays = 30,
                    syncWindowStart = "01:00:00",
                    syncWindowEnd = "05:00:00",
                    cleanupEnabled = true,
                    allowCleanupWithoutArchive = false,
                    confirmHighRisk = false,
                });
            Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
            var updated = await updateResponse.Content.ReadFromJsonAsync<StoragePolicyDto>(JsonOptions);
            Assert.NotNull(updated);
            Assert.Equal(30, updated!.RetentionDays);
            Assert.Equal(new TimeOnly(1, 0), updated.SyncWindowStart);
            Assert.Equal(new TimeOnly(5, 0), updated.SyncWindowEnd);
            Assert.True(updated.CleanupEnabled);
            Assert.False(updated.AllowCleanupWithoutArchive);

            var fetched = await client.GetFromJsonAsync<StoragePolicyDto>(
                "/api/v1/storage/policies",
                JsonOptions);
            Assert.NotNull(fetched);
            Assert.Equal(30, fetched!.RetentionDays);
            Assert.Equal(new TimeOnly(1, 0), fetched.SyncWindowStart);
            Assert.Equal(new TimeOnly(5, 0), fetched.SyncWindowEnd);

            await using var verification = CreateContext();
            var policy = await verification.StoragePolicies.SingleAsync();
            Assert.Equal(30, policy.RetentionDays);
            Assert.True(policy.CleanupEnabled);
            var audit = await verification.AuditEvents.SingleAsync(
                item => item.Action == StoragePolicyStore.AuditAction);
            Assert.Equal(StoragePolicyStore.AuditActor, audit.Actor);
            Assert.Equal($"storage_policy:{policy.Id:D}", audit.Resource);
            Assert.Equal(AuditOutcome.Success, audit.Outcome);
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task CleanupDryRunApi_EvaluatesRetentionWithoutDeletingFiles()
    {
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var workRoot = CreateWorkRoot("storage-api-cleanup");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();

        try
        {
            var seeded = await SeedCleanupObjectsAsync(layout);
            var api = await StartApiAsync(dataRoot, "storage-api-cleanup");
            await using var apiProcess = api.Process;
            using var client = api.Client;

            var policyResponse = await client.PutAsJsonAsync(
                "/api/v1/storage/policies",
                new
                {
                    retentionDays = 30,
                    syncWindowStart = (string?)null,
                    syncWindowEnd = (string?)null,
                    cleanupEnabled = true,
                    allowCleanupWithoutArchive = false,
                    confirmHighRisk = false,
                });
            Assert.Equal(HttpStatusCode.OK, policyResponse.StatusCode);

            var dryRunResponse = await client.PostAsync("/api/v1/cleanup/dry-run", content: null);
            Assert.Equal(HttpStatusCode.OK, dryRunResponse.StatusCode);
            var dryRun = await dryRunResponse.Content.ReadFromJsonAsync<CleanupDryRunDto>(JsonOptions);
            Assert.NotNull(dryRun);
            Assert.Equal("DryRun", dryRun!.Mode);
            Assert.Equal("Completed", dryRun.Status);
            Assert.Equal(0, dryRun.DeletedCount);
            Assert.Equal(1, dryRun.CandidateCount);
            Assert.Equal(seeded.EligibleSize, dryRun.CandidateBytes);
            Assert.Equal(0, dryRun.HighRiskCandidateCount);
            Assert.NotNull(dryRun.StartedAt);
            Assert.NotNull(dryRun.FinishedAt);
            var candidate = Assert.Single(dryRun.Candidates);
            Assert.Equal(seeded.EligibleObjectId, candidate.ObjectId);
            Assert.Equal("Candidate", candidate.Decision);
            Assert.Equal("CANDIDATE", candidate.ReasonCode);

            await AssertFilesUnchangedAsync(seeded);
            await using (var verification = CreateContext())
            {
                var cleanupJob = await verification.CleanupJobs.SingleAsync(job => job.Id == dryRun.Id);
                Assert.Equal(CleanupJobMode.DryRun, cleanupJob.Mode);
                Assert.Equal(CleanupJobStatus.Completed, cleanupJob.Status);
                Assert.Equal(1, cleanupJob.CandidateCount);
                Assert.Equal(seeded.EligibleSize, cleanupJob.CandidateBytes);
                Assert.Equal(0, cleanupJob.DeletedCount);
                var dryRunEvent = await verification.StorageProtectionEvents.SingleAsync(
                    item => item.EventType == StorageProtectionEventType.CleanupDryRun);
                Assert.Equal("CLEANUP_DRY_RUN", dryRunEvent.ReasonCode);
                Assert.Contains("deleted 0", dryRunEvent.ReasonMessage, StringComparison.Ordinal);
            }

            var jobs = await client.GetFromJsonAsync<CleanupJobListResponse>(
                "/api/v1/cleanup/jobs?pageSize=5",
                JsonOptions);
            Assert.NotNull(jobs);
            Assert.Equal(1, jobs!.Page);
            Assert.Equal(5, jobs.PageSize);
            var listedJob = Assert.Single(jobs.Items, job => job.Id == dryRun.Id);
            Assert.Equal("DryRun", listedJob.Mode);
            Assert.Equal(0, listedJob.DeletedCount);

            var invalidJobsLimit = await client.GetAsync("/api/v1/cleanup/jobs?pageSize=0");
            Assert.Equal(HttpStatusCode.BadRequest, invalidJobsLimit.StatusCode);

            var dryRunEvents = await client.GetFromJsonAsync<StorageEventListResponse>(
                "/api/v1/storage/events?eventType=CleanupDryRun",
                JsonOptions);
            Assert.NotNull(dryRunEvents);
            Assert.Equal("CLEANUP_DRY_RUN", Assert.Single(dryRunEvents!.Items).ReasonCode);

            var highRiskPolicyResponse = await client.PutAsJsonAsync(
                "/api/v1/storage/policies",
                new
                {
                    retentionDays = 30,
                    syncWindowStart = (string?)null,
                    syncWindowEnd = (string?)null,
                    cleanupEnabled = true,
                    allowCleanupWithoutArchive = true,
                    confirmHighRisk = true,
                });
            Assert.Equal(HttpStatusCode.OK, highRiskPolicyResponse.StatusCode);

            var highRiskDryRunResponse = await client.PostAsync("/api/v1/cleanup/dry-run", content: null);
            Assert.Equal(HttpStatusCode.OK, highRiskDryRunResponse.StatusCode);
            var highRiskDryRun = await highRiskDryRunResponse.Content.ReadFromJsonAsync<CleanupDryRunDto>(JsonOptions);
            Assert.NotNull(highRiskDryRun);
            Assert.Equal(0, highRiskDryRun!.DeletedCount);
            Assert.Equal(2, highRiskDryRun.CandidateCount);
            Assert.Equal(seeded.EligibleSize + seeded.NoArchiveSize, highRiskDryRun.CandidateBytes);
            Assert.Equal(1, highRiskDryRun.HighRiskCandidateCount);
            Assert.Contains(
                highRiskDryRun.Candidates,
                item => item.ObjectId == seeded.EligibleObjectId && item.Decision == "Candidate");
            Assert.Contains(
                highRiskDryRun.Candidates,
                item => item.ObjectId == seeded.NoArchiveObjectId
                    && item.Decision == "HighRiskCandidate"
                    && item.ReasonCode == "HIGH_RISK_NO_ARCHIVE");

            await AssertFilesUnchangedAsync(seeded);
            await using var finalVerification = CreateContext();
            var statuses = await finalVerification.StorageObjects
                .AsNoTracking()
                .ToDictionaryAsync(item => item.ObjectId, item => item.LocalStorageStatus);
            Assert.All(seeded.AllObjectIds, objectId => Assert.Equal(LocalStorageStatus.Persisted, statuses[objectId]));
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    private async Task<CleanupSeedResult> SeedCleanupObjectsAsync(SpoolLayout layout)
    {
        var nodeId = Guid.NewGuid();
        var archiveVolumeId = Guid.NewGuid();
        var eligibleId = Guid.NewGuid();
        var incompleteId = Guid.NewGuid();
        var notExpiredId = Guid.NewGuid();
        var noArchiveId = Guid.NewGuid();
        const long eligibleSize = 1024;
        const long incompleteSize = 2048;
        const long notExpiredSize = 3072;
        const long noArchiveSize = 4096;
        var now = DateTimeOffset.UtcNow;
        var old = now.AddDays(-200);

        var entries = new[]
        {
            new SeedEntry(eligibleId, eligibleSize, old),
            new SeedEntry(incompleteId, incompleteSize, old),
            new SeedEntry(notExpiredId, notExpiredSize, now),
            new SeedEntry(noArchiveId, noArchiveSize, old),
        };
        var paths = new Dictionary<Guid, string>();
        foreach (var entry in entries)
        {
            var relativePath = SpoolLayout.GetObjectRelativePath(entry.ObjectId);
            var fullPath = layout.ResolvePath(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            await File.WriteAllBytesAsync(fullPath, new byte[entry.Size]);
            paths[entry.ObjectId] = relativePath;
        }

        await using (var context = CreateContext())
        {
            context.DicomNodes.Add(new DicomNode
            {
                Id = nodeId,
                Name = "Cleanup Destination",
                AeTitle = $"DL{Guid.NewGuid():N}"[..16],
                Host = "127.0.0.1",
                Port = 11112,
                Role = DicomNodeRole.Remote,
                Enabled = true,
            });
            context.StorageVolumes.Add(new StorageVolume
            {
                Id = archiveVolumeId,
                Path = $"archive://cleanup-{archiveVolumeId:N}",
                Kind = StorageVolumeKind.Remote,
                Capacity = 100_000_000,
                FreeBytes = 90_000_000,
                Status = StorageVolumeStatus.Normal,
                LastCheckedAt = now,
            });
            foreach (var entry in entries)
            {
                var uid = $"2.25.{entry.ObjectId:N}";
                context.DicomObjects.Add(new DicomObject
                {
                    Id = entry.ObjectId,
                    SopInstanceUid = uid,
                    SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
                    StudyUid = "2.25.1",
                    SeriesUid = "2.25.2",
                    Modality = "OT",
                    FilePath = paths[entry.ObjectId],
                    Size = entry.Size,
                    Checksum = new string('A', 64),
                    SourceAeTitle = "TEST_SCU",
                    ReceivedAt = entry.CreatedAt,
                });
                context.StorageObjects.Add(new StorageObject
                {
                    ObjectId = entry.ObjectId,
                    LocalPath = paths[entry.ObjectId],
                    LocalSize = entry.Size,
                    ChecksumAlgorithm = "SHA-256",
                    ChecksumValue = new string('A', 64),
                    LocalStorageStatus = LocalStorageStatus.Persisted,
                    ArchiveStatus = ArchiveStatus.NotArchived,
                    LocalCreatedAt = entry.CreatedAt,
                });
            }

            context.TransferJobs.AddRange(
                new TransferJob
                {
                    ObjectId = eligibleId,
                    DestinationId = nodeId,
                    Status = TransferJobStatus.Delivered,
                    Attempts = 1,
                    StatusChangedAt = old,
                    CreatedAt = old,
                },
                new TransferJob
                {
                    ObjectId = incompleteId,
                    DestinationId = nodeId,
                    Status = TransferJobStatus.RetryWait,
                    Attempts = 1,
                    StatusChangedAt = old,
                    CreatedAt = old,
                },
                new TransferJob
                {
                    ObjectId = notExpiredId,
                    DestinationId = nodeId,
                    Status = TransferJobStatus.Delivered,
                    Attempts = 1,
                    StatusChangedAt = now,
                    CreatedAt = now,
                },
                new TransferJob
                {
                    ObjectId = noArchiveId,
                    DestinationId = nodeId,
                    Status = TransferJobStatus.Delivered,
                    Attempts = 1,
                    StatusChangedAt = old,
                    CreatedAt = old,
                });
            context.ArchiveCopies.AddRange(
                new ArchiveCopy
                {
                    ObjectId = eligibleId,
                    VolumeId = archiveVolumeId,
                    RemotePath = "remote/eligible.dcm",
                    Size = eligibleSize,
                    Checksum = "A",
                    Status = ArchiveCopyStatus.Verified,
                    VerifiedAt = now,
                },
                new ArchiveCopy
                {
                    ObjectId = incompleteId,
                    VolumeId = archiveVolumeId,
                    RemotePath = "remote/incomplete.dcm",
                    Size = incompleteSize,
                    Checksum = "A",
                    Status = ArchiveCopyStatus.Verified,
                    VerifiedAt = now,
                },
                new ArchiveCopy
                {
                    ObjectId = notExpiredId,
                    VolumeId = archiveVolumeId,
                    RemotePath = "remote/not-expired.dcm",
                    Size = notExpiredSize,
                    Checksum = "A",
                    Status = ArchiveCopyStatus.Verified,
                    VerifiedAt = now,
                });
            await context.SaveChangesAsync();
        }

        var files = paths.ToDictionary(pair => pair.Key, pair => layout.ResolvePath(pair.Value));
        return new CleanupSeedResult(
            eligibleId,
            noArchiveId,
            eligibleSize,
            noArchiveSize,
            files,
            [eligibleId, incompleteId, notExpiredId, noArchiveId]);
    }

    private async Task AssertFilesUnchangedAsync(CleanupSeedResult seeded)
    {
        foreach (var (objectId, path) in seeded.Files)
        {
            Assert.True(File.Exists(path), $"Dry-run must not delete spool file for {objectId:D}: {path}");
        }

        var expectedSizes = new Dictionary<Guid, long>
        {
            [seeded.EligibleObjectId] = seeded.EligibleSize,
            [seeded.NoArchiveObjectId] = seeded.NoArchiveSize,
        };
        foreach (var (objectId, size) in expectedSizes)
        {
            Assert.Equal(size, new FileInfo(seeded.Files[objectId]).Length);
        }

        await using var context = CreateContext();
        var eligibleStorage = await context.StorageObjects
            .AsNoTracking()
            .SingleAsync(item => item.ObjectId == seeded.EligibleObjectId);
        Assert.Equal(LocalStorageStatus.Persisted, eligibleStorage.LocalStorageStatus);
        Assert.Null(eligibleStorage.LocalDeletedAt);
    }

    private async Task<(BackgroundProcess Process, HttpClient Client)> StartApiAsync(
        string dataRoot,
        string instanceName,
        int? retentionDays = null)
    {
        var apiDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.ApiHost");
        var apiPort = ProcessHelpers.GetFreePort();
        var listenUrl = $"http://127.0.0.1:{apiPort.ToString(CultureInfo.InvariantCulture)}";
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Api__ListenUrl"] = listenUrl,
            ["Gateway__InstanceName"] = instanceName,
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot);
        if (retentionDays.HasValue)
        {
            environment["Storage__RetentionDays"] = retentionDays.Value.ToString(CultureInfo.InvariantCulture);
        }

        var process = BackgroundProcess.Start(
            "dotnet",
            [apiDll],
            Path.GetDirectoryName(apiDll),
            environment);
        await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
        return (process, await AuthIntegrationHelper.LoginAsync(listenUrl));
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private static DateTimeOffset TruncateToMilliseconds(DateTimeOffset value)
    {
        var remainder = value.Ticks % TimeSpan.TicksPerMillisecond;
        return new DateTimeOffset(value.Ticks - remainder, value.Offset);
    }

    private static string CreateWorkRoot(string prefix)
    {
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workRoot);
        return workRoot;
    }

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
            // Best-effort cleanup.
        }
    }

    private sealed record StorageEventListResponse(
        StorageEventDto[] Items,
        int Page,
        int PageSize,
        int Total);

    private sealed record CleanupJobListResponse(
        CleanupJobDto[] Items,
        int Page,
        int PageSize,
        int Total);

    private sealed record SeedEntry(Guid ObjectId, long Size, DateTimeOffset CreatedAt);

    private sealed record CleanupSeedResult(
        Guid EligibleObjectId,
        Guid NoArchiveObjectId,
        long EligibleSize,
        long NoArchiveSize,
        IReadOnlyDictionary<Guid, string> Files,
        IReadOnlyList<Guid> AllObjectIds);

    private sealed record StorageStatusDto(
        Guid VolumeId,
        string Path,
        string Status,
        bool ReceptionAllowed,
        long CapacityBytes,
        long FreeBytes,
        double FreePercent,
        long SpoolUsedBytes,
        long ReservedBytes,
        DateTimeOffset? LastCheckedAt,
        DateTimeOffset? StateChangedAt,
        StorageThresholdsDto Thresholds,
        StorageRejectionDto? LastRejection);

    private sealed record StorageThresholdsDto(
        double WarningFreePercent,
        double CriticalFreePercent,
        long MinimumFreeSpaceBytes,
        long EmergencyReserveBytes,
        double RecoveryHysteresisPercent,
        long RecoveryBufferBytes,
        long InitialReservationBytes,
        long ReservationIncrementBytes,
        long ReceiveGuardChunkBytes);

    private sealed record StorageRejectionDto(
        string EventType,
        string? ReasonCode,
        string? ReasonMessage,
        DateTimeOffset OccurredAt,
        string? SopInstanceUid);

    private sealed record StorageEventDto(
        Guid? Id,
        Guid? VolumeId,
        string EventType,
        string? FromStatus,
        string? ToStatus,
        string? ReasonCode,
        string? ReasonMessage,
        long CapacityBytes,
        long FreeBytes,
        long ReservedBytes,
        double? ThresholdPercent,
        long? ThresholdBytes,
        string? SopInstanceUid,
        DateTimeOffset OccurredAt);

    private sealed record StoragePolicyDto(
        int RetentionDays,
        TimeOnly? SyncWindowStart,
        TimeOnly? SyncWindowEnd,
        bool CleanupEnabled,
        bool AllowCleanupWithoutArchive);

    private sealed record CleanupJobDto(
        Guid Id,
        string Mode,
        string Status,
        int CandidateCount,
        long CandidateBytes,
        int DeletedCount,
        DateTimeOffset? StartedAt,
        DateTimeOffset? FinishedAt);

    private sealed record CleanupDryRunCandidateDto(
        Guid ObjectId,
        string? SopInstanceUid,
        long SizeBytes,
        string Decision,
        string ReasonCode);

    private sealed record CleanupDryRunDto(
        Guid Id,
        string Mode,
        string Status,
        int CandidateCount,
        long CandidateBytes,
        int DeletedCount,
        DateTimeOffset? StartedAt,
        DateTimeOffset? FinishedAt,
        int HighRiskCandidateCount,
        IReadOnlyList<CleanupDryRunCandidateDto> Candidates);

    private sealed class TestContextFactory(Func<GatewayDbContext> factory) : IDbContextFactory<GatewayDbContext>
    {
        public GatewayDbContext CreateDbContext() => factory();
    }
}
