using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FellowOakDicom;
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
/// 验证 M3-T6 端到端验收：DCMTK 发送至双目标之一离线时的部分失败可观察，且对象内容满足 INT-001 一致性。
/// </summary>
public sealed class MultiTargetPartialFailureIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    [Fact]
    public async Task Storescu_ToGateway_WithTwoTargets_OneDeliversAndOneDeadLetters_PreservesObjectIntegrity()
    {
        DicomRuntime.EnsureInitialized();
        await MigrateAsync();

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m3-multitarget-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();
        var deliveredOutput = Path.Combine(workRoot, "destination-a");
        var offlineOutput = Path.Combine(workRoot, "destination-b");
        Directory.CreateDirectory(deliveredOutput);
        Directory.CreateDirectory(offlineOutput);

        var gatewayPort = ProcessHelpers.GetFreePort();
        var deliveredPort = GetDistinctPort(gatewayPort);
        var offlinePort = GetDistinctPort(deliveredPort);
        var sourcePath = Path.Combine(workRoot, "source.dcm");
        var fixtureKey = $"m3-multitarget-{Guid.NewGuid():N}";
        SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = fixtureKey }, sourcePath);
        var sourceUids = SyntheticDicomFixtureGenerator.CreateUids(fixtureKey);
        var sourceFile = DicomFile.Open(sourcePath);

        try
        {
            var (deliveredNodeId, offlineNodeId, ruleId) = await SeedRouteAsync(deliveredPort, offlinePort);

            await using var deliveredScp = BackgroundProcess.Start(
                "storescp",
                ["-od", deliveredOutput, "-aet", "DEST_A", deliveredPort.ToString(CultureInfo.InvariantCulture)]);
            await ProcessHelpers.WaitForDicomEchoAsync(deliveredPort, "DEST_A", TimeSpan.FromSeconds(15));

            await using var worker = StartWorker(dataRoot, gatewayPort);
            await ProcessHelpers.WaitForDicomEchoAsync(gatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));

            var storescu = await ProcessHelpers.RunAsync(
                "storescu",
                [
                    "-aet", "M3_SCU",
                    "-aec", "IMAGINGFLOW",
                    "127.0.0.1",
                    gatewayPort.ToString(CultureInfo.InvariantCulture),
                    sourcePath,
                ],
                TimeSpan.FromSeconds(30));
            Assert.True(
                storescu.ExitCode == 0,
                $"storescu failed with exit code {storescu.ExitCode}. Output: {storescu.Output}");

            Guid objectId;
            Guid deliveredJobId;
            Guid offlineJobId;
            await using (var seedVerification = CreateContext())
            {
                var stored = await seedVerification.DicomObjects
                    .AsNoTracking()
                    .SingleAsync(item => item.SopInstanceUid == sourceUids.Instance);
                objectId = stored.Id;
                Assert.Equal(RoutingStatus.Routed, stored.RoutingStatus);
                Assert.Equal(ruleId, stored.RouteRuleId);

                var jobs = await seedVerification.TransferJobs
                    .AsNoTracking()
                    .Where(job => job.ObjectId == objectId)
                    .ToListAsync();
                Assert.Equal(2, jobs.Count);
                deliveredJobId = jobs.Single(job => job.DestinationId == deliveredNodeId).Id;
                offlineJobId = jobs.Single(job => job.DestinationId == offlineNodeId).Id;
            }

            var deliveredJob = await WaitForJobAsync(
                deliveredJobId,
                job => job.Status == TransferJobStatus.Delivered,
                TimeSpan.FromSeconds(45));
            Assert.NotNull(deliveredJob);

            var offlineJob = await WaitForJobAsync(
                offlineJobId,
                job => job.Status == TransferJobStatus.DeadLetter,
                TimeSpan.FromSeconds(45));
            Assert.NotNull(offlineJob);

            var destinationPath = await WaitForDestinationFileAsync(deliveredOutput, TimeSpan.FromSeconds(15));
            Assert.NotNull(destinationPath);
            Assert.Empty(Directory.GetFiles(offlineOutput));

            var expectedSnapshotHash = ComputeSnapshotHash("{\"modality\":\"OT\"}");
            await using (var verification = CreateContext())
            {
                var stored = await verification.DicomObjects
                    .AsNoTracking()
                    .SingleAsync(item => item.Id == objectId);
                var storage = await verification.StorageObjects
                    .AsNoTracking()
                    .SingleAsync(item => item.ObjectId == objectId);

                Assert.Equal(RoutingStatus.Routed, stored.RoutingStatus);
                Assert.Equal(ruleId, stored.RouteRuleId);
                Assert.Equal(LocalStorageStatus.Persisted, storage.LocalStorageStatus);
                Assert.Equal(ArchiveStatus.NotArchived, storage.ArchiveStatus);
                Assert.Equal(stored.Checksum, storage.ChecksumValue);
                Assert.Equal(stored.Size, storage.LocalSize);

                var persistedDelivered = await verification.TransferJobs
                    .AsNoTracking()
                    .SingleAsync(job => job.Id == deliveredJobId);
                Assert.Equal(TransferJobStatus.Delivered, persistedDelivered.Status);
                Assert.Equal(1, persistedDelivered.Attempts);
                Assert.Null(persistedDelivered.NextRetryAt);
                Assert.Null(persistedDelivered.LastErrorCode);
                Assert.Null(persistedDelivered.LeaseOwner);
                Assert.Null(persistedDelivered.LeaseExpiresAt);
                Assert.Equal(deliveredNodeId, persistedDelivered.DestinationId);
                Assert.Equal(ruleId, persistedDelivered.RouteRuleId);
                Assert.Equal(expectedSnapshotHash, persistedDelivered.RouteSnapshotHash);

                var persistedOffline = await verification.TransferJobs
                    .AsNoTracking()
                    .SingleAsync(job => job.Id == offlineJobId);
                Assert.Equal(TransferJobStatus.DeadLetter, persistedOffline.Status);
                Assert.Equal(2, persistedOffline.Attempts);
                Assert.Null(persistedOffline.NextRetryAt);
                Assert.False(string.IsNullOrWhiteSpace(persistedOffline.LastErrorCode));
                Assert.Null(persistedOffline.LeaseOwner);
                Assert.Null(persistedOffline.LeaseExpiresAt);
                Assert.Equal(offlineNodeId, persistedOffline.DestinationId);
                Assert.Equal(ruleId, persistedOffline.RouteRuleId);
                Assert.Equal(expectedSnapshotHash, persistedOffline.RouteSnapshotHash);

                var offlineAttempts = await verification.TransferAttempts
                    .AsNoTracking()
                    .Where(attempt => attempt.JobId == offlineJobId)
                    .ToListAsync();
                Assert.Equal(2, offlineAttempts.Count);
                Assert.All(offlineAttempts, attempt => Assert.Equal(TransferAttemptResult.Failure, attempt.Result));

                var deliveredAudits = await verification.AuditEvents
                    .AsNoTracking()
                    .Where(audit => audit.Resource == $"transfer_job:{deliveredJobId:D}")
                    .ToListAsync();
                Assert.Contains(deliveredAudits, audit => audit.Action == "C_STORE_DELIVERED");

                var offlineAudits = await verification.AuditEvents
                    .AsNoTracking()
                    .Where(audit => audit.Resource == $"transfer_job:{offlineJobId:D}")
                    .ToListAsync();
                Assert.True(
                    offlineAudits.Count(audit => audit.Action == TransferJobAuditActions.DeliveryFailed) >= 2,
                    "每个失败尝试都应记录投递失败审计。");

                var spoolPath = layout.ResolvePath(stored.FilePath);
                Assert.True(File.Exists(spoolPath), $"Spool file not found at '{spoolPath}'.");
                var spoolBytes = new FileInfo(spoolPath).Length;
                var spoolSha256 = ProcessHelpers.ComputeSha256(spoolPath);
                // DICOM File Meta (Group 0002) is rebuilt on receive, so whole-file bytes differ from the source file;
                // object size integrity is spool vs database vs storage_object, while content equality is asserted on the dataset below.
                Assert.Equal(stored.Size, spoolBytes);
                Assert.Equal(spoolBytes, storage.LocalSize);
                Assert.Equal(stored.Checksum, spoolSha256);
                Assert.Equal(spoolSha256, storage.ChecksumValue);
                Assert.Equal("SHA-256", storage.ChecksumAlgorithm);

                var spoolFile = DicomFile.Open(spoolPath);
                var destinationFile = DicomFile.Open(destinationPath!);
                var sourceDatasetHash = DicomDatasetComparer.ComputeCanonicalHash(sourceFile);
                var spoolDatasetHash = DicomDatasetComparer.ComputeCanonicalHash(spoolFile);
                var destinationDatasetHash = DicomDatasetComparer.ComputeCanonicalHash(destinationFile);

                Assert.Empty(DicomDatasetComparer.Compare(sourceFile, spoolFile));
                Assert.Empty(DicomDatasetComparer.Compare(sourceFile, destinationFile));
                Assert.Equal(sourceDatasetHash, spoolDatasetHash);
                Assert.Equal(sourceDatasetHash, destinationDatasetHash);

                var sourceTransferSyntax = sourceFile.FileMetaInfo.TransferSyntax.UID.UID;
                Assert.Equal(sourceTransferSyntax, spoolFile.FileMetaInfo.TransferSyntax.UID.UID);
                Assert.Equal(sourceTransferSyntax, destinationFile.FileMetaInfo.TransferSyntax.UID.UID);
                Assert.Equal(sourceUids.Instance, stored.SopInstanceUid);
                Assert.Equal(sourceUids.Instance, destinationFile.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID));
                Assert.Equal(sourceUids.Study, stored.StudyUid);
                Assert.Equal(sourceUids.Study, destinationFile.Dataset.GetSingleValue<string>(DicomTag.StudyInstanceUID));
                Assert.Equal(sourceUids.Series, stored.SeriesUid);
                Assert.Equal(sourceUids.Series, destinationFile.Dataset.GetSingleValue<string>(DicomTag.SeriesInstanceUID));
            }
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    private async Task MigrateAsync()
    {
        await using var database = CreateContext();
        await database.Database.MigrateAsync();
    }

    private async Task<(Guid DeliveredNodeId, Guid OfflineNodeId, Guid RuleId)> SeedRouteAsync(
        int deliveredPort,
        int offlinePort)
    {
        var deliveredNode = new DicomNode
        {
            Name = "DCMTK Destination A",
            AeTitle = "DEST_A",
            Host = "127.0.0.1",
            Port = deliveredPort,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        };
        var offlineNode = new DicomNode
        {
            Name = "DCMTK Destination B (Offline)",
            AeTitle = "DEST_B",
            Host = "127.0.0.1",
            Port = offlinePort,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        };
        var rule = new RouteRule
        {
            Priority = 10,
            Conditions = "{\"modality\":\"OT\"}",
            DestinationIds = [deliveredNode.Id, offlineNode.Id],
            Enabled = true,
        };

        await using var database = CreateContext();
        database.DicomNodes.AddRange(deliveredNode, offlineNode);
        database.RouteRules.Add(rule);
        await database.SaveChangesAsync();
        return (deliveredNode.Id, offlineNode.Id, rule.Id);
    }

    private BackgroundProcess StartWorker(string dataRoot, int gatewayPort)
    {
        var workerDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.WorkerHost");
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Gateway__InstanceName"] = "ImagingFlow Gateway M3 E2E",
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
            ["Dicom__ListenIpAddress"] = "127.0.0.1",
            ["Dicom__ListenPort"] = gatewayPort.ToString(CultureInfo.InvariantCulture),
            ["Dicom__AeTitle"] = "IMAGINGFLOW",
            ["Dicom__DeliveryPollIntervalSeconds"] = "1",
            ["Dicom__DeliveryMaxAttempts"] = "2",
            ["Dicom__DeliveryRequestTimeoutSeconds"] = "5",
            ["Delivery__WorkerCount"] = "1",
            ["Delivery__LeaseDurationSeconds"] = "10",
            ["Delivery__LeaseRenewSeconds"] = "2",
            ["Delivery__BaseRetryDelaySeconds"] = "1",
            ["Delivery__MaxRetryDelaySeconds"] = "2",
            ["Delivery__RetryJitterRatio"] = "0",
        };
        return BackgroundProcess.Start(
            "dotnet",
            [workerDll],
            Path.GetDirectoryName(workerDll),
            environment);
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
        TransferJob? latest = null;
        while (DateTime.UtcNow < deadline)
        {
            await using var context = CreateContext();
            latest = await context.TransferJobs
                .AsNoTracking()
                .SingleOrDefaultAsync(candidate => candidate.Id == jobId);
            if (latest is not null && predicate(latest))
            {
                return latest;
            }

            await Task.Delay(200);
        }

        return null;
    }

    private static int GetDistinctPort(int reservedPort)
    {
        var port = ProcessHelpers.GetFreePort();
        while (port == reservedPort)
        {
            port = ProcessHelpers.GetFreePort();
        }

        return port;
    }

    private static async Task<string?> WaitForDestinationFileAsync(string directory, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var files = Directory.GetFiles(directory);
            if (files.Length > 0)
            {
                return files[0];
            }

            await Task.Delay(100);
        }

        return null;
    }

    private static string ComputeSnapshotHash(string canonicalJson)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson));
        return Convert.ToHexString(hash);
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
}
