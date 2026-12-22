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

public sealed class LeaseRecoveryIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    [Fact]
    public async Task WorkerRestart_ReclaimsExpiredLease_AndDeliversJob()
    {
        DicomRuntime.EnsureInitialized();

        var workerDll = ResolveWorkerDll();
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-lease-recovery-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var destinationOutput = Path.Combine(workRoot, "destination");
        var sourcePath = Path.Combine(workRoot, "source.dcm");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();
        Directory.CreateDirectory(destinationOutput);

        var destinationPort = ProcessHelpers.GetFreePort();
        var gatewayPort = ProcessHelpers.GetFreePort();
        var now = DateTimeOffset.UtcNow;

        try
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

            await using (var database = CreateContext())
            {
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
                    Status = TransferJobStatus.InProgress,
                    Attempts = 1,
                    LeaseOwner = "crashed-worker",
                    LeaseExpiresAt = now.AddMinutes(-5),
                    StatusChangedAt = now.AddMinutes(-10),
                    CreatedAt = now.AddMinutes(-10),
                });
                await database.SaveChangesAsync();
            }

            await using var storescp = BackgroundProcess.Start(
                "storescp",
                ["-od", destinationOutput, "-aet", "DEST_SCP", destinationPort.ToString(CultureInfo.InvariantCulture)]);
            await ProcessHelpers.WaitForDicomEchoAsync(destinationPort, "DEST_SCP", TimeSpan.FromSeconds(15));

            await using var worker = BackgroundProcess.Start(
                "dotnet",
                [workerDll],
                Path.GetDirectoryName(workerDll),
                CreateWorkerEnvironment(dataRoot, gatewayPort));
            await ProcessHelpers.WaitForDicomEchoAsync(gatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));

            var finalJob = await WaitForJobStatusAsync(jobId, TransferJobStatus.Delivered, TimeSpan.FromSeconds(40));
            Assert.NotNull(finalJob);
            Assert.Equal(2, finalJob.Attempts);
            Assert.Null(finalJob.LeaseOwner);
            Assert.Null(finalJob.LeaseExpiresAt);

            var destinationPath = await WaitForDestinationFileAsync(destinationOutput, TimeSpan.FromSeconds(15));
            Assert.NotNull(destinationPath);

            await using var verification = CreateContext();
            var audits = await verification.AuditEvents
                .AsNoTracking()
                .Where(audit => audit.Resource == $"transfer_job:{jobId:D}")
                .OrderBy(audit => audit.Timestamp)
                .ToListAsync();
            var actions = audits.Select(audit => audit.Action).ToList();
            Assert.Contains(TransferJobAuditActions.LeaseExpired, actions);
            Assert.Contains(TransferJobAuditActions.Claimed, actions);
            Assert.True(
                actions.IndexOf(TransferJobAuditActions.LeaseExpired)
                < actions.IndexOf(TransferJobAuditActions.Claimed));
            Assert.Contains(TransferJobAuditActions.Delivered, actions);
            var reclaimedAudit = audits.Single(audit => audit.Action == TransferJobAuditActions.LeaseExpired);
            Assert.Equal("QUEUE_SCHEDULER", reclaimedAudit.Actor);
            var claimedAudit = audits.Single(audit => audit.Action == TransferJobAuditActions.Claimed);
            Assert.NotEqual("crashed-worker", claimedAudit.Actor);
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    private static string ResolveWorkerDll()
    {
        var repoRoot = ProcessHelpers.FindRepoRoot();
        var configuration = ProcessHelpers.GetBuildConfiguration();
        var workerDll = Path.Combine(
            repoRoot,
            "src",
            "ImagingFlow.Gateway.WorkerHost",
            "bin",
            configuration,
            "net10.0",
            "ImagingFlow.Gateway.WorkerHost.dll");
        Assert.True(File.Exists(workerDll), $"WorkerHost assembly not found at '{workerDll}'.");
        return workerDll;
    }

    private Dictionary<string, string?> CreateWorkerEnvironment(string dataRoot, int port) => new()
    {
        ["Database__ConnectionString"] = fixture.ConnectionString,
        ["Gateway__InstanceName"] = "ImagingFlow Gateway Lease Recovery",
        ["Gateway__EnvironmentName"] = "Test",
        ["Gateway__DataRootPath"] = dataRoot,
        ["Dicom__ListenIpAddress"] = "127.0.0.1",
        ["Dicom__ListenPort"] = port.ToString(CultureInfo.InvariantCulture),
        ["Dicom__AeTitle"] = "IMAGINGFLOW",
        ["Dicom__DeliveryPollIntervalSeconds"] = "1",
        ["Dicom__DeliveryMaxAttempts"] = "3",
        ["Dicom__DeliveryRequestTimeoutSeconds"] = "10",
        ["Delivery__WorkerCount"] = "1",
        ["Delivery__LeaseDurationSeconds"] = "5",
        ["Delivery__LeaseRenewSeconds"] = "1",
    };

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private async Task<TransferJob?> WaitForJobStatusAsync(
        Guid jobId,
        TransferJobStatus expectedStatus,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var context = CreateContext();
            var job = await context.TransferJobs
                .AsNoTracking()
                .SingleOrDefaultAsync(candidate => candidate.Id == jobId);
            if (job?.Status == expectedStatus)
            {
                return job;
            }

            await Task.Delay(200);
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
