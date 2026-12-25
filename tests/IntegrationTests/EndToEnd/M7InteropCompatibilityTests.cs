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

/// <summary>
/// M7-T1 interoperability verification using the standalone fo-dicom InteropPeer alongside DCMTK.
/// </summary>
public sealed class M7InteropCompatibilityTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new() { WriteIndented = true };

    [Fact]
    public async Task IndependentPeerScu_ToGatewayWorker_ToDcmtkStorescp_DeliversObject()
    {
        DicomRuntime.EnsureInitialized();
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m7-interop-a-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var destinationOutput = Path.Combine(workRoot, "destination");
        var sourcePath = Path.Combine(workRoot, "peer-source.dcm");
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(destinationOutput);

        var destinationPort = ProcessHelpers.GetFreePort();
        var gatewayPort = ProcessHelpers.GetFreePort();
        try
        {
            await ResetDatabaseAsync();
            await AddDefaultRouteAsync("DCMTK Destination", "DEST_SCP", destinationPort);

            await using var storescp = BackgroundProcess.Start(
                "storescp",
                ["-od", destinationOutput, "-aet", "DEST_SCP", destinationPort.ToString(CultureInfo.InvariantCulture)]);
            await ProcessHelpers.WaitForDicomEchoAsync(destinationPort, "DEST_SCP", TimeSpan.FromSeconds(15));

            await using var worker = await StartWorkerAsync(dataRoot, gatewayPort);

            var generated = await RunPeerAsync(
                "generate",
                "--output",
                sourcePath,
                "--fixture-key",
                "m7-interop-independent-peer");
            Assert.True(generated.ExitCode == 0, $"InteropPeer generate failed: {generated.Output}");

            var echo = await RunPeerAsync(
                "echo",
                "--host",
                "127.0.0.1",
                "--port",
                gatewayPort.ToString(CultureInfo.InvariantCulture),
                "--called-ae",
                "IMAGINGFLOW",
                "--calling-ae",
                "INDEPENDENT_PEER");
            Assert.True(echo.ExitCode == 0, $"InteropPeer echo failed: {echo.Output}");

            var store = await RunPeerAsync(
                "store",
                "--host",
                "127.0.0.1",
                "--port",
                gatewayPort.ToString(CultureInfo.InvariantCulture),
                "--called-ae",
                "IMAGINGFLOW",
                "--calling-ae",
                "INDEPENDENT_PEER",
                "--input",
                sourcePath);
            Assert.True(store.ExitCode == 0, $"InteropPeer store failed: {store.Output}");

            var sourceFile = DicomFile.Open(sourcePath);
            var sopInstanceUid = sourceFile.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID);
            var deliveredJob = await WaitForDeliveredJobAsync(sopInstanceUid, TimeSpan.FromSeconds(30));
            Assert.NotNull(deliveredJob);

            var destinationPath = await WaitForSingleFileAsync(destinationOutput, TimeSpan.FromSeconds(15));
            Assert.NotNull(destinationPath);
            var deliveredFile = DicomFile.Open(destinationPath!);
            Assert.Empty(DicomDatasetComparer.Compare(sourceFile, deliveredFile));
            Assert.Equal(sopInstanceUid, deliveredFile.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID));
            Assert.Equal(
                sourceFile.FileMetaInfo.TransferSyntax.UID.UID,
                deliveredFile.FileMetaInfo.TransferSyntax.UID.UID);

            await WriteEvidenceAsync(
                "m7-t1-peer-scu-dcmtk-scp.json",
                new Dictionary<string, object?>
                {
                    ["implementation"] = "fo-dicom InteropPeer -> Gateway -> DCMTK storescp",
                    ["callerAeTitle"] = "INDEPENDENT_PEER",
                    ["sopInstanceUid"] = sopInstanceUid,
                    ["transferSyntaxUid"] = sourceFile.FileMetaInfo.TransferSyntax.UID.UID,
                    ["datasetEqual"] = true,
                    ["echoSuccess"] = true,
                    ["storeSuccess"] = true,
                    ["deliveredJobId"] = deliveredJob!.Id,
                });
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task DcmtkStorescu_ToGatewayWorker_ToIndependentPeerScp_DeliversObject()
    {
        DicomRuntime.EnsureInitialized();
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m7-interop-b-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var peerOutput = Path.Combine(workRoot, "peer-output");
        var sourcePath = Path.Combine(workRoot, "gateway-source.dcm");
        var readyFile = Path.Combine(workRoot, "peer-ready.txt");
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(peerOutput);

        var peerPort = ProcessHelpers.GetFreePort();
        var gatewayPort = ProcessHelpers.GetFreePort();
        var peerDll = ResolvePeerDll();
        try
        {
            await ResetDatabaseAsync();
            await AddDefaultRouteAsync("Independent Peer SCP", "DEST_PEER", peerPort);

            await using var peerScp = BackgroundProcess.Start(
                "dotnet",
                [
                    peerDll,
                    "scp",
                    "--port",
                    peerPort.ToString(CultureInfo.InvariantCulture),
                    "--output",
                    peerOutput,
                    "--ready-file",
                    readyFile,
                    "--max-stores",
                    "1",
                    "--timeout-seconds",
                    "60",
                ],
                Path.GetDirectoryName(peerDll));
            await WaitForFileOrProcessExitAsync(readyFile, peerScp, TimeSpan.FromSeconds(20));

            await using var worker = await StartWorkerAsync(dataRoot, gatewayPort);

            SyntheticDicomFixtureGenerator.Save(null, sourcePath);
            var sourceFile = DicomFile.Open(sourcePath);
            var storescu = await ProcessHelpers.RunAsync(
                "storescu",
                [
                    "-aet",
                    "DCMTK_SCU",
                    "-aec",
                    "IMAGINGFLOW",
                    "127.0.0.1",
                    gatewayPort.ToString(CultureInfo.InvariantCulture),
                    sourcePath,
                ],
                TimeSpan.FromSeconds(30));
            Assert.True(storescu.ExitCode == 0, $"storescu failed: {storescu.Output}");

            var sopInstanceUid = sourceFile.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID);
            var deliveredJob = await WaitForDeliveredJobAsync(sopInstanceUid, TimeSpan.FromSeconds(30));
            Assert.NotNull(deliveredJob);

            var deliveredPath = await WaitForSingleFileAsync(peerOutput, TimeSpan.FromSeconds(20));
            Assert.NotNull(deliveredPath);
            var deliveredFile = DicomFile.Open(deliveredPath!);
            Assert.Empty(DicomDatasetComparer.Compare(sourceFile, deliveredFile));
            Assert.Equal(sopInstanceUid, deliveredFile.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID));

            await WriteEvidenceAsync(
                "m7-t1-dcmtk-scu-peer-scp.json",
                new Dictionary<string, object?>
                {
                    ["implementation"] = "DCMTK storescu -> Gateway -> fo-dicom InteropPeer SCP",
                    ["calledAeTitle"] = "DEST_PEER",
                    ["sopInstanceUid"] = sopInstanceUid,
                    ["transferSyntaxUid"] = sourceFile.FileMetaInfo.TransferSyntax.UID.UID,
                    ["datasetEqual"] = true,
                    ["deliveredJobId"] = deliveredJob!.Id,
                });
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task IndependentPeerScu_UnsupportedCases_AreRejectedWithoutPersistence()
    {
        DicomRuntime.EnsureInitialized();
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m7-interop-c-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        Directory.CreateDirectory(dataRoot);
        var gatewayPort = ProcessHelpers.GetFreePort();
        try
        {
            await ResetDatabaseAsync();
            await using var worker = await StartWorkerAsync(dataRoot, gatewayPort);

            var deflatedPath = Path.Combine(workRoot, "deflated.dcm");
            var unsupportedSopPath = Path.Combine(workRoot, "unsupported-sop.dcm");
            var proteins = await RunPeerAsync(
                "generate",
                "--output",
                deflatedPath,
                "--fixture-key",
                "m7-interop-deflated",
                "--transfer-syntax",
                "DeflatedExplicitVRLittleEndian");
            Assert.True(proteins.ExitCode == 0, $"InteropPeer generate deflated failed: {proteins.Output}");

            var unsupportedSop = await RunPeerAsync(
                "generate",
                "--output",
                unsupportedSopPath,
                "--fixture-key",
                "m7-interop-unsupported-sop",
                "--unsupported-sop");
            Assert.True(unsupportedSop.ExitCode == 0, $"InteropPeer generate unsupported SOP failed: {unsupportedSop.Output}");

            var deflatedStore = await RunPeerAsync(
                "store",
                "--host",
                "127.0.0.1",
                "--port",
                gatewayPort.ToString(CultureInfo.InvariantCulture),
                "--called-ae",
                "IMAGINGFLOW",
                "--calling-ae",
                "INDEPENDENT_PEER",
                "--input",
                deflatedPath,
                "--force-transfer-syntax",
                "DeflatedExplicitVRLittleEndian");
            Assert.True(deflatedStore.ExitCode != 0, $"Deflated transfer syntax peer store should fail: {deflatedStore.Output}");

            var unsupportedStore = await RunPeerAsync(
                "store",
                "--host",
                "127.0.0.1",
                "--port",
                gatewayPort.ToString(CultureInfo.InvariantCulture),
                "--called-ae",
                "IMAGINGFLOW",
                "--calling-ae",
                "INDEPENDENT_PEER",
                "--input",
                unsupportedSopPath);
            Assert.True(unsupportedStore.ExitCode != 0, $"Unsupported SOP peer store should fail: {unsupportedStore.Output}");

            await using var context = CreateContext();
            Assert.Equal(0, await context.DicomObjects.CountAsync());

            await WriteEvidenceAsync(
                "m7-t1-peer-rejections.json",
                new Dictionary<string, object?>
                {
                    ["implementation"] = "fo-dicom InteropPeer SCU -> Gateway",
                    ["deflatedTransferSyntaxRejected"] = true,
                    ["unsupportedSopClassRejected"] = true,
                    ["persistedObjects"] = 0,
                });
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    private async Task ResetDatabaseAsync()
    {
        await using var context = CreateContext();
        await context.Database.EnsureDeletedAsync();
        await context.Database.MigrateAsync();
    }

    private async Task AddDefaultRouteAsync(string name, string aeTitle, int port)
    {
        await using var context = CreateContext();
        var node = new DicomNode
        {
            Name = name,
            AeTitle = aeTitle,
            Host = "127.0.0.1",
            Port = port,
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
        context.DicomNodes.Add(node);
        context.RouteRules.Add(rule);
        await context.SaveChangesAsync();
    }

    private async Task<BackgroundProcess> StartWorkerAsync(string dataRoot, int gatewayPort)
    {
        var workerDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.WorkerHost");
        var workerEnvironment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Gateway__InstanceName"] = "ImagingFlow Gateway M7 Interop",
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
            ["Dicom__ListenIpAddress"] = "127.0.0.1",
            ["Dicom__ListenPort"] = gatewayPort.ToString(CultureInfo.InvariantCulture),
            ["Dicom__AeTitle"] = "IMAGINGFLOW",
            ["Dicom__DeliveryPollIntervalSeconds"] = "1",
            ["Dicom__DeliveryMaxAttempts"] = "2",
            ["Dicom__DeliveryRequestTimeoutSeconds"] = "5",
        };
        var worker = BackgroundProcess.Start(
            "dotnet",
            [workerDll],
            Path.GetDirectoryName(workerDll),
            workerEnvironment);
        try
        {
            await ProcessHelpers.WaitForDicomEchoAsync(gatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));
            return worker;
        }
        catch
        {
            await worker.DisposeAsync();
            throw;
        }
    }

    private static async Task<ProcessResult> RunPeerAsync(params string[] arguments)
    {
        var peerDll = ResolvePeerDll();
        var allArguments = new List<string> { peerDll };
        allArguments.AddRange(arguments);
        return await ProcessHelpers.RunAsync(
            "dotnet",
            allArguments,
            TimeSpan.FromSeconds(60),
            Path.GetDirectoryName(peerDll));
    }

    private static string ResolvePeerDll()
    {
        var repoRoot = ProcessHelpers.FindRepoRoot();
        var configuration = ProcessHelpers.GetBuildConfiguration();
        var dll = Path.Combine(
            repoRoot,
            "tools",
            "ImagingFlow.Gateway.InteropPeer",
            "bin",
            configuration,
            "net10.0",
            "ImagingFlow.Gateway.InteropPeer.dll");
        if (!File.Exists(dll))
        {
            throw new FileNotFoundException($"InteropPeer assembly not found at '{dll}'.", dll);
        }

        return dll;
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

    private static async Task<string?> WaitForSingleFileAsync(string directory, TimeSpan timeout)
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

    private static async Task WaitForFileOrProcessExitAsync(string path, BackgroundProcess process, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(path))
            {
                return;
            }

            if (process.HasExited)
            {
                throw new InvalidOperationException($"Process exited before creating '{path}'. Output: {process.Output}");
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"File '{path}' was not created within {timeout}. Output: {process.Output}");
    }

    private static async Task WriteEvidenceAsync(string fileName, Dictionary<string, object?> payload)
    {
        var repoRoot = ProcessHelpers.FindRepoRoot();
        var path = Path.Combine(repoRoot, "artifacts", "verification", fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        payload["timestampUtc"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(payload, ReportJsonOptions));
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
