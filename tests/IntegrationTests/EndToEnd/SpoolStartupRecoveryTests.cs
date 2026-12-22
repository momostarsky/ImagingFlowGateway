using System.Globalization;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using ImagingFlow.Gateway.Storage;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

public sealed class SpoolStartupRecoveryTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    [Fact]
    public async Task WorkerHost_StartupScan_QuarantinesResidueAndOrphans_AndReportsMissingObjects()
    {
        var workerDll = ResolveWorkerDll();
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-startup-scan-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();
        var gatewayPort = ProcessHelpers.GetFreePort();

        var knownObjectId = Guid.NewGuid();
        var knownRelativePath = SpoolLayout.GetObjectRelativePath(knownObjectId);
        var knownFullPath = layout.ResolvePath(knownRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(knownFullPath)!);
        await File.WriteAllBytesAsync(knownFullPath, [1, 2, 3]);

        var missingObjectId = Guid.NewGuid();
        var missingRelativePath = SpoolLayout.GetObjectRelativePath(missingObjectId);

        var orphanObjectId = Guid.NewGuid();
        var orphanFullPath = layout.ResolvePath(SpoolLayout.GetObjectRelativePath(orphanObjectId));
        Directory.CreateDirectory(Path.GetDirectoryName(orphanFullPath)!);
        await File.WriteAllBytesAsync(orphanFullPath, [4, 5]);

        var tempResidue = Path.Combine(layout.TempPath, "interrupted.tmp");
        var incomingResidue = Path.Combine(layout.IncomingPath, "partial.dcm");
        await File.WriteAllBytesAsync(tempResidue, [6]);
        await File.WriteAllBytesAsync(incomingResidue, [7, 8]);

        try
        {
            await using (var database = CreateContext())
            {
                await database.Database.MigrateAsync();
                await SeedObjectAsync(database, knownObjectId, knownRelativePath);
                await SeedObjectAsync(database, missingObjectId, missingRelativePath);
            }

            await using var worker = BackgroundProcess.Start(
                "dotnet",
                [workerDll],
                Path.GetDirectoryName(workerDll),
                CreateWorkerEnvironment(dataRoot, gatewayPort));
            await ProcessHelpers.WaitForDicomEchoAsync(gatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));

            Assert.False(File.Exists(tempResidue));
            Assert.False(File.Exists(incomingResidue));
            Assert.False(File.Exists(orphanFullPath));
            Assert.True(File.Exists(knownFullPath));

            var quarantined = Directory.GetFiles(layout.QuarantinePath, "*.dcm");
            Assert.Equal(3, quarantined.Length);
            var reasons = quarantined
                .Select(path => File.ReadAllText(path + ".reason.txt"))
                .OrderBy(reason => reason, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(
                [
                    "ORPHAN_OBJECT_FILE",
                    "STARTUP_INCOMING_RESIDUE",
                    "STARTUP_TEMP_RESIDUE",
                ],
                reasons);

            var output = worker.Output;
            Assert.Contains("TempResidue=1", output, StringComparison.Ordinal);
            Assert.Contains("IncomingResidue=1", output, StringComparison.Ordinal);
            Assert.Contains("OrphanObjects=1", output, StringComparison.Ordinal);
            Assert.Contains("MissingObjects=1", output, StringComparison.Ordinal);

            await using var verification = CreateContext();
            var missingStorage = await verification.StorageObjects.SingleAsync(item => item.ObjectId == missingObjectId);
            Assert.Equal(LocalStorageStatus.Missing, missingStorage.LocalStorageStatus);
            var consistencyEvents = await verification.StorageProtectionEvents
                .Where(item => item.EventType == StorageProtectionEventType.StartupConsistency)
                .ToListAsync();
            Assert.Contains(consistencyEvents, item => item.ReasonCode == "MISSING_OBJECT_FILE");
            Assert.Contains(consistencyEvents, item => item.ReasonCode == "ORPHAN_OBJECT_FILE");
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task WorkerHost_SecondInstanceOnSameSpool_FailsStartup_AndFirstKeepsServing()
    {
        var workerDll = ResolveWorkerDll();
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-volume-lock-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var firstPort = ProcessHelpers.GetFreePort();
        var secondPort = GetDistinctPort(firstPort);

        try
        {
            await using (var database = CreateContext())
            {
                await database.Database.MigrateAsync();
            }

            await using var first = BackgroundProcess.Start(
                "dotnet",
                [workerDll],
                Path.GetDirectoryName(workerDll),
                CreateWorkerEnvironment(dataRoot, firstPort));
            await ProcessHelpers.WaitForDicomEchoAsync(firstPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));

            var second = await ProcessHelpers.RunAsync(
                "dotnet",
                [workerDll],
                TimeSpan.FromSeconds(30),
                Path.GetDirectoryName(workerDll),
                CreateWorkerEnvironment(dataRoot, secondPort));

            Assert.NotEqual(0, second.ExitCode);
            Assert.Contains("already locked", second.Output, StringComparison.OrdinalIgnoreCase);

            var echo = await ProcessHelpers.RunAsync(
                "echoscu",
                ["-aet", "TEST_SCU", "-aec", "IMAGINGFLOW", "127.0.0.1", firstPort.ToString(CultureInfo.InvariantCulture)],
                TimeSpan.FromSeconds(15));
            Assert.True(echo.ExitCode == 0, $"First instance stopped serving: {echo.Output}");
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
        ["Gateway__InstanceName"] = "ImagingFlow Gateway Startup Scan",
        ["Gateway__EnvironmentName"] = "Test",
        ["Gateway__DataRootPath"] = dataRoot,
        ["Dicom__ListenIpAddress"] = "127.0.0.1",
        ["Dicom__ListenPort"] = port.ToString(CultureInfo.InvariantCulture),
        ["Dicom__AeTitle"] = "IMAGINGFLOW",
        ["Dicom__DeliveryPollIntervalSeconds"] = "1",
        ["Dicom__DeliveryMaxAttempts"] = "3",
        ["Dicom__DeliveryRequestTimeoutSeconds"] = "10",
    };

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private static async Task SeedObjectAsync(GatewayDbContext database, Guid objectId, string relativePath)
    {
        var dicomObject = new DicomObject
        {
            Id = objectId,
            SopInstanceUid = "2.25." + objectId.ToString("N"),
            SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
            StudyUid = "2.25.1",
            SeriesUid = "2.25.2",
            Modality = "OT",
            FilePath = relativePath,
            Size = 3,
            Checksum = "00",
            SourceAeTitle = "TEST_SCU",
        };
        database.DicomObjects.Add(dicomObject);
        database.StorageObjects.Add(new StorageObject
        {
            ObjectId = objectId,
            LocalPath = relativePath,
            LocalSize = 3,
            ChecksumAlgorithm = "SHA-256",
            ChecksumValue = "00",
            LocalStorageStatus = LocalStorageStatus.Persisted,
            ArchiveStatus = ArchiveStatus.NotArchived,
        });
        await database.SaveChangesAsync();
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
}
