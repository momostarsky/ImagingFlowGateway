using System.Globalization;
using System.Text.Json;
using FellowOakDicom;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

public sealed class EndToEndCStoreLoopTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new() { WriteIndented = true };

    [Fact]
    public async Task DcmtkStorescu_ToGateway_ToDcmtkStorescp_DeliversObjectAndPreservesDataset()
    {
        DicomRuntime.EnsureInitialized();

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

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-e2e-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var destinationOutput = Path.Combine(workRoot, "destination");
        var sourcePath = Path.Combine(workRoot, "source.dcm");
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(destinationOutput);

        var destinationPort = ProcessHelpers.GetFreePort();
        var gatewayPort = ProcessHelpers.GetFreePort();

        try
        {
            await using (var database = CreateContext())
            {
                await database.Database.MigrateAsync();

                var node = new DicomNode
                {
                    Name = "DCMTK Destination",
                    AeTitle = "DEST_SCP",
                    Host = "127.0.0.1",
                    Port = destinationPort,
                    Role = DicomNodeRole.Remote,
                    Enabled = true,
                };
                var rule = new RouteRule
                {
                    Priority = 1,
                    Conditions = "{\"default\":true}",
                    DestinationIds = [node.Id],
                    Enabled = true,
                };
                database.DicomNodes.Add(node);
                database.RouteRules.Add(rule);
                await database.SaveChangesAsync();
            }

            await using var storescp = BackgroundProcess.Start(
                "storescp",
                ["-od", destinationOutput, "-aet", "DEST_SCP", destinationPort.ToString(CultureInfo.InvariantCulture)]);
            await ProcessHelpers.WaitForDicomEchoAsync(destinationPort, "DEST_SCP", TimeSpan.FromSeconds(15));

            var workerEnvironment = new Dictionary<string, string?>
            {
                ["Database__ConnectionString"] = fixture.ConnectionString,
                ["Gateway__InstanceName"] = "ImagingFlow Gateway E2E",
                ["Gateway__EnvironmentName"] = "Test",
                ["Gateway__DataRootPath"] = dataRoot,
                ["Dicom__ListenIpAddress"] = "127.0.0.1",
                ["Dicom__ListenPort"] = gatewayPort.ToString(CultureInfo.InvariantCulture),
                ["Dicom__AeTitle"] = "IMAGINGFLOW",
                ["Dicom__DeliveryPollIntervalSeconds"] = "1",
                ["Dicom__DeliveryMaxAttempts"] = "3",
                ["Dicom__DeliveryRequestTimeoutSeconds"] = "10",
            };
            await using var worker = BackgroundProcess.Start(
                "dotnet",
                [workerDll],
                Path.GetDirectoryName(workerDll),
                workerEnvironment);
            await ProcessHelpers.WaitForDicomEchoAsync(gatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));

            SyntheticDicomFixtureGenerator.Save(null, sourcePath);
            var sourceFile = DicomFile.Open(sourcePath);
            var sourceUids = SyntheticDicomFixtureGenerator.CreateUids(SyntheticDicomFixtureGenerator.DefaultFixtureKey);

            var storescu = await ProcessHelpers.RunAsync(
                "storescu",
                ["-aet", "TEST_SCU", "-aec", "IMAGINGFLOW", "127.0.0.1", gatewayPort.ToString(CultureInfo.InvariantCulture), sourcePath],
                TimeSpan.FromSeconds(30));
            Assert.True(
                storescu.ExitCode == 0,
                $"storescu failed with exit code {storescu.ExitCode}. Output: {storescu.Output}");

            var deliveredJob = await WaitForDeliveredJobAsync(sourceUids.Instance, TimeSpan.FromSeconds(30));
            Assert.NotNull(deliveredJob);

            var destinationPath = await WaitForDestinationFileAsync(destinationOutput, TimeSpan.FromSeconds(15));
            Assert.NotNull(destinationPath);

            await using var verificationContext = CreateContext();
            var storedObject = await verificationContext.DicomObjects
                .AsNoTracking()
                .SingleAsync(candidate => candidate.SopInstanceUid == sourceUids.Instance);
            var storageObject = await verificationContext.StorageObjects
                .AsNoTracking()
                .SingleAsync(candidate => candidate.ObjectId == storedObject.Id);
            var attempts = await verificationContext.TransferAttempts
                .AsNoTracking()
                .Where(candidate => candidate.JobId == deliveredJob!.Id)
                .ToListAsync();
            var auditEvents = await verificationContext.AuditEvents
                .AsNoTracking()
                .OrderBy(candidate => candidate.Timestamp)
                .ToListAsync();

            Assert.Equal(sourceUids.Instance, storedObject.SopInstanceUid);
            Assert.Equal(DicomUID.SecondaryCaptureImageStorage.UID, storedObject.SopClassUid);
            Assert.Equal(sourceUids.Study, storedObject.StudyUid);
            Assert.Equal(sourceUids.Series, storedObject.SeriesUid);
            Assert.Equal("OT", storedObject.Modality);
            Assert.Equal("TEST_SCU", storedObject.SourceAeTitle);
            Assert.Equal(LocalStorageStatus.Persisted, storageObject.LocalStorageStatus);
            Assert.Equal(ArchiveStatus.NotArchived, storageObject.ArchiveStatus);
            Assert.Equal("SHA-256", storageObject.ChecksumAlgorithm);
            Assert.Equal(storedObject.Checksum, storageObject.ChecksumValue);
            Assert.Equal(storedObject.Size, storageObject.LocalSize);
            Assert.Equal(storedObject.FilePath, storageObject.LocalPath);

            var spoolPath = Path.Combine(dataRoot, storedObject.FilePath);
            Assert.True(File.Exists(spoolPath), $"Spool file not found at '{spoolPath}'.");
            var spoolSize = new FileInfo(spoolPath).Length;
            var spoolSha256 = ProcessHelpers.ComputeSha256(spoolPath);
            Assert.Equal(storedObject.Size, spoolSize);
            Assert.Equal(storedObject.Checksum, spoolSha256);

            var attempt = Assert.Single(attempts);
            Assert.Equal(TransferAttemptResult.Success, attempt.Result);
            Assert.Null(attempt.ErrorCode);
            Assert.Contains(auditEvents, candidate => candidate.Action == "C_STORE_RECEIVED" && candidate.Outcome == AuditOutcome.Success);
            Assert.Contains(auditEvents, candidate => candidate.Action == "C_STORE_DELIVERED" && candidate.Outcome == AuditOutcome.Success);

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
            var spoolTransferSyntax = spoolFile.FileMetaInfo.TransferSyntax.UID.UID;
            var destinationTransferSyntax = destinationFile.FileMetaInfo.TransferSyntax.UID.UID;
            Assert.Equal(sourceTransferSyntax, spoolTransferSyntax);
            Assert.Equal(sourceTransferSyntax, destinationTransferSyntax);
            Assert.Equal(sourceUids.Instance, destinationFile.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID));
            Assert.Equal(sourceUids.Study, destinationFile.Dataset.GetSingleValue<string>(DicomTag.StudyInstanceUID));
            Assert.Equal(sourceUids.Series, destinationFile.Dataset.GetSingleValue<string>(DicomTag.SeriesInstanceUID));

            var report = new Dictionary<string, object?>
            {
                ["timestampUtc"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                ["source"] = new Dictionary<string, object?>
                {
                    ["path"] = sourcePath,
                    ["sizeBytes"] = new FileInfo(sourcePath).Length,
                    ["sha256"] = ProcessHelpers.ComputeSha256(sourcePath),
                    ["datasetSha256"] = sourceDatasetHash,
                    ["sopInstanceUid"] = sourceUids.Instance,
                    ["sopClassUid"] = DicomUID.SecondaryCaptureImageStorage.UID,
                    ["studyInstanceUid"] = sourceUids.Study,
                    ["seriesInstanceUid"] = sourceUids.Series,
                    ["transferSyntaxUid"] = sourceTransferSyntax,
                },
                ["gateway"] = new Dictionary<string, object?>
                {
                    ["objectId"] = storedObject.Id,
                    ["jobId"] = deliveredJob!.Id,
                    ["jobStatus"] = deliveredJob.Status.ToString(),
                    ["attempts"] = deliveredJob.Attempts,
                    ["spoolPath"] = spoolPath,
                    ["spoolSizeBytes"] = spoolSize,
                    ["spoolSha256"] = spoolSha256,
                    ["dbChecksum"] = storedObject.Checksum,
                    ["dbSizeBytes"] = storedObject.Size,
                    ["datasetSha256"] = spoolDatasetHash,
                    ["transferSyntaxUid"] = spoolTransferSyntax,
                },
                ["destination"] = new Dictionary<string, object?>
                {
                    ["path"] = destinationPath,
                    ["sizeBytes"] = new FileInfo(destinationPath!).Length,
                    ["sha256"] = ProcessHelpers.ComputeSha256(destinationPath!),
                    ["datasetSha256"] = destinationDatasetHash,
                    ["sopInstanceUid"] = destinationFile.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID),
                    ["transferSyntaxUid"] = destinationTransferSyntax,
                },
                ["comparison"] = new Dictionary<string, object?>
                {
                    ["sourceVsGatewayDatasetEqual"] = true,
                    ["sourceVsDestinationDatasetEqual"] = true,
                    ["sourceVsGatewayDatasetSha256Equal"] = sourceDatasetHash == spoolDatasetHash,
                    ["sourceVsDestinationDatasetSha256Equal"] = sourceDatasetHash == destinationDatasetHash,
                    ["uidsEqual"] = true,
                    ["transferSyntaxEqual"] = true,
                    ["fileMetaNote"] = "DICOM File Meta (Group 0002) is rewritten by fo-dicom on receive and by DCMTK storescp on forward; whole-file SHA-256 differs while dataset content and UIDs are identical.",
                },
                ["storescu"] = new Dictionary<string, object?>
                {
                    ["exitCode"] = storescu.ExitCode,
                    ["output"] = storescu.Output,
                },
            };

            var reportPath = Path.Combine(repoRoot, "artifacts", "verification", "m0-t6-dcmtk-loop.json");
            Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
            await File.WriteAllTextAsync(
                reportPath,
                JsonSerializer.Serialize(report, ReportJsonOptions));
        }
        finally
        {
            try
            {
                Directory.Delete(workRoot, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup.
            }
        }
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private async Task<TransferJob?> WaitForDeliveredJobAsync(string sopInstanceUid, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var context = CreateContext();
            var storedObject = await context.DicomObjects
                .AsNoTracking()
                .SingleOrDefaultAsync(candidate => candidate.SopInstanceUid == sopInstanceUid);
            if (storedObject is not null)
            {
                var job = await context.TransferJobs
                    .AsNoTracking()
                    .SingleOrDefaultAsync(candidate => candidate.ObjectId == storedObject.Id);
                if (job?.Status == TransferJobStatus.Delivered)
                {
                    return job;
                }
            }

            await Task.Delay(250);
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
}
