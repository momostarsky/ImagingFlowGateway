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

public sealed class CStoreProtocolIntegrationTests
{
    [Fact]
    public async Task Storescu_UnsupportedSopClass_IsRejectedWithoutSuccess()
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
    public async Task Storescu_UnsupportedTransferSyntax_IsRejectedWithoutSuccess()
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
    public async Task Storescu_SupportedFile_IsAcceptedAndIngested()
    {
        var ingestion = new FakeIngestionService();
        await using var server = await InProcessScp.StartAsync(ingestion);
        var sourcePath = CreateSupportedFile();
        try
        {
            var result = await ProcessHelpers.RunAsync(
                "storescu",
                ["-aet", "TEST_SCU", "-aec", "IMAGINGFLOW", "127.0.0.1", server.Port.ToString(CultureInfo.InvariantCulture), sourcePath],
                TimeSpan.FromSeconds(30));

            Assert.True(result.ExitCode == 0, $"storescu failed with exit code {result.ExitCode}. Output: {result.Output}");
            Assert.Equal(1, ingestion.CallCount);
        }
        finally
        {
            File.Delete(sourcePath);
        }
    }

    [Fact]
    public async Task DicomStoreScu_UnsupportedSopClass_ReturnsFailureWithoutSending()
    {
        DicomRuntime.EnsureInitialized();
        var sourcePath = CreateUnsupportedSopClassFile();
        try
        {
            var scu = new DicomStoreScu(
                Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
                new DicomOptions { DeliveryRequestTimeoutSeconds = 5 },
                (_, _, _, _, _) => throw new InvalidOperationException("The client must not be created for an unsupported object."));

            var result = await scu.SendAsync(
                new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", sourcePath, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.False(result.Retryable);
            Assert.Equal(DicomObjectValidator.UnsupportedSopClassErrorCode, result.ErrorCode);
        }
        finally
        {
            File.Delete(sourcePath);
        }
    }

    [Fact]
    public async Task DicomStoreScu_UnsupportedTransferSyntax_ReturnsFailureWithoutSending()
    {
        DicomRuntime.EnsureInitialized();
        var sourcePath = CreateDeflatedFile();
        try
        {
            var scu = new DicomStoreScu(
                Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
                new DicomOptions { DeliveryRequestTimeoutSeconds = 5 },
                (_, _, _, _, _) => throw new InvalidOperationException("The client must not be created for an unsupported object."));

            var result = await scu.SendAsync(
                new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", sourcePath, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.False(result.Retryable);
            Assert.Equal(DicomObjectValidator.UnsupportedTransferSyntaxErrorCode, result.ErrorCode);
        }
        finally
        {
            File.Delete(sourcePath);
        }
    }

    private static string CreateDeflatedOnlyAssociationConfig()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-as-{Guid.NewGuid():N}.cfg");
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

    private static string CreateSupportedFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-proto-ok-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(null, path);
        return path;
    }

    private static string CreateDeflatedFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-proto-deflated-{Guid.NewGuid():N}.dcm");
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
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-proto-sop-{Guid.NewGuid():N}.dcm");
        file.Save(path);
        return path;
    }

    private sealed class FakeIngestionService : ICStoreIngestionService
    {
        public int CallCount { get; private set; }

        public Task<CStoreIngestionResult> IngestAsync(CStoreIngestionRequest request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(CStoreIngestionResult.Succeeded(Guid.NewGuid(), 1));
        }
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

        public static async Task<InProcessScp> StartAsync(ICStoreIngestionService ingestion)
        {
            DicomRuntime.EnsureInitialized();
            var services = new ServiceCollection();
            services.AddFellowOakDicom().AddTranscoderManager<NativeTranscoderManager>();
            var provider = services.BuildServiceProvider();
            var scope = provider.CreateScope();
            var dependencies = scope.ServiceProvider.GetRequiredService<DicomServerDependencies>();
            var server = new GatewayCStoreScpServer(
                dependencies,
                ingestion,
                new FakeSpoolStorage(),
                new DicomOptions { AeTitle = "IMAGINGFLOW" })
            {
                ServiceScope = scope,
            };

            var port = ProcessHelpers.GetFreePort();
            var listenTask = server.StartAsync(
                "127.0.0.1",
                port,
                null,
                Encoding.ASCII,
                new DicomServiceOptions(),
                null,
                new DicomServerOptions { MaxClientsAllowed = 4 });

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
