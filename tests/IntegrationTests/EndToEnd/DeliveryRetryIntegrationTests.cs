using System.Globalization;
using System.Net.Sockets;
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
/// 验证 M3-T3 投递错误分类、退避等待、恢复重试与死信保留链路。
/// </summary>
public sealed class DeliveryRetryIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    [Fact]
    public async Task OfflineDestination_EntersRetryWait_ThenRecoversAndDeliversAutomatically()
    {
        DicomRuntime.EnsureInitialized();

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-retry-recover-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var destinationOutput = Path.Combine(workRoot, "destination");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();
        Directory.CreateDirectory(destinationOutput);

        var destinationPort = ProcessHelpers.GetFreePort();
        var gatewayPort = ProcessHelpers.GetFreePort();

        try
        {
            var seed = await SeedPendingJobAsync(layout, workRoot, destinationPort, $"retry-recover-{Guid.NewGuid():N}");
            await using var worker = await StartWorkerAsync(dataRoot, gatewayPort, maxAttempts: 3);

            var waiting = await WaitForJobAsync(
                seed.JobId,
                job => job.Status == TransferJobStatus.RetryWait,
                TimeSpan.FromSeconds(40));
            Assert.NotNull(waiting);
            Assert.Equal(1, waiting!.Attempts);
            Assert.NotNull(waiting.NextRetryAt);
            Assert.False(string.IsNullOrWhiteSpace(waiting.LastErrorCode));

            await using var storescp = BackgroundProcess.Start(
                "storescp",
                ["-od", destinationOutput, "-aet", "DEST_SCP", destinationPort.ToString(CultureInfo.InvariantCulture)]);
            await ProcessHelpers.WaitForDicomEchoAsync(destinationPort, "DEST_SCP", TimeSpan.FromSeconds(15));

            var delivered = await WaitForJobAsync(
                seed.JobId,
                job => job.Status == TransferJobStatus.Delivered,
                TimeSpan.FromSeconds(40));
            Assert.NotNull(delivered);
            Assert.Equal(2, delivered!.Attempts);
            Assert.Null(delivered.NextRetryAt);
            Assert.Null(delivered.LastErrorCode);

            var destinationPath = await WaitForDestinationFileAsync(destinationOutput, TimeSpan.FromSeconds(15));
            Assert.NotNull(destinationPath);

            await using var verification = CreateContext();
            var audits = await verification.AuditEvents
                .AsNoTracking()
                .Where(audit => audit.Resource == $"transfer_job:{seed.JobId:D}")
                .OrderBy(audit => audit.Timestamp)
                .ToListAsync();
            var actions = audits.Select(audit => audit.Action).ToList();
            Assert.Contains(TransferJobAuditActions.DeliveryFailed, actions);
            Assert.Contains(TransferJobAuditActions.Delivered, actions);
            Assert.True(
                actions.IndexOf(TransferJobAuditActions.DeliveryFailed)
                < actions.IndexOf(TransferJobAuditActions.Delivered));

            var attempts = await verification.TransferAttempts
                .AsNoTracking()
                .Where(attempt => attempt.JobId == seed.JobId)
                .OrderBy(attempt => attempt.StartedAt)
                .ToListAsync();
            Assert.Equal(2, attempts.Count);
            Assert.Equal(TransferAttemptResult.Failure, attempts[0].Result);
            Assert.Equal(TransferAttemptResult.Success, attempts[1].Result);
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task RejectedAssociation_IsPermanentFailure_MovesDirectlyToFailed()
    {
        DicomRuntime.EnsureInitialized();

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-retry-permanent-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();

        var destinationPort = ProcessHelpers.GetFreePort();
        var gatewayPort = ProcessHelpers.GetFreePort();

        try
        {
            var seed = await SeedPendingJobAsync(layout, workRoot, destinationPort, $"retry-permanent-{Guid.NewGuid():N}");
            await using var storescp = BackgroundProcess.Start(
                "storescp",
                ["--refuse", "-aet", "DEST_SCP", destinationPort.ToString(CultureInfo.InvariantCulture)]);
            await WaitForTcpAsync(destinationPort, TimeSpan.FromSeconds(15));

            await using var worker = await StartWorkerAsync(dataRoot, gatewayPort, maxAttempts: 5);

            var failed = await WaitForJobAsync(
                seed.JobId,
                job => job.Status == TransferJobStatus.Failed,
                TimeSpan.FromSeconds(40));
            Assert.NotNull(failed);
            Assert.Equal(1, failed!.Attempts);
            Assert.Null(failed.NextRetryAt);
            Assert.Equal("ASSOCIATION_REJECTED", failed.LastErrorCode);

            await using var verification = CreateContext();
            var attempts = await verification.TransferAttempts
                .AsNoTracking()
                .Where(attempt => attempt.JobId == seed.JobId)
                .ToListAsync();
            var attempt = Assert.Single(attempts);
            Assert.Equal(TransferAttemptResult.Failure, attempt.Result);
            Assert.Equal("ASSOCIATION_REJECTED", attempt.ErrorCode);
            Assert.True(File.Exists(seed.SpoolFullPath), "Permanent failure must not remove the source object file.");
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task RetryableFailure_ReachingMaxAttempts_MovesToDeadLetter_AndKeepsSourceObject()
    {
        DicomRuntime.EnsureInitialized();

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-retry-deadletter-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();

        var destinationPort = ProcessHelpers.GetFreePort();
        var gatewayPort = ProcessHelpers.GetFreePort();

        try
        {
            var seed = await SeedPendingJobAsync(layout, workRoot, destinationPort, $"retry-deadletter-{Guid.NewGuid():N}");
            await using var worker = await StartWorkerAsync(dataRoot, gatewayPort, maxAttempts: 2);

            var deadLetter = await WaitForJobAsync(
                seed.JobId,
                job => job.Status == TransferJobStatus.DeadLetter,
                TimeSpan.FromSeconds(45));
            Assert.NotNull(deadLetter);
            Assert.Equal(2, deadLetter!.Attempts);
            Assert.Null(deadLetter.NextRetryAt);
            Assert.False(string.IsNullOrWhiteSpace(deadLetter.LastErrorCode));

            Assert.True(File.Exists(seed.SpoolFullPath), "DeadLetter must preserve the source object file.");
            Assert.Equal(seed.Sha256, ProcessHelpers.ComputeSha256(seed.SpoolFullPath));

            await using var verification = CreateContext();
            Assert.True(await verification.DicomObjects.AnyAsync(item => item.Id == seed.ObjectId));
            Assert.True(await verification.StorageObjects.AnyAsync(item => item.ObjectId == seed.ObjectId));

            var attempts = await verification.TransferAttempts
                .AsNoTracking()
                .Where(attempt => attempt.JobId == seed.JobId)
                .ToListAsync();
            Assert.Equal(2, attempts.Count);
            Assert.All(attempts, attempt => Assert.Equal(TransferAttemptResult.Failure, attempt.Result));

            var audits = await verification.AuditEvents
                .AsNoTracking()
                .Where(audit => audit.Resource == $"transfer_job:{seed.JobId:D}")
                .ToListAsync();
            Assert.True(
                audits.Count(audit => audit.Action == TransferJobAuditActions.DeliveryFailed) >= 2,
                "RetryWait and DeadLetter transitions should both record delivery failure audits.");
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    private async Task<SeededJob> SeedPendingJobAsync(
        SpoolLayout layout,
        string workRoot,
        int destinationPort,
        string fixtureKey)
    {
        var sourcePath = Path.Combine(workRoot, "source.dcm");
        SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = fixtureKey }, sourcePath);
        var sourceUids = SyntheticDicomFixtureGenerator.CreateUids(fixtureKey);
        var fileInfo = new FileInfo(sourcePath);
        var sha256 = ProcessHelpers.ComputeSha256(sourcePath);

        var nodeId = Guid.NewGuid();
        var objectId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var relativePath = SpoolLayout.GetObjectRelativePath(objectId);
        var spoolFullPath = layout.ResolvePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(spoolFullPath)!);
        File.Copy(sourcePath, spoolFullPath);

        var now = DateTimeOffset.UtcNow;
        await using var database = CreateContext();
        await database.Database.MigrateAsync();
        database.DicomNodes.Add(new DicomNode
        {
            Id = nodeId,
            Name = "DCMTK Destination",
            AeTitle = "DEST_SCP",
            Host = "127.0.0.1",
            Port = destinationPort,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        });
        database.DicomObjects.Add(new DicomObject
        {
            Id = objectId,
            SopInstanceUid = sourceUids.Instance,
            SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
            StudyUid = sourceUids.Study,
            SeriesUid = sourceUids.Series,
            Modality = "OT",
            FilePath = relativePath,
            Size = fileInfo.Length,
            Checksum = sha256,
            SourceAeTitle = "TEST_SCU",
            ReceivedAt = now.AddMinutes(-10),
        });
        database.StorageObjects.Add(new StorageObject
        {
            ObjectId = objectId,
            LocalPath = relativePath,
            LocalSize = fileInfo.Length,
            ChecksumAlgorithm = "SHA-256",
            ChecksumValue = sha256,
            LocalStorageStatus = LocalStorageStatus.Persisted,
            ArchiveStatus = ArchiveStatus.NotArchived,
            LocalCreatedAt = now.AddMinutes(-10),
        });
        database.TransferJobs.Add(new TransferJob
        {
            Id = jobId,
            ObjectId = objectId,
            DestinationId = nodeId,
            Status = TransferJobStatus.Pending,
            Attempts = 0,
            StatusChangedAt = now.AddMinutes(-10),
            CreatedAt = now.AddMinutes(-10),
        });
        await database.SaveChangesAsync();

        return new SeededJob(jobId, objectId, spoolFullPath, sha256);
    }

    private async Task<BackgroundProcess> StartWorkerAsync(string dataRoot, int gatewayPort, int maxAttempts)
    {
        var workerDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.WorkerHost");
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Gateway__InstanceName"] = "ImagingFlow Gateway Delivery Retry",
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
            ["Dicom__ListenIpAddress"] = "127.0.0.1",
            ["Dicom__ListenPort"] = gatewayPort.ToString(CultureInfo.InvariantCulture),
            ["Dicom__AeTitle"] = "IMAGINGFLOW",
            ["Dicom__DeliveryPollIntervalSeconds"] = "1",
            ["Dicom__DeliveryMaxAttempts"] = maxAttempts.ToString(CultureInfo.InvariantCulture),
            ["Dicom__DeliveryRequestTimeoutSeconds"] = "5",
            ["Delivery__WorkerCount"] = "1",
            ["Delivery__LeaseDurationSeconds"] = "10",
            ["Delivery__LeaseRenewSeconds"] = "2",
            ["Delivery__BaseRetryDelaySeconds"] = "1",
            ["Delivery__MaxRetryDelaySeconds"] = "2",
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

    private static async Task WaitForTcpAsync(int port, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync("127.0.0.1", port);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(100);
            }
        }

        throw new TimeoutException($"TCP endpoint 127.0.0.1:{port} did not become reachable within {timeout}.");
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

    private sealed record SeededJob(Guid JobId, Guid ObjectId, string SpoolFullPath, string Sha256);
}
