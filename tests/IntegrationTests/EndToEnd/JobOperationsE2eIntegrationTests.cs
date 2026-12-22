using System.Globalization;
using System.Net;
using System.Text.Json;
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
/// 验证暂停任务不被领取、恢复后自动投递，以及 DeadLetter 人工重试生成新尝试并投递成功。
/// </summary>
public sealed class JobOperationsE2eIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    [Fact]
    public async Task WorkerHost_RespectsPause_AndManualRetryOfDeadLetterCreatesNewAttemptAndDelivers()
    {
        DicomRuntime.EnsureInitialized();

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-job-ops-e2e-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var destinationOutput = Path.Combine(workRoot, "destination");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();
        Directory.CreateDirectory(destinationOutput);

        var destinationPort = ProcessHelpers.GetFreePort();
        var gatewayPort = GetDistinctPort(destinationPort);
        var apiPort = GetDistinctPort(gatewayPort);
        var listenUrl = $"http://127.0.0.1:{apiPort.ToString(CultureInfo.InvariantCulture)}";

        BackgroundProcess? worker = null;
        BackgroundProcess? api = null;
        try
        {
            var seed = await SeedAsync(layout, workRoot, destinationPort);

            await using var storescp = BackgroundProcess.Start(
                "storescp",
                ["-od", destinationOutput, "-aet", "DEST_SCP", destinationPort.ToString(CultureInfo.InvariantCulture)]);
            await ProcessHelpers.WaitForDicomEchoAsync(destinationPort, "DEST_SCP", TimeSpan.FromSeconds(15));

            worker = await StartWorkerAsync(dataRoot, gatewayPort);
            api = await StartApiAsync(listenUrl, dataRoot);
            using var http = await AuthIntegrationHelper.LoginAsync(listenUrl);

            // 已暂停任务在 Worker 运行期间不被领取。
            await Task.Delay(TimeSpan.FromSeconds(3));
            await using (var verification = CreateContext())
            {
                var pausedJob = await verification.TransferJobs
                    .AsNoTracking()
                    .SingleAsync(job => job.Id == seed.PausedJobId);
                Assert.Equal(TransferJobStatus.Pending, pausedJob.Status);
                Assert.Equal(0, pausedJob.Attempts);
                Assert.False(await verification.TransferAttempts
                    .AsNoTracking()
                    .AnyAsync(attempt => attempt.JobId == seed.PausedJobId));
                Assert.True(await verification.SystemSettings
                    .AsNoTracking()
                    .AnyAsync(setting => setting.Key == TransferJobPauseKeys.ForJob(seed.PausedJobId)));
            }

            // DeadLetter 任务经 API 人工重试后生成新尝试并投递成功。
            var retryResponse = await http.PostAsync($"/api/v1/jobs/{seed.DeadLetterJobId:D}/retry", null);
            Assert.Equal(HttpStatusCode.OK, retryResponse.StatusCode);
            Assert.Equal("Success", (await ReadJsonAsync(retryResponse)).GetProperty("outcome").GetString());

            var retriedJob = await WaitForJobAsync(
                seed.DeadLetterJobId,
                job => job.Status == TransferJobStatus.Delivered,
                TimeSpan.FromSeconds(40));
            Assert.NotNull(retriedJob);
            Assert.Equal(3, retriedJob!.Attempts);
            Assert.Null(retriedJob.LeaseOwner);
            Assert.Null(retriedJob.LeaseExpiresAt);

            await using (var verification = CreateContext())
            {
                var attempts = await verification.TransferAttempts
                    .AsNoTracking()
                    .Where(attempt => attempt.JobId == seed.DeadLetterJobId)
                    .OrderBy(attempt => attempt.StartedAt)
                    .ToListAsync();
                Assert.Equal(3, attempts.Count);
                Assert.Equal(TransferAttemptResult.Failure, attempts[0].Result);
                Assert.Equal(TransferAttemptResult.Failure, attempts[1].Result);
                Assert.Equal(TransferAttemptResult.Success, attempts[2].Result);

                var audits = await verification.AuditEvents
                    .AsNoTracking()
                    .Where(audit => audit.Resource == $"transfer_job:{seed.DeadLetterJobId:D}")
                    .ToListAsync();
                Assert.Contains(audits, audit => audit.Action == TransferJobAuditActions.Retried && audit.Actor == AuthIntegrationHelper.AdminUserName);
                Assert.Contains(audits, audit => audit.Action == TransferJobAuditActions.Delivered);
            }

            // 恢复暂停任务后自动领取并投递。
            var resumeResponse = await http.PostAsync($"/api/v1/jobs/{seed.PausedJobId:D}/resume", null);
            Assert.Equal(HttpStatusCode.OK, resumeResponse.StatusCode);
            var resumed = await ReadJsonAsync(resumeResponse);
            Assert.Equal("Success", resumed.GetProperty("outcome").GetString());
            Assert.False(resumed.GetProperty("job").GetProperty("paused").GetBoolean());

            var deliveredPaused = await WaitForJobAsync(
                seed.PausedJobId,
                job => job.Status == TransferJobStatus.Delivered,
                TimeSpan.FromSeconds(40));
            Assert.NotNull(deliveredPaused);
            Assert.Equal(1, deliveredPaused!.Attempts);

            await using (var verification = CreateContext())
            {
                var attempts = await verification.TransferAttempts
                    .AsNoTracking()
                    .Where(attempt => attempt.JobId == seed.PausedJobId)
                    .ToListAsync();
                var attempt = Assert.Single(attempts);
                Assert.Equal(TransferAttemptResult.Success, attempt.Result);
                Assert.False(await verification.SystemSettings
                    .AsNoTracking()
                    .AnyAsync(setting => setting.Key == TransferJobPauseKeys.ForJob(seed.PausedJobId)));
                var audits = await verification.AuditEvents
                    .AsNoTracking()
                    .Where(audit => audit.Resource == $"transfer_job:{seed.PausedJobId:D}")
                    .ToListAsync();
                Assert.Contains(audits, audit => audit.Action == TransferJobOperationAuditActions.Resumed && audit.Actor == AuthIntegrationHelper.AdminUserName);
                Assert.Contains(audits, audit => audit.Action == TransferJobAuditActions.Delivered);
            }

            var destinationFiles = Directory.GetFiles(destinationOutput);
            Assert.True(destinationFiles.Length >= 2, $"Expected two delivered objects, found {destinationFiles.Length}.");
        }
        finally
        {
            if (api is not null)
            {
                await api.DisposeAsync();
            }

            if (worker is not null)
            {
                await worker.DisposeAsync();
            }

            TryDeleteDirectory(workRoot);
        }
    }

    private async Task<OperationsSeed> SeedAsync(SpoolLayout layout, string workRoot, int destinationPort)
    {
        var now = DateTimeOffset.UtcNow;
        var nodeId = Guid.NewGuid();
        var pausedJobId = Guid.NewGuid();
        var deadLetterJobId = Guid.NewGuid();
        var pausedObject = SeedObjectAndJob(
            layout,
            workRoot,
            nodeId,
            pausedJobId,
            TransferJobStatus.Pending,
            attempts: 0,
            now);
        var deadLetterObject = SeedObjectAndJob(
            layout,
            workRoot,
            nodeId,
            deadLetterJobId,
            TransferJobStatus.DeadLetter,
            attempts: 2,
            now);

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
        database.DicomObjects.AddRange(pausedObject.DicomObject, deadLetterObject.DicomObject);
        database.StorageObjects.AddRange(pausedObject.StorageObject, deadLetterObject.StorageObject);
        database.TransferJobs.AddRange(pausedObject.Job, deadLetterObject.Job);
        database.TransferAttempts.AddRange(
            new TransferAttempt
            {
                Id = Guid.NewGuid(),
                JobId = deadLetterJobId,
                StartedAt = now.AddMinutes(-10),
                EndedAt = now.AddMinutes(-10).AddSeconds(3),
                Result = TransferAttemptResult.Failure,
                ErrorCode = "DELIVERY_ERROR",
                ErrorMessage = "temporary failure",
            },
            new TransferAttempt
            {
                Id = Guid.NewGuid(),
                JobId = deadLetterJobId,
                StartedAt = now.AddMinutes(-8),
                EndedAt = now.AddMinutes(-8).AddSeconds(3),
                Result = TransferAttemptResult.Failure,
                ErrorCode = "DELIVERY_ERROR",
                ErrorMessage = "temporary failure",
            });
        database.SystemSettings.Add(new SystemSetting
        {
            Key = TransferJobPauseKeys.ForJob(pausedJobId),
            Value = TransferJobPauseKeys.PausedValue,
            UpdatedAt = now.AddMinutes(-1),
        });
        await database.SaveChangesAsync();

        return new OperationsSeed(pausedJobId, deadLetterJobId);
    }

    private static (DicomObject DicomObject, StorageObject StorageObject, TransferJob Job) SeedObjectAndJob(
        SpoolLayout layout,
        string workRoot,
        Guid nodeId,
        Guid jobId,
        TransferJobStatus status,
        int attempts,
        DateTimeOffset now)
    {
        var fixtureKey = $"ops-{Guid.NewGuid():N}";
        var sourcePath = Path.Combine(workRoot, $"source-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = fixtureKey }, sourcePath);
        var sourceUids = SyntheticDicomFixtureGenerator.CreateUids(fixtureKey);
        var fileInfo = new FileInfo(sourcePath);
        var sha256 = ProcessHelpers.ComputeSha256(sourcePath);

        var objectId = Guid.NewGuid();
        var relativePath = SpoolLayout.GetObjectRelativePath(objectId);
        var spoolFullPath = layout.ResolvePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(spoolFullPath)!);
        File.Copy(sourcePath, spoolFullPath, overwrite: true);

        var dicomObject = new DicomObject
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
        };
        var storageObject = new StorageObject
        {
            ObjectId = objectId,
            LocalPath = relativePath,
            LocalSize = fileInfo.Length,
            ChecksumAlgorithm = "SHA-256",
            ChecksumValue = sha256,
            LocalStorageStatus = LocalStorageStatus.Persisted,
            ArchiveStatus = ArchiveStatus.NotArchived,
            LocalCreatedAt = now.AddMinutes(-10),
        };
        var job = new TransferJob
        {
            Id = jobId,
            ObjectId = objectId,
            DestinationId = nodeId,
            Status = status,
            Attempts = attempts,
            LastErrorCode = status == TransferJobStatus.DeadLetter ? "MAX_ATTEMPTS_EXCEEDED" : null,
            StatusChangedAt = now.AddMinutes(-10),
            CreatedAt = now.AddMinutes(-10),
        };
        return (dicomObject, storageObject, job);
    }

    private async Task<BackgroundProcess> StartWorkerAsync(string dataRoot, int gatewayPort)
    {
        var workerDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.WorkerHost");
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Gateway__InstanceName"] = "ImagingFlow Gateway Job Operations E2E",
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
            ["Dicom__ListenIpAddress"] = "127.0.0.1",
            ["Dicom__ListenPort"] = gatewayPort.ToString(CultureInfo.InvariantCulture),
            ["Dicom__AeTitle"] = "IMAGINGFLOW",
            ["Dicom__DeliveryPollIntervalSeconds"] = "1",
            ["Dicom__DeliveryMaxAttempts"] = "3",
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

    private async Task<BackgroundProcess> StartApiAsync(string listenUrl, string dataRoot)
    {
        var apiDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.ApiHost");
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Api__ListenUrl"] = listenUrl,
            ["Gateway__InstanceName"] = "ImagingFlow Gateway Job Operations E2E API",
            ["Gateway__EnvironmentName"] = "Test",
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot);
        var process = BackgroundProcess.Start(
            "dotnet",
            [apiDll],
            Path.GetDirectoryName(apiDll),
            environment);
        await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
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

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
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

    private sealed record OperationsSeed(Guid PausedJobId, Guid DeadLetterJobId);
}
