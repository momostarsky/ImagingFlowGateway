using System.Globalization;
using System.Text;
using FellowOakDicom;
using FellowOakDicom.Imaging.NativeCodec;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Dicom;
using Microsoft.Extensions.DependencyInjection;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

/// <summary>
/// Protocol acceptance tests mapped to the DICOM-001..005 test cases in the technical plan.
/// </summary>
public sealed class DicomProtocolAcceptanceTests
{
    [Fact]
    public async Task Dicom001_CEchoSender_ReceivesSuccessStatus()
    {
        var ingestion = new FakeIngestionService();
        await using var server = await InProcessScp.StartAsync(ingestion);

        var result = await ProcessHelpers.RunAsync(
            "echoscu",
            ["-aet", "TEST_SCU", "-aec", "IMAGINGFLOW", "127.0.0.1", server.Port.ToString(CultureInfo.InvariantCulture)],
            TimeSpan.FromSeconds(30));

        Assert.True(result.ExitCode == 0, $"echoscu failed with exit code {result.ExitCode}. Output: {result.Output}");
        Assert.Equal(0, ingestion.CallCount);
    }

    [Fact]
    public async Task Dicom002_ValidObject_IsStoredAndIngested()
    {
        var capturedPath = Path.Combine(Path.GetTempPath(), $"ifgw-accept-captured-{Guid.NewGuid():N}.dcm");
        var ingestion = new FakeIngestionService(request => File.Copy(request.TempFilePath, capturedPath));
        await using var server = await InProcessScp.StartAsync(ingestion);
        var sourcePath = CreateSyntheticFile("dicom-002");
        try
        {
            var result = await ProcessHelpers.RunAsync(
                "storescu",
                ["-aet", "TEST_SCU", "-aec", "IMAGINGFLOW", "127.0.0.1", server.Port.ToString(CultureInfo.InvariantCulture), sourcePath],
                TimeSpan.FromSeconds(30));

            Assert.True(result.ExitCode == 0, $"storescu failed with exit code {result.ExitCode}. Output: {result.Output}");
            Assert.Equal(1, ingestion.CallCount);
            var request = Assert.Single(ingestion.Requests);
            Assert.True(File.Exists(capturedPath), $"Expected received temp file '{request.TempFilePath}' to be captured.");
            Assert.Equal(ProcessHelpers.ComputeSha256(capturedPath), request.Sha256);
            Assert.Equal(new FileInfo(capturedPath).Length, request.SizeBytes);
            Assert.Equal(
                SyntheticDicomFixtureGenerator.CreateUids("dicom-002").Instance,
                request.Metadata.SopInstanceUid);
        }
        finally
        {
            File.Delete(sourcePath);
            File.Delete(capturedPath);
        }
    }

    [Fact]
    public async Task Dicom003_UnsupportedSopClass_IsRejectedWithoutSuccess()
    {
        var ingestion = new FakeIngestionService();
        await using var server = await InProcessScp.StartAsync(ingestion);
        var sourcePath = CreateUnsupportedSopClassFile();
        try
        {
            var result = await ProcessHelpers.RunAsync(
                "storescu",
                ["-aet", "TEST_SCU", "-aec", "IMAGINGFLOW", "127.0.0.1", server.Port.ToString(CultureInfo.InvariantCulture), sourcePath],
                TimeSpan.FromSeconds(30));

            Assert.NotEqual(0, result.ExitCode);
            Assert.Equal(0, ingestion.CallCount);
        }
        finally
        {
            File.Delete(sourcePath);
        }
    }

    [Fact]
    public async Task Dicom004_UnsupportedTransferSyntax_IsRejectedWithoutSuccess()
    {
        var ingestion = new FakeIngestionService();
        await using var server = await InProcessScp.StartAsync(ingestion);
        var sourcePath = CreateDeflatedFile();
        var configPath = CreateDeflatedOnlyAssociationConfig();
        try
        {
            var result = await ProcessHelpers.RunAsync(
                "storescu",
                [
                    "-xf", configPath, "DeflatedProfile",
                    "-aet", "TEST_SCU",
                    "-aec", "IMAGINGFLOW",
                    "127.0.0.1",
                    server.Port.ToString(CultureInfo.InvariantCulture),
                    sourcePath,
                ],
                TimeSpan.FromSeconds(30));

            Assert.NotEqual(0, result.ExitCode);
            Assert.Equal(0, ingestion.CallCount);
        }
        finally
        {
            File.Delete(sourcePath);
            File.Delete(configPath);
        }
    }

    [Fact]
    public async Task Dicom005_MultipleObjects_EachHasIndependentResultAndRecord()
    {
        var ingestion = new FakeIngestionService();
        await using var server = await InProcessScp.StartAsync(ingestion);
        var firstPath = CreateSyntheticFile("dicom-005-a");
        var secondPath = CreateSyntheticFile("dicom-005-b");
        try
        {
            var result = await ProcessHelpers.RunAsync(
                "storescu",
                [
                    "-aet", "TEST_SCU",
                    "-aec", "IMAGINGFLOW",
                    "127.0.0.1",
                    server.Port.ToString(CultureInfo.InvariantCulture),
                    firstPath,
                    secondPath,
                ],
                TimeSpan.FromSeconds(30));

            Assert.True(result.ExitCode == 0, $"storescu failed with exit code {result.ExitCode}. Output: {result.Output}");
            Assert.Equal(2, ingestion.CallCount);
            var instanceUids = ingestion.Requests
                .Select(request => request.Metadata.SopInstanceUid)
                .ToArray();
            Assert.Equal(2, instanceUids.Distinct(StringComparer.Ordinal).Count());
            Assert.Contains(SyntheticDicomFixtureGenerator.CreateUids("dicom-005-a").Instance, instanceUids);
            Assert.Contains(SyntheticDicomFixtureGenerator.CreateUids("dicom-005-b").Instance, instanceUids);
        }
        finally
        {
            File.Delete(firstPath);
            File.Delete(secondPath);
        }
    }

    [Fact]
    public async Task ConcurrentStoreLimit_ReturnsOutOfResources_WithoutIngestingSecondObject()
    {
        var ingestion = new BlockingIngestionService();
        await using var server = await InProcessScp.StartAsync(ingestion, maxConcurrentStores: 1);
        var firstPath = CreateSyntheticFile("concurrent-a");
        var secondPath = CreateSyntheticFile("concurrent-b");
        try
        {
            var firstStore = ProcessHelpers.RunAsync(
                "storescu",
                ["-aet", "TEST_SCU", "-aec", "IMAGINGFLOW", "127.0.0.1", server.Port.ToString(CultureInfo.InvariantCulture), firstPath],
                TimeSpan.FromSeconds(30));

            await ingestion.WaitForFirstRequestAsync(TimeSpan.FromSeconds(15));

            var secondResult = await ProcessHelpers.RunAsync(
                "storescu",
                ["-aet", "TEST_SCU", "-aec", "IMAGINGFLOW", "127.0.0.1", server.Port.ToString(CultureInfo.InvariantCulture), secondPath],
                TimeSpan.FromSeconds(30));

            Assert.NotEqual(0, secondResult.ExitCode);
            Assert.Equal(1, ingestion.CallCount);

            ingestion.Release();
            var firstResult = await firstStore;
            Assert.True(firstResult.ExitCode == 0, $"storescu failed with exit code {firstResult.ExitCode}. Output: {firstResult.Output}");
            Assert.Equal(1, ingestion.CallCount);
        }
        finally
        {
            ingestion.Release();
            File.Delete(firstPath);
            File.Delete(secondPath);
        }
    }

    private static string CreateSyntheticFile(string fixtureKey)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-accept-{fixtureKey}-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = fixtureKey }, path);
        return path;
    }

    private static string CreateDeflatedFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-accept-deflated-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(
            new SyntheticDicomFixtureSpec { TransferSyntax = DicomTransferSyntax.DeflatedExplicitVRLittleEndian },
            path);
        return path;
    }

    private static string CreateUnsupportedSopClassFile()
    {
        DicomRuntime.EnsureInitialized();
        var dataset = SyntheticDicomFixtureGenerator.CreateDataset();
        dataset.AddOrUpdate(DicomTag.SOPClassUID, DicomUID.PatientRootQueryRetrieveInformationModelFind);
        var file = new DicomFile(dataset);
        file.FileMetaInfo.MediaStorageSOPClassUID = DicomUID.PatientRootQueryRetrieveInformationModelFind;
        file.FileMetaInfo.MediaStorageSOPInstanceUID = DicomUID.Parse(
            dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID));
        file.FileMetaInfo.TransferSyntax = DicomTransferSyntax.ExplicitVRLittleEndian;
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-accept-sop-{Guid.NewGuid():N}.dcm");
        file.Save(path);
        return path;
    }

    private static string CreateDeflatedOnlyAssociationConfig()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-accept-as-{Guid.NewGuid():N}.cfg");
        File.WriteAllText(
            path,
            """
            [[TransferSyntaxes]]
            [DeflatedOnly]
            TransferSyntax1 = 1.2.840.10008.1.2.1.99

            [[PresentationContexts]]
            [DeflatedSC]
            PresentationContext1 = SecondaryCaptureImageStorage\DeflatedOnly

            [[Profiles]]
            [DeflatedProfile]
            PresentationContexts = DeflatedSC
            """);
        return path;
    }

    private sealed class FakeIngestionService(Action<CStoreIngestionRequest>? onIngest = null) : ICStoreIngestionService
    {
        public int CallCount => Requests.Count;

        public List<CStoreIngestionRequest> Requests { get; } = [];

        public Task<CStoreIngestionResult> IngestAsync(CStoreIngestionRequest request, CancellationToken cancellationToken)
        {
            onIngest?.Invoke(request);
            Requests.Add(request);
            return Task.FromResult(CStoreIngestionResult.Succeeded(Guid.NewGuid(), 1));
        }
    }

    private sealed class BlockingIngestionService : ICStoreIngestionService
    {
        private readonly TaskCompletionSource _firstRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public async Task<CStoreIngestionResult> IngestAsync(CStoreIngestionRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            _firstRequest.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return CStoreIngestionResult.Succeeded(Guid.NewGuid(), 1);
        }

        public Task WaitForFirstRequestAsync(TimeSpan timeout)
            => _firstRequest.Task.WaitAsync(timeout);

        public void Release() => _release.TrySetResult();
    }

    private sealed class FakeSpoolStorage : ISpoolStorage
    {
        public Task<SpoolWriteResult> WriteAsync(string sourcePath, Guid objectId, string sopInstanceUid, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task QuarantineAsync(string sourcePath, string reason, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public string ResolvePath(string relativePath) => relativePath;
    }

    private sealed class InProcessScp : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly GatewayCStoreScpServer _server;
        private readonly Task _listenTask;

        private InProcessScp(ServiceProvider provider, GatewayCStoreScpServer server, Task listenTask, int port)
        {
            _provider = provider;
            _server = server;
            _listenTask = listenTask;
            Port = port;
        }

        public int Port { get; }

        public static async Task<InProcessScp> StartAsync(ICStoreIngestionService ingestion, int maxConcurrentStores = 8)
        {
            DicomRuntime.EnsureInitialized();
            var services = new ServiceCollection();
            services.AddFellowOakDicom().AddTranscoderManager<NativeTranscoderManager>();
            var provider = services.BuildServiceProvider();
            var scope = provider.CreateScope();
            var dependencies = scope.ServiceProvider.GetRequiredService<DicomServerDependencies>();
            var options = new DicomOptions
            {
                AeTitle = "IMAGINGFLOW",
                MaxConcurrentStores = maxConcurrentStores,
            };
            var server = new GatewayCStoreScpServer(
                dependencies,
                ingestion,
                new FakeSpoolStorage(),
                options)
            {
                ServiceScope = scope,
            };

            var port = ProcessHelpers.GetFreePort();
            var listenTask = server.StartAsync(
                "127.0.0.1",
                port,
                null,
                Encoding.ASCII,
                DicomScpOptionsFactory.CreateServiceOptions(options),
                null,
                DicomScpOptionsFactory.CreateServerOptions(options));

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!server.IsListening && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }

            if (!server.IsListening)
            {
                server.Dispose();
                provider.Dispose();
                throw new InvalidOperationException("The in-process DICOM SCP did not start listening.");
            }

            return new InProcessScp(provider, server, listenTask, port);
        }

        public async ValueTask DisposeAsync()
        {
            _server.Dispose();
            try
            {
                await _listenTask.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Listener shutdown exceptions are expected during test cleanup.
            }

            _provider.Dispose();
        }
    }
}
