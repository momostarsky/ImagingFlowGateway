using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Lifecycle;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using ImagingFlow.Gateway.Routing;
using ImagingFlow.Gateway.Storage;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Api;

/// <summary>
/// M5 存储生命周期端到端集成：归档同步（真实 PostgreSQL 状态与本地/远端文件）、受保护清理、归档恢复与 API 查询/鉴权。
/// </summary>
public sealed class M5ArchiveLifecycleIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ArchiveSyncCleanupRestoreAndApiQueries_WorkEndToEnd()
    {
        await ResetLifecycleDataAsync();

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m5-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var remoteRoot = Path.Combine(workRoot, "remote");
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(remoteRoot);
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();

        try
        {
            var now = DateTimeOffset.UtcNow;
            var localNow = now.ToLocalTime();
            var archiveOptions = new StorageArchiveOptions
            {
                Enabled = true,
                RemoteRootPath = remoteRoot,
                WindowStart = localNow.AddHours(-1).ToString("HH:mm", CultureInfo.InvariantCulture),
                WindowEnd = localNow.AddHours(2).ToString("HH:mm", CultureInfo.InvariantCulture),
                ChunkSizeBytes = 4,
                MaxObjectsPerBatch = 10,
                MaxBytesPerBatch = 1_000_000,
                PollIntervalSeconds = 1,
                OperationTimeoutSeconds = 5,
            };
            var storageOptions = new StorageOptions
            {
                Archive = archiveOptions,
                CleanupPollIntervalSeconds = 1,
                CleanupMaxObjectsPerBatch = 10,
                CleanupMaxBytesPerBatch = 1_000_000,
            };
            var options = new StorageOptions
            {
                Archive = new StorageArchiveOptions
                {
                    RemoteRootPath = remoteRoot,
                    RestoreJobRoutingMode = ArchiveRestoreJobRoutingMode.None,
                },
            };

            var objectId = Guid.NewGuid();
            var uidBytes = objectId.ToByteArray();
            var uidSuffix = string.Join(
                '.',
                Enumerable.Range(0, 4).Select(index => BitConverter.ToUInt32(uidBytes, index * 4).ToString(CultureInfo.InvariantCulture)));
            var sopUid = $"2.25.{uidSuffix}";
            var studyUid = $"2.26.{uidSuffix}";
            var seriesUid = $"2.27.{uidSuffix}";
            var localRelativePath = SpoolLayout.GetObjectRelativePath(objectId);
            var localFullPath = layout.ResolvePath(localRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(localFullPath)!);
            var payload = "M5-end-to-end-archive-payload"u8.ToArray();
            await File.WriteAllBytesAsync(localFullPath, payload);
            var checksum = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();
            var old = now.AddDays(-10);
            var nodeId = Guid.NewGuid();
            await using (var context = CreateContext())
            {
                context.DicomNodes.Add(new DicomNode
                {
                    Id = nodeId,
                    Name = "M5 Destination",
                    AeTitle = $"M5{Guid.NewGuid():N}"[..16],
                    Host = "127.0.0.1",
                    Port = 11112,
                    Role = DicomNodeRole.Remote,
                    Enabled = true,
                });
                context.DicomObjects.Add(new DicomObject
                {
                    Id = objectId,
                    SopInstanceUid = sopUid,
                    SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
                    StudyUid = studyUid,
                    SeriesUid = seriesUid,
                    Modality = "OT",
                    FilePath = localRelativePath,
                    Size = payload.Length,
                    Checksum = checksum,
                    SourceAeTitle = "TEST_SCU",
                    ReceivedAt = old,
                });
                context.StorageObjects.Add(new StorageObject
                {
                    ObjectId = objectId,
                    LocalPath = localRelativePath,
                    LocalSize = payload.Length,
                    ChecksumAlgorithm = "SHA-256",
                    ChecksumValue = checksum,
                    LocalStorageStatus = LocalStorageStatus.Persisted,
                    ArchiveStatus = ArchiveStatus.NotArchived,
                    LocalCreatedAt = old,
                });
                context.TransferJobs.Add(new TransferJob
                {
                    ObjectId = objectId,
                    DestinationId = nodeId,
                    Status = TransferJobStatus.Delivered,
                    Attempts = 1,
                    StatusChangedAt = old,
                    CreatedAt = old,
                });
                await context.SaveChangesAsync();
            }

            var factory = new TestContextFactory(CreateContext);
            var auditWriter = new AuditEventWriter(factory);
            var policyStore = new StoragePolicyStore(factory, storageOptions, auditWriter);
            var jobStore = new ArchiveJobStore(factory);
            var candidateSource = new ArchiveCandidateSource(factory);
            var remoteVolumeStore = new RemoteStorageVolumeStore(factory);
            var adapter = new MountedFileSystemRemoteAdapter(remoteRoot, TimeSpan.FromSeconds(5));
            var completionService = new ArchiveCompletionService(jobStore, adapter);
            var jobService = new ArchiveJobService(jobStore, candidateSource, policyStore, storageOptions, auditWriter: auditWriter);
            var syncWorker = new StorageSyncWorker(
                storageOptions,
                jobStore,
                jobService,
                adapter,
                remoteVolumeStore,
                completionService,
                layout.ResolvePath,
                policyStore,
                auditWriter: auditWriter,
                alertStore: new AlertStore(factory));

            var syncResult = await syncWorker.RunCycleAsync(CancellationToken.None);
            Assert.Equal(SyncCycleOutcome.Completed, syncResult.Outcome);
            Assert.Equal(1, syncResult.CompletedObjects);
            Assert.Equal(0, syncResult.FailedObjects);
            Assert.NotNull(syncResult.JobId);
            Assert.True(File.Exists(localFullPath));
            string remotePath;
            await using (var context = CreateContext())
            {
                var copy = await context.ArchiveCopies.AsNoTracking().SingleAsync(item => item.ObjectId == objectId);
                Assert.Equal(ArchiveCopyStatus.Verified, copy.Status);
                Assert.Equal(payload.Length, copy.Size);
                Assert.Equal(checksum, copy.Checksum, ignoreCase: true);
                Assert.NotNull(copy.VerifiedAt);
                remotePath = copy.RemotePath;
                var storage = await context.StorageObjects.AsNoTracking().SingleAsync(item => item.ObjectId == objectId);
                Assert.Equal(ArchiveStatus.Archived, storage.ArchiveStatus);
                Assert.NotNull(storage.ArchiveVerifiedAt);
                var audit = await context.AuditEvents.AsNoTracking().SingleAsync(item => item.Action == ArchiveAuditActions.Verified);
                Assert.Equal(AuditOutcome.Success, audit.Outcome);
            }

            Assert.True(File.Exists(Path.Combine(remoteRoot, remotePath)));

            var policyUpdated = await policyStore.UpdateAsync(
                new StoragePolicySnapshot(1, null, null, CleanupEnabled: true, AllowCleanupWithoutArchive: false),
                confirmHighRisk: false,
                CancellationToken.None);
            Assert.Equal(StoragePolicyUpdateStatus.Success, policyUpdated.Status);

            var cleanupStore = new CleanupExecutionStore(factory);
            var cleanupService = new ProtectedCleanupService(
                storageOptions,
                policyStore,
                cleanupStore,
                layout.ResolvePath,
                new FileSystemCleanupFileDeleter(),
                auditWriter: auditWriter);
            var cleanupResult = await cleanupService.RunOnceAsync(CancellationToken.None);
            Assert.Equal(CleanupRunOutcome.Completed, cleanupResult.Outcome);
            Assert.Equal(1, cleanupResult.DeletedCount);
            Assert.Equal(payload.Length, cleanupResult.DeletedBytes);
            var cleanupJob = Assert.Single(cleanupResult.Jobs);
            Assert.Equal(CleanupJobStatus.Completed, cleanupJob.Status);
            Assert.False(File.Exists(localFullPath));
            await using (var context = CreateContext())
            {
                var storage = await context.StorageObjects.AsNoTracking().SingleAsync(item => item.ObjectId == objectId);
                Assert.Equal(LocalStorageStatus.Deleted, storage.LocalStorageStatus);
                Assert.NotNull(storage.LocalDeletedAt);
                var record = await context.CleanupRecords.AsNoTracking().SingleAsync(item => item.CleanupJobId == cleanupJob.Id);
                Assert.Equal(CleanupRecordOutcome.Deleted, record.Outcome);
                Assert.Equal(objectId, record.ObjectId);
            }

            var restoreService = new ArchiveRestoreService(
                new RestoreCandidateSource(factory),
                new RestoreCommitStore(factory, options, new ThrowingRoutingEngine()),
                adapter,
                new RestorePathResolver(new GatewayOptions { DataRootPath = dataRoot }));
            var restoreResult = await restoreService.RestoreAsync(studyUid, null, "integration-tester", CancellationToken.None);
            Assert.True(
                restoreResult.Success,
                $"restore failed: {restoreResult.ErrorCode} {restoreResult.ErrorMessage} items={string.Join("; ", restoreResult.Items.Select(item => $"{item.ErrorCode}:{item.ErrorMessage}"))}");
            Assert.Equal(1, restoreResult.RestoredCount);
            Assert.Equal(0, restoreResult.Items.Single().CreatedJobCount);
            Assert.True(File.Exists(localFullPath));
            Assert.Equal(payload, await File.ReadAllBytesAsync(localFullPath));
            await using (var context = CreateContext())
            {
                var storage = await context.StorageObjects.AsNoTracking().SingleAsync(item => item.ObjectId == objectId);
                Assert.Equal(LocalStorageStatus.Persisted, storage.LocalStorageStatus);
                Assert.Null(storage.LocalDeletedAt);
                Assert.Contains(
                    await context.AuditEvents.AsNoTracking().Where(item => item.Action == ArchiveAuditActions.Restored).ToListAsync(),
                    item => item.Resource.Contains(objectId.ToString(), StringComparison.OrdinalIgnoreCase));
            }

            var api = await StartApiAsync(dataRoot, remoteRoot, "m5-archive-api");
            await using var apiProcess = api.Process;
            using var client = api.Client;

            var jobsResponse = await client.GetAsync("/api/v1/archive/jobs?pageSize=5");
            Assert.Equal(HttpStatusCode.OK, jobsResponse.StatusCode);
            Assert.Contains(
                syncResult.JobId!.Value.ToString(),
                await jobsResponse.Content.ReadAsStringAsync(),
                StringComparison.OrdinalIgnoreCase);

            var invalidQuery = await client.GetAsync("/api/v1/archive/jobs?status=NotAStatus");
            Assert.Equal(HttpStatusCode.BadRequest, invalidQuery.StatusCode);
            Assert.Contains("ARCHIVE_QUERY_INVALID", await invalidQuery.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            var copyResponse = await client.GetAsync($"/api/v1/archive/copies/{sopUid}");
            Assert.Equal(HttpStatusCode.OK, copyResponse.StatusCode);
            Assert.Contains("Verified", await copyResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            var missingRetry = await client.PostAsync($"/api/v1/archive/jobs/{Guid.NewGuid():D}/retry", content: null);
            Assert.Equal(HttpStatusCode.NotFound, missingRetry.StatusCode);

            var invalidRestore = await client.PostAsJsonAsync("/api/v1/archive/restore", new { });
            var invalidBody = await invalidRestore.Content.ReadAsStringAsync();
            Assert.True(
                invalidRestore.StatusCode == HttpStatusCode.BadRequest,
                $"invalid restore returned {(int)invalidRestore.StatusCode}: {invalidBody}\n{api.Process.Output}");

            var missingRestore = await client.PostAsJsonAsync(
                "/api/v1/archive/restore",
                new { studyInstanceUid = "2.25.999999999" });
            Assert.Equal(HttpStatusCode.NotFound, missingRestore.StatusCode);

            var recordsResponse = await client.GetAsync($"/api/v1/cleanup/jobs/{cleanupJob.Id:D}/records");
            Assert.Equal(HttpStatusCode.OK, recordsResponse.StatusCode);
            var recordsJson = await recordsResponse.Content.ReadAsStringAsync();
            Assert.Contains("Deleted", recordsJson, StringComparison.Ordinal);
            Assert.Contains(objectId.ToString(), recordsJson, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task WindowEnd_InterruptsCurrentObjectAfterChunkAndNextWindowResumes()
    {
        await ResetLifecycleDataAsync();

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m5-window-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var remoteRoot = Path.Combine(workRoot, "remote");
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(remoteRoot);
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();

        try
        {
            var now = DateTimeOffset.UtcNow;
            var localNoon = DateTime.SpecifyKind(DateTime.Today.AddHours(12), DateTimeKind.Unspecified);
            var openUtc = new DateTimeOffset(localNoon, TimeZoneInfo.Local.GetUtcOffset(localNoon)).ToUniversalTime();
            var closedUtc = openUtc.AddHours(2);
            var nextDayOpenUtc = openUtc.AddDays(1);
            var timeProvider = new ManualTimeProvider(openUtc);
            var archiveOptions = new StorageArchiveOptions
            {
                Enabled = true,
                RemoteRootPath = remoteRoot,
                WindowStart = "11:00",
                WindowEnd = "13:00",
                ChunkSizeBytes = 4,
                MaxObjectsPerBatch = 10,
                MaxBytesPerBatch = 1_000_000,
                PollIntervalSeconds = 1,
                OperationTimeoutSeconds = 5,
            };
            var storageOptions = new StorageOptions { Archive = archiveOptions };
            var entry = await SeedObjectAsync(layout, now);
            var factory = new TestContextFactory(CreateContext);
            var auditWriter = new AuditEventWriter(factory);
            var policyStore = new StoragePolicyStore(factory, storageOptions, auditWriter);
            var jobStore = new ArchiveJobStore(factory);
            var candidateSource = new ArchiveCandidateSource(factory);
            var remoteVolumeStore = new RemoteStorageVolumeStore(factory);
            var realAdapter = new MountedFileSystemRemoteAdapter(remoteRoot, TimeSpan.FromSeconds(5));
            var jobService = new ArchiveJobService(
                jobStore,
                candidateSource,
                policyStore,
                storageOptions,
                timeProvider,
                auditWriter);

            StorageSyncWorker CreateWorker(IRemoteStorageAdapter adapter) => new(
                storageOptions,
                jobStore,
                jobService,
                adapter,
                remoteVolumeStore,
                new ArchiveCompletionService(jobStore, adapter),
                layout.ResolvePath,
                policyStore,
                timeProvider,
                auditWriter,
                new AlertStore(factory));

            var interruptingAdapter = new InterruptAfterFirstChunkAdapter(
                realAdapter,
                () => timeProvider.SetUtcNow(closedUtc));
            var interrupted = await CreateWorker(interruptingAdapter).RunCycleAsync(CancellationToken.None);
            Assert.Equal(SyncCycleOutcome.Cancelled, interrupted.Outcome);
            Assert.Equal(ArchiveAttemptErrorCodes.WindowEnded, interrupted.ErrorCode);
            Assert.Equal(0, interrupted.CompletedObjects);
            Assert.NotNull(interrupted.JobId);
            Assert.True(File.Exists(entry.LocalFullPath));
            var resumePath = Directory.GetFiles(remoteRoot, "*.dcm", SearchOption.AllDirectories).Single();
            Assert.Equal(4, new FileInfo(resumePath).Length);

            await using (var context = CreateContext())
            {
                var job = await context.ArchiveJobs.AsNoTracking().SingleAsync(item => item.Id == interrupted.JobId);
                Assert.Equal(ArchiveJobStatus.Cancelled, job.Status);
                Assert.NotNull(job.CancelledAt);
                var attempt = await context.ArchiveAttempts.AsNoTracking()
                    .SingleAsync(item => item.ObjectId == entry.ObjectId);
                Assert.Equal(ArchiveAttemptErrorCodes.WindowEnded, attempt.ErrorCode);
                Assert.Equal(4, attempt.ResumeOffset);
                Assert.Equal(4, attempt.BytesTransferred);
                var interruptedStorage = await context.StorageObjects.AsNoTracking()
                    .SingleAsync(item => item.ObjectId == entry.ObjectId);
                Assert.Equal(ArchiveStatus.Failed, interruptedStorage.ArchiveStatus);
                Assert.Null(interruptedStorage.ArchiveVerifiedAt);
            }

            timeProvider.SetUtcNow(nextDayOpenUtc);
            var resumed = await CreateWorker(realAdapter).RunCycleAsync(CancellationToken.None);
            Assert.Equal(SyncCycleOutcome.Completed, resumed.Outcome);
            Assert.Equal(1, resumed.CompletedObjects);
            Assert.Equal(0, resumed.FailedObjects);
            Assert.Equal(entry.Payload, await File.ReadAllBytesAsync(resumePath));
            await using (var context = CreateContext())
            {
                var copy = await context.ArchiveCopies.AsNoTracking().SingleAsync(item => item.ObjectId == entry.ObjectId);
                Assert.Equal(ArchiveCopyStatus.Verified, copy.Status);
                var attempts = await context.ArchiveAttempts.AsNoTracking()
                    .Where(item => item.ObjectId == entry.ObjectId)
                    .OrderBy(item => item.Id)
                    .ToListAsync();
                Assert.Equal(2, attempts.Count);
                Assert.Contains(
                    attempts,
                    item => item.Result == ArchiveAttemptResult.Failure && item.ErrorCode == ArchiveAttemptErrorCodes.WindowEnded);
                Assert.Contains(attempts, item => item.Result == ArchiveAttemptResult.Success);
            }
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task TamperedRemote_FailsArchiveVerificationAndRestoreWithoutLosingLocalCopy()
    {
        await ResetLifecycleDataAsync();

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m5-tamper-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var remoteRoot = Path.Combine(workRoot, "remote");
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(remoteRoot);
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();

        try
        {
            var now = DateTimeOffset.UtcNow;
            var localNow = now.ToLocalTime();
            var archiveOptions = new StorageArchiveOptions
            {
                Enabled = true,
                RemoteRootPath = remoteRoot,
                WindowStart = localNow.AddHours(-1).ToString("HH:mm", CultureInfo.InvariantCulture),
                WindowEnd = localNow.AddHours(2).ToString("HH:mm", CultureInfo.InvariantCulture),
                ChunkSizeBytes = 4,
                MaxObjectsPerBatch = 10,
                MaxBytesPerBatch = 1_000_000,
                PollIntervalSeconds = 1,
                OperationTimeoutSeconds = 5,
                RetryBaseDelaySeconds = 0,
            };
            var storageOptions = new StorageOptions { Archive = archiveOptions };
            var restoreOptions = new StorageOptions
            {
                Archive = new StorageArchiveOptions
                {
                    RemoteRootPath = remoteRoot,
                    RestoreJobRoutingMode = ArchiveRestoreJobRoutingMode.None,
                },
            };

            var baseObject = await SeedObjectAsync(layout, now);
            var factory = new TestContextFactory(CreateContext);
            var auditWriter = new AuditEventWriter(factory);
            var policyStore = new StoragePolicyStore(factory, storageOptions, auditWriter);
            var jobStore = new ArchiveJobStore(factory);
            var candidateSource = new ArchiveCandidateSource(factory);
            var remoteVolumeStore = new RemoteStorageVolumeStore(factory);
            var realAdapter = new MountedFileSystemRemoteAdapter(remoteRoot, TimeSpan.FromSeconds(5));
            var jobService = new ArchiveJobService(
                jobStore,
                candidateSource,
                policyStore,
                storageOptions,
                auditWriter: auditWriter);

            StorageSyncWorker CreateSyncWorker(IRemoteStorageAdapter adapter) => new(
                storageOptions,
                jobStore,
                jobService,
                adapter,
                remoteVolumeStore,
                new ArchiveCompletionService(jobStore, adapter),
                layout.ResolvePath,
                policyStore,
                auditWriter: auditWriter,
                alertStore: new AlertStore(factory));

            var baseline = await CreateSyncWorker(realAdapter).RunCycleAsync(CancellationToken.None);
            Assert.Equal(SyncCycleOutcome.Completed, baseline.Outcome);
            Assert.Equal(1, baseline.CompletedObjects);

            var corruptEntry = await SeedObjectAsync(layout, now);
            var corruptingAdapter = new CorruptingWriteAdapter(realAdapter);
            var tamperedSync = await CreateSyncWorker(corruptingAdapter).RunCycleAsync(CancellationToken.None);
            Assert.Equal(SyncCycleOutcome.Failed, tamperedSync.Outcome);
            Assert.Equal(0, tamperedSync.CompletedObjects);
            Assert.Equal(1, tamperedSync.FailedObjects);
            Assert.True(File.Exists(corruptEntry.LocalFullPath));
            await using (var context = CreateContext())
            {
                var storage = await context.StorageObjects.AsNoTracking().SingleAsync(item => item.ObjectId == corruptEntry.ObjectId);
                Assert.Equal(ArchiveStatus.Failed, storage.ArchiveStatus);
                Assert.Null(storage.ArchiveVerifiedAt);
                var copy = await context.ArchiveCopies.AsNoTracking().SingleAsync(item => item.ObjectId == corruptEntry.ObjectId);
                Assert.Equal(ArchiveCopyStatus.Failed, copy.Status);
                var attempt = await context.ArchiveAttempts.AsNoTracking()
                    .Where(item => item.ObjectId == corruptEntry.ObjectId)
                    .OrderByDescending(item => item.Id)
                    .FirstAsync();
                Assert.Equal(ArchiveAttemptErrorCodes.ChecksumMismatch, attempt.ErrorCode);
                Assert.Contains(
                    await context.AlertEvents.AsNoTracking().Where(item => item.AlertType == ArchiveAlertTypes.SyncFailed).ToListAsync(),
                    item => item.DedupKey.Contains(corruptEntry.ObjectId.ToString(), StringComparison.OrdinalIgnoreCase));
            }

            string baselineRemotePath;
            await using (var context = CreateContext())
            {
                baselineRemotePath = (await context.ArchiveCopies.AsNoTracking()
                    .SingleAsync(item => item.ObjectId == baseObject.ObjectId)).RemotePath;
            }
            var baselineRemoteFullPath = Path.Combine(remoteRoot, baselineRemotePath);
            var remoteBytes = await File.ReadAllBytesAsync(baselineRemoteFullPath);
            remoteBytes[0] ^= 0xFF;
            await File.WriteAllBytesAsync(baselineRemoteFullPath, remoteBytes);

            var restoreService = new ArchiveRestoreService(
                new RestoreCandidateSource(factory),
                new RestoreCommitStore(factory, restoreOptions, new ThrowingRoutingEngine()),
                realAdapter,
                new RestorePathResolver(new GatewayOptions { DataRootPath = dataRoot }));
            var restoreResult = await restoreService.RestoreAsync(
                baseObject.StudyUid,
                null,
                "integration-tester",
                CancellationToken.None);
            Assert.False(restoreResult.Success);
            Assert.Equal(0, restoreResult.RestoredCount);
            Assert.Equal(1, restoreResult.FailedCount);
            var item = Assert.Single(restoreResult.Items);
            Assert.Equal(ArchiveErrorCodes.RestoreChecksumMismatch, item.ErrorCode);
            Assert.Equal(baseObject.Payload, await File.ReadAllBytesAsync(baseObject.LocalFullPath));
            await using (var context = CreateContext())
            {
                var storage = await context.StorageObjects.AsNoTracking().SingleAsync(row => row.ObjectId == baseObject.ObjectId);
                Assert.Equal(ArchiveStatus.Archived, storage.ArchiveStatus);
                Assert.Equal(LocalStorageStatus.Persisted, storage.LocalStorageStatus);
                Assert.Contains(
                    await context.AuditEvents.AsNoTracking()
                        .Where(row => row.Action == ArchiveAuditActions.RestoreFailed)
                        .ToListAsync(),
                    row => row.Resource.Contains(baseObject.ObjectId.ToString(), StringComparison.OrdinalIgnoreCase));
                Assert.Contains(
                    await context.AlertEvents.AsNoTracking().Where(row => row.AlertType == ArchiveAlertTypes.RestoreFailed).ToListAsync(),
                    row => row.TriggeredAt >= now);
            }
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    private async Task ResetLifecycleDataAsync()
    {
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
        await context.Database.ExecuteSqlRawAsync(
            "TRUNCATE TABLE alert_event, archive_attempt, archive_copy, archive_job, audit_event, cleanup_job, "
            + "cleanup_record, dicom_node, dicom_object, storage_object, storage_policy, storage_protection_event, "
            + "storage_volume, transfer_attempt, transfer_job RESTART IDENTITY CASCADE");
    }

    private async Task<SeededObject> SeedObjectAsync(SpoolLayout layout, DateTimeOffset now)
    {
        var objectId = Guid.NewGuid();
        var uidBytes = objectId.ToByteArray();
        var uidSuffix = string.Join(
            '.',
            Enumerable.Range(0, 4).Select(index => BitConverter.ToUInt32(uidBytes, index * 4).ToString(CultureInfo.InvariantCulture)));
        var sopUid = $"2.25.{uidSuffix}";
        var studyUid = $"2.26.{uidSuffix}";
        var seriesUid = $"2.27.{uidSuffix}";
        var localRelativePath = SpoolLayout.GetObjectRelativePath(objectId);
        var localFullPath = layout.ResolvePath(localRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(localFullPath)!);
        var payload = System.Text.Encoding.UTF8.GetBytes($"M5-tamper-{objectId:N}");
        await File.WriteAllBytesAsync(localFullPath, payload);
        var checksum = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();
        var old = now.AddDays(-10);
        var nodeId = Guid.NewGuid();
        await using var context = CreateContext();
        context.DicomNodes.Add(new DicomNode
        {
            Id = nodeId,
            Name = "M5 Destination",
            AeTitle = $"M5{Guid.NewGuid():N}"[..16],
            Host = "127.0.0.1",
            Port = 11112,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        });
        context.DicomObjects.Add(new DicomObject
        {
            Id = objectId,
            SopInstanceUid = sopUid,
            SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
            StudyUid = studyUid,
            SeriesUid = seriesUid,
            Modality = "OT",
            FilePath = localRelativePath,
            Size = payload.Length,
            Checksum = checksum,
            SourceAeTitle = "TEST_SCU",
            ReceivedAt = old,
        });
        context.StorageObjects.Add(new StorageObject
        {
            ObjectId = objectId,
            LocalPath = localRelativePath,
            LocalSize = payload.Length,
            ChecksumAlgorithm = "SHA-256",
            ChecksumValue = checksum,
            LocalStorageStatus = LocalStorageStatus.Persisted,
            ArchiveStatus = ArchiveStatus.NotArchived,
            LocalCreatedAt = old,
        });
        context.TransferJobs.Add(new TransferJob
        {
            ObjectId = objectId,
            DestinationId = nodeId,
            Status = TransferJobStatus.Delivered,
            Attempts = 1,
            StatusChangedAt = old,
            CreatedAt = old,
        });
        await context.SaveChangesAsync();
        return new SeededObject(objectId, sopUid, studyUid, localRelativePath, localFullPath, payload);
    }

    private async Task<(BackgroundProcess Process, HttpClient Client)> StartApiAsync(
        string dataRoot,
        string remoteRoot,
        string instanceName)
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
            ["Storage__Archive__RemoteRootPath"] = remoteRoot,
            ["Storage__Archive__OperationTimeoutSeconds"] = "5",
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot);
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
    }

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void SetUtcNow(DateTimeOffset value) => _utcNow = value;
    }

    private sealed class InterruptAfterFirstChunkAdapter(
        IRemoteStorageAdapter inner,
        Action onFirstWrite) : IRemoteStorageAdapter
    {
        private bool _interrupted;

        public string RootPath => inner.RootPath;

        public Task<RemoteStorageProbeResult> ProbeAsync(long requiredBytes, CancellationToken cancellationToken)
            => inner.ProbeAsync(requiredBytes, cancellationToken);

        public Task WriteChunkAsync(
            string remotePath,
            long offset,
            ReadOnlyMemory<byte> data,
            CancellationToken cancellationToken)
        {
            var task = inner.WriteChunkAsync(remotePath, offset, data, cancellationToken);
            if (!_interrupted)
            {
                _interrupted = true;
                onFirstWrite();
            }

            return task;
        }

        public Task<Stream> ReadAsync(string remotePath, long offset, CancellationToken cancellationToken)
            => inner.ReadAsync(remotePath, offset, cancellationToken);

        public Task<long> GetSizeAsync(string remotePath, CancellationToken cancellationToken)
            => inner.GetSizeAsync(remotePath, cancellationToken);

        public Task<bool> ExistsAsync(string remotePath, CancellationToken cancellationToken)
            => inner.ExistsAsync(remotePath, cancellationToken);

        public Task DeleteAsync(string remotePath, CancellationToken cancellationToken)
            => inner.DeleteAsync(remotePath, cancellationToken);
    }

    private sealed record SeededObject(
        Guid ObjectId,
        string SopUid,
        string StudyUid,
        string LocalRelativePath,
        string LocalFullPath,
        byte[] Payload);

    private sealed class CorruptingWriteAdapter(IRemoteStorageAdapter inner) : IRemoteStorageAdapter
    {
        private bool _corrupted;

        public string RootPath => inner.RootPath;

        public Task<RemoteStorageProbeResult> ProbeAsync(long requiredBytes, CancellationToken cancellationToken)
            => inner.ProbeAsync(requiredBytes, cancellationToken);

        public async Task WriteChunkAsync(
            string remotePath,
            long offset,
            ReadOnlyMemory<byte> data,
            CancellationToken cancellationToken)
        {
            await inner.WriteChunkAsync(remotePath, offset, data, cancellationToken);
            if (_corrupted)
            {
                return;
            }

            var fullPath = Path.Combine(inner.RootPath, remotePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
            {
                return;
            }

            var bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken);
            if (bytes.Length == 0)
            {
                return;
            }

            bytes[0] ^= 0xFF;
            await File.WriteAllBytesAsync(fullPath, bytes, cancellationToken);
            _corrupted = true;
        }

        public Task<Stream> ReadAsync(string remotePath, long offset, CancellationToken cancellationToken)
            => inner.ReadAsync(remotePath, offset, cancellationToken);

        public Task<long> GetSizeAsync(string remotePath, CancellationToken cancellationToken)
            => inner.GetSizeAsync(remotePath, cancellationToken);

        public Task<bool> ExistsAsync(string remotePath, CancellationToken cancellationToken)
            => inner.ExistsAsync(remotePath, cancellationToken);

        public Task DeleteAsync(string remotePath, CancellationToken cancellationToken)
            => inner.DeleteAsync(remotePath, cancellationToken);
    }

    private sealed class TestContextFactory(Func<GatewayDbContext> factory) : IDbContextFactory<GatewayDbContext>
    {
        public GatewayDbContext CreateDbContext() => factory();
    }

    private sealed class ThrowingRoutingEngine : IRoutingEngine
    {
        public Task<RoutingDecision> RouteAsync(CStoreMetadata metadata, CancellationToken cancellationToken)
            => throw new NotSupportedException("Routing must not be used with RestoreJobRoutingMode.None.");
    }
}
