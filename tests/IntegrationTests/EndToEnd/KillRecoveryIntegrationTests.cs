using System.Globalization;
using System.Net;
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
/// 验证 REC-001：投递中的 Worker 进程被 SIGKILL 后，重启进程通过启动 reconciliation 回收过期租约并最终 Delivered。
/// </summary>
public sealed class KillRecoveryIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    [Fact]
    public async Task WorkerSigKillDuringDelivery_RestartedWorkerReclaimsLeaseAndDelivers()
    {
        DicomRuntime.EnsureInitialized();

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-kill-recovery-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var destinationOutput = Path.Combine(workRoot, "destination");
        var sourcePath = Path.Combine(workRoot, "source.dcm");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();
        Directory.CreateDirectory(destinationOutput);

        await using var hangingDestination = new HangingTcpPeer();
        var destinationPort = hangingDestination.Port;
        var firstGatewayPort = GetDistinctPort(destinationPort);
        var secondGatewayPort = GetDistinctPorts(destinationPort, firstGatewayPort);

        BackgroundProcess? firstWorker = null;
        try
        {
            var seed = await SeedAsync(layout, sourcePath, destinationPort);

            firstWorker = await StartWorkerAsync(dataRoot, firstGatewayPort, "first-worker");
            await ProcessHelpers.WaitForDicomEchoAsync(firstGatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));

            var inProgress = await WaitForJobAsync(
                seed.JobId,
                job => job.Status == TransferJobStatus.InProgress && !string.IsNullOrWhiteSpace(job.LeaseOwner),
                TimeSpan.FromSeconds(20));
            Assert.NotNull(inProgress);
            Assert.NotNull(inProgress!.LeaseExpiresAt);

            // 在投递挂起期间 SIGKILL Worker 进程，模拟进程崩溃。
            await firstWorker.KillAsync();
            Assert.True(firstWorker.HasExited);

            await hangingDestination.DisposeAsync();
            await Task.Delay(TimeSpan.FromSeconds(4));

            await using var storescp = BackgroundProcess.Start(
                "storescp",
                ["-od", destinationOutput, "-aet", "DEST_SCP", destinationPort.ToString(CultureInfo.InvariantCulture)]);
            await ProcessHelpers.WaitForDicomEchoAsync(destinationPort, "DEST_SCP", TimeSpan.FromSeconds(15));

            await using var secondWorker = await StartWorkerAsync(dataRoot, secondGatewayPort, "second-worker");
            await ProcessHelpers.WaitForDicomEchoAsync(secondGatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (DateTime.UtcNow < deadline
                && !secondWorker.Output.Contains("Startup reconciliation completed.", StringComparison.Ordinal))
            {
                await Task.Delay(100);
            }

            Assert.Contains("Startup reconciliation completed.", secondWorker.Output, StringComparison.Ordinal);
            Assert.Contains("ReclaimedJobs=1", secondWorker.Output, StringComparison.Ordinal);

            var delivered = await WaitForJobAsync(
                seed.JobId,
                job => job.Status == TransferJobStatus.Delivered,
                TimeSpan.FromSeconds(40));
            Assert.NotNull(delivered);
            Assert.Equal(1, delivered!.Attempts);
            Assert.Null(delivered.LeaseOwner);
            Assert.Null(delivered.LeaseExpiresAt);

            var destinationPath = await WaitForDestinationFileAsync(destinationOutput, TimeSpan.FromSeconds(15));
            Assert.NotNull(destinationPath);

            await using var verification = CreateContext();
            var attempts = await verification.TransferAttempts
                .AsNoTracking()
                .Where(attempt => attempt.JobId == seed.JobId)
                .ToListAsync();
            var attempt = Assert.Single(attempts);
            Assert.Equal(TransferAttemptResult.Success, attempt.Result);

            var audits = await verification.AuditEvents
                .AsNoTracking()
                .Where(audit => audit.Resource == $"transfer_job:{seed.JobId:D}")
                .OrderBy(audit => audit.Timestamp)
                .ToListAsync();
            var actions = audits.Select(audit => audit.Action).ToList();
            Assert.Contains(TransferJobAuditActions.LeaseExpired, actions);
            Assert.Contains(TransferJobAuditActions.Claimed, actions);
            Assert.Contains(TransferJobAuditActions.Delivered, actions);
            Assert.True(
                actions.IndexOf(TransferJobAuditActions.LeaseExpired)
                < actions.IndexOf(TransferJobAuditActions.Delivered));
            var leaseExpiredAudit = audits.Single(audit => audit.Action == TransferJobAuditActions.LeaseExpired);
            Assert.Equal("QUEUE_SCHEDULER", leaseExpiredAudit.Actor);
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

    private async Task<KillSeed> SeedAsync(SpoolLayout layout, string sourcePath, int destinationPort)
    {
        SyntheticDicomFixtureGenerator.Save(null, sourcePath);
        var sourceUids = SyntheticDicomFixtureGenerator.CreateUids(SyntheticDicomFixtureGenerator.DefaultFixtureKey);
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
        return new KillSeed(jobId);
    }

    private async Task<BackgroundProcess> StartWorkerAsync(string dataRoot, int gatewayPort, string instanceName)
    {
        var workerDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.WorkerHost");
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Gateway__InstanceName"] = $"ImagingFlow Gateway Kill Recovery {instanceName}",
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
            ["Dicom__ListenIpAddress"] = "127.0.0.1",
            ["Dicom__ListenPort"] = gatewayPort.ToString(CultureInfo.InvariantCulture),
            ["Dicom__AeTitle"] = "IMAGINGFLOW",
            ["Dicom__DeliveryPollIntervalSeconds"] = "1",
            ["Dicom__DeliveryMaxAttempts"] = "3",
            ["Dicom__DeliveryRequestTimeoutSeconds"] = "10",
            ["Delivery__WorkerCount"] = "1",
            ["Delivery__LeaseDurationSeconds"] = "3",
            ["Delivery__LeaseRenewSeconds"] = "1",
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

            await Task.Delay(100);
        }

        return null;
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

    private static int GetDistinctPorts(int firstExcluded, int secondExcluded)
    {
        int port;
        do
        {
            port = ProcessHelpers.GetFreePort();
        }
        while (port == firstExcluded || port == secondExcluded);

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

    private sealed record KillSeed(Guid JobId);

    private sealed class HangingTcpPeer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly List<TcpClient> _clients = new();
        private readonly CancellationTokenSource _cancellation = new();
        private readonly Task _acceptLoop;
        private bool _disposed;

        public HangingTcpPeer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = AcceptLoopAsync();
        }

        public int Port { get; }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _cancellation.Cancel();
            _listener.Stop();
            lock (_clients)
            {
                foreach (var client in _clients)
                {
                    client.Dispose();
                }

                _clients.Clear();
            }

            try
            {
                await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or TimeoutException or ObjectDisposedException)
            {
                // Listener shutdown races with the accept loop; best-effort wait only.
            }

            _cancellation.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cancellation.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(_cancellation.Token).ConfigureAwait(false);
                    lock (_clients)
                    {
                        _clients.Add(client);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }
            }
        }
    }
}
