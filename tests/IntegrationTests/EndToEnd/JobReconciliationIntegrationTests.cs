using System.Globalization;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using ImagingFlow.Gateway.Storage;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

/// <summary>
/// 验证 M3-T4 启动 reconciliation 报告过期租约回收与 spool 扫描结果，且重复启动不会重复标记缺失对象或重复写事件。
/// </summary>
public sealed class JobReconciliationIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    [Fact]
    public async Task WorkerStartup_ReportsReconciliation_AndDoesNotRepeatMissingObjectMarking()
    {
        DicomRuntime.EnsureInitialized();

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-reconcile-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();

        var destinationPort = ProcessHelpers.GetFreePort();
        var firstGatewayPort = ProcessHelpers.GetFreePort();
        var secondGatewayPort = GetDistinctPort(firstGatewayPort);
        BackgroundProcess? firstWorker = null;
        try
        {
            var seed = await SeedAsync(layout, workRoot, destinationPort);

            firstWorker = await StartWorkerAsync(dataRoot, firstGatewayPort);
            await ProcessHelpers.WaitForDicomEchoAsync(firstGatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));
            await WaitForOutputAsync(firstWorker, "Startup reconciliation completed.", TimeSpan.FromSeconds(10));

            var firstOutput = firstWorker.Output;
            Assert.Contains("ReclaimedJobs=1", firstOutput, StringComparison.Ordinal);
            Assert.Contains("QuarantinedFiles=3", firstOutput, StringComparison.Ordinal);
            Assert.Contains("MissingObjectFiles=1", firstOutput, StringComparison.Ordinal);
            Assert.Contains("InvalidObjectPaths=0", firstOutput, StringComparison.Ordinal);
            Assert.Contains("HasSpoolFindings=True", firstOutput, StringComparison.Ordinal);
            Assert.Contains("Startup reconciliation detected spool findings.", firstOutput, StringComparison.Ordinal);

            // 被回收的 InProgress 任务回到待投递并因目标不可达进入 RetryWait，不消耗额外虚拟尝试。
            var reclaimedJob = await WaitForJobAsync(
                seed.ExpiredJobId,
                job => job.Status == TransferJobStatus.RetryWait,
                TimeSpan.FromSeconds(30));
            Assert.NotNull(reclaimedJob);
            Assert.Equal(2, reclaimedJob!.Attempts);
            Assert.Null(reclaimedJob.LeaseOwner);
            Assert.Null(reclaimedJob.LeaseExpiresAt);
            Assert.False(string.IsNullOrWhiteSpace(reclaimedJob.LastErrorCode));

            Assert.False(File.Exists(seed.TempResiduePath));
            Assert.False(File.Exists(seed.IncomingResiduePath));
            Assert.False(File.Exists(seed.OrphanPath));
            Assert.True(File.Exists(seed.KnownObjectPath));

            int eventCountBeforeRestart;
            await using (var verification = CreateContext())
            {
                var missingStorage = await verification.StorageObjects
                    .AsNoTracking()
                    .SingleAsync(item => item.ObjectId == seed.MissingObjectId);
                Assert.Equal(LocalStorageStatus.Missing, missingStorage.LocalStorageStatus);

                var knownStorage = await verification.StorageObjects
                    .AsNoTracking()
                    .SingleAsync(item => item.ObjectId == seed.KnownObjectId);
                Assert.Equal(LocalStorageStatus.Persisted, knownStorage.LocalStorageStatus);

                var onDiskStoredObject = await verification.StorageObjects
                    .AsNoTracking()
                    .SingleOrDefaultAsync(item => item.ObjectId == seed.OrphanObjectId);
                Assert.Null(onDiskStoredObject);

                var consistencyEvents = await verification.StorageProtectionEvents
                    .AsNoTracking()
                    .Where(item => item.EventType == StorageProtectionEventType.StartupConsistency)
                    .ToListAsync();
                eventCountBeforeRestart = consistencyEvents.Count;
                Assert.Equal(4, consistencyEvents.Count);
                Assert.Single(consistencyEvents, item => item.ReasonCode == "MISSING_OBJECT_FILE");
                Assert.Single(consistencyEvents, item => item.ReasonCode == SpoolScanReasons.TempResidue);
                Assert.Single(consistencyEvents, item => item.ReasonCode == SpoolScanReasons.IncomingResidue);
                Assert.Single(consistencyEvents, item => item.ReasonCode == SpoolScanReasons.OrphanObject);

                var audits = await verification.AuditEvents
                    .AsNoTracking()
                    .Where(audit => audit.Resource == $"transfer_job:{seed.ExpiredJobId:D}")
                    .ToListAsync();
                Assert.Contains(audits, audit => audit.Action == TransferJobAuditActions.LeaseExpired);
            }

            await firstWorker.KillAsync();

            await using var secondWorker = await StartWorkerAsync(dataRoot, secondGatewayPort);
            await ProcessHelpers.WaitForDicomEchoAsync(secondGatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));
            await WaitForOutputAsync(secondWorker, "Startup reconciliation completed.", TimeSpan.FromSeconds(10));

            var secondOutput = secondWorker.Output;
            Assert.Contains("ReclaimedJobs=0", secondOutput, StringComparison.Ordinal);
            Assert.Contains("QuarantinedFiles=0", secondOutput, StringComparison.Ordinal);
            Assert.Contains("MissingObjectFiles=1", secondOutput, StringComparison.Ordinal);
            Assert.Contains("InvalidObjectPaths=0", secondOutput, StringComparison.Ordinal);
            Assert.Contains("HasSpoolFindings=True", secondOutput, StringComparison.Ordinal);

            await using (var verification = CreateContext())
            {
                var missingStorage = await verification.StorageObjects
                    .AsNoTracking()
                    .SingleAsync(item => item.ObjectId == seed.MissingObjectId);
                Assert.Equal(LocalStorageStatus.Missing, missingStorage.LocalStorageStatus);

                var consistencyEvents = await verification.StorageProtectionEvents
                    .AsNoTracking()
                    .Where(item => item.EventType == StorageProtectionEventType.StartupConsistency)
                    .ToListAsync();
                Assert.Equal(eventCountBeforeRestart, consistencyEvents.Count);
                Assert.Single(consistencyEvents, item => item.ReasonCode == "MISSING_OBJECT_FILE");

                var stillWaiting = await verification.TransferJobs
                    .AsNoTracking()
                    .SingleAsync(job => job.Id == seed.ExpiredJobId);
                Assert.Equal(TransferJobStatus.RetryWait, stillWaiting.Status);
                Assert.Equal(2, stillWaiting.Attempts);
            }
        }
        finally
        {
            if (firstWorker is not null)
            {
                await firstWorker.DisposeAsync();
            }

            TryDeleteDirectory(workRoot);
        }
    }

    private async Task<ReconciliationSeed> SeedAsync(SpoolLayout layout, string workRoot, int destinationPort)
    {
        var now = DateTimeOffset.UtcNow;
        var nodeId = Guid.NewGuid();
        var knownObjectId = Guid.NewGuid();
        var missingObjectId = Guid.NewGuid();
        var orphanObjectId = Guid.NewGuid();
        var jobId = Guid.NewGuid();

        var relativePath = SpoolLayout.GetObjectRelativePath(knownObjectId);
        var knownFullPath = layout.ResolvePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(knownFullPath)!);
        var fixtureKey = $"reconcile-{Guid.NewGuid():N}";
        var sourcePath = Path.Combine(workRoot, "source.dcm");
        SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = fixtureKey }, sourcePath);
        var uids = SyntheticDicomFixtureGenerator.CreateUids(fixtureKey);
        File.Copy(sourcePath, knownFullPath, overwrite: true);
        var knownSha = ProcessHelpers.ComputeSha256(knownFullPath);
        var knownSize = new FileInfo(knownFullPath).Length;

        var missingRelativePath = SpoolLayout.GetObjectRelativePath(missingObjectId);
        var orphanPath = layout.ResolvePath(SpoolLayout.GetObjectRelativePath(orphanObjectId));
        Directory.CreateDirectory(Path.GetDirectoryName(orphanPath)!);
        await File.WriteAllBytesAsync(orphanPath, [4, 5]);

        var tempResiduePath = Path.Combine(layout.TempPath, "interrupted.tmp");
        var incomingResiduePath = Path.Combine(layout.IncomingPath, "partial.dcm");
        await File.WriteAllBytesAsync(tempResiduePath, [6]);
        await File.WriteAllBytesAsync(incomingResiduePath, [7, 8]);

        await using var database = CreateContext();
        await database.Database.MigrateAsync();
        database.DicomNodes.Add(new DicomNode
        {
            Id = nodeId,
            Name = "Unreachable Destination",
            AeTitle = "DEST_SCP",
            Host = "127.0.0.1",
            Port = destinationPort,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        });
        database.DicomObjects.AddRange(
            CreateObject(knownObjectId, uids.Instance, relativePath, knownSize, knownSha, now.AddMinutes(-10)),
            CreateObject(missingObjectId, "2.25." + missingObjectId.ToString("N"), missingRelativePath, 3, "00", now.AddMinutes(-9)));
        database.StorageObjects.AddRange(
            new StorageObject
            {
                ObjectId = knownObjectId,
                LocalPath = relativePath,
                LocalSize = knownSize,
                ChecksumAlgorithm = "SHA-256",
                ChecksumValue = knownSha,
                LocalStorageStatus = LocalStorageStatus.Persisted,
                ArchiveStatus = ArchiveStatus.NotArchived,
                LocalCreatedAt = now.AddMinutes(-10),
            },
            new StorageObject
            {
                ObjectId = missingObjectId,
                LocalPath = missingRelativePath,
                LocalSize = 3,
                ChecksumAlgorithm = "SHA-256",
                ChecksumValue = "00",
                LocalStorageStatus = LocalStorageStatus.Persisted,
                ArchiveStatus = ArchiveStatus.NotArchived,
                LocalCreatedAt = now.AddMinutes(-9),
            });
        database.TransferJobs.Add(new TransferJob
        {
            Id = jobId,
            ObjectId = knownObjectId,
            DestinationId = nodeId,
            Status = TransferJobStatus.InProgress,
            Attempts = 1,
            LeaseOwner = "killed-worker:w0",
            LeaseExpiresAt = now.AddMinutes(-5),
            StatusChangedAt = now.AddMinutes(-5),
            CreatedAt = now.AddMinutes(-10),
        });
        await database.SaveChangesAsync();

        return new ReconciliationSeed(
            ExpiredJobId: jobId,
            KnownObjectId: knownObjectId,
            MissingObjectId: missingObjectId,
            OrphanObjectId: orphanObjectId,
            KnownObjectPath: knownFullPath,
            OrphanPath: orphanPath,
            TempResiduePath: tempResiduePath,
            IncomingResiduePath: incomingResiduePath);
    }

    private static DicomObject CreateObject(
        Guid objectId,
        string sopInstanceUid,
        string relativePath,
        long size,
        string sha256,
        DateTimeOffset receivedAt) => new()
        {
            Id = objectId,
            SopInstanceUid = sopInstanceUid,
            SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
            StudyUid = "2.25.1",
            SeriesUid = "2.25.2",
            Modality = "OT",
            FilePath = relativePath,
            Size = size,
            Checksum = sha256,
            SourceAeTitle = "TEST_SCU",
            ReceivedAt = receivedAt,
        };

    private async Task<BackgroundProcess> StartWorkerAsync(string dataRoot, int gatewayPort)
    {
        var workerDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.WorkerHost");
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Gateway__InstanceName"] = "ImagingFlow Gateway Reconciliation Test",
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
            ["Dicom__ListenIpAddress"] = "127.0.0.1",
            ["Dicom__ListenPort"] = gatewayPort.ToString(CultureInfo.InvariantCulture),
            ["Dicom__AeTitle"] = "IMAGINGFLOW",
            ["Dicom__DeliveryPollIntervalSeconds"] = "1",
            ["Dicom__DeliveryMaxAttempts"] = "3",
            ["Dicom__DeliveryRequestTimeoutSeconds"] = "2",
            ["Delivery__WorkerCount"] = "1",
            ["Delivery__LeaseDurationSeconds"] = "30",
            ["Delivery__LeaseRenewSeconds"] = "10",
            ["Delivery__BaseRetryDelaySeconds"] = "60",
            ["Delivery__MaxRetryDelaySeconds"] = "60",
            ["Delivery__RetryJitterRatio"] = "0",
        };
        var process = BackgroundProcess.Start(
            "dotnet",
            [workerDll],
            Path.GetDirectoryName(workerDll),
            environment);
        await ProcessHelpers.WaitForDicomEchoAsync(gatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));
        return process;
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private async Task<TransferJob?> WaitForJobAsync(
        Guid jobId,
        Func<TransferJob, bool> predicate,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var context = CreateContext();
            var latest = await context.TransferJobs
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == jobId);
            if (latest is not null && predicate(latest))
            {
                return latest;
            }

            await Task.Delay(200);
        }

        return null;
    }

    private static async Task WaitForOutputAsync(BackgroundProcess process, string expected, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (process.Output.Contains(expected, StringComparison.Ordinal))
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Worker output did not contain '{expected}' within {timeout}.");
    }

    private static int GetDistinctPort(int excluded)
    {
        int port;
        do
        {
            port = ProcessHelpers.GetFreePort();
        }
        while (port == excluded);

        return port;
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

    private sealed record ReconciliationSeed(
        Guid ExpiredJobId,
        Guid KnownObjectId,
        Guid MissingObjectId,
        Guid OrphanObjectId,
        string KnownObjectPath,
        string OrphanPath,
        string TempResiduePath,
        string IncomingResiduePath);
}
