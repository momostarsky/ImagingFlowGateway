using System.Globalization;
using System.Text;
using FellowOakDicom;
using FellowOakDicom.Imaging.NativeCodec;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.Ingestion;
using ImagingFlow.Gateway.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

public sealed class NoFalseSuccessTests
{
    [Fact]
    public async Task Storescu_ReceivesFailure_WhenIngestionFails()
    {
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Failed(CStoreFailureKind.Persistence, "PERSISTENCE_FAILED", "database unavailable"),
        };
        await using var server = await InProcessScp.StartAsync(ingestion, new FakeSpoolStorage());
        var sourcePath = CreateSyntheticFile();
        try
        {
            var result = await ProcessHelpers.RunAsync(
                "storescu",
                ["-aet", "TEST_SCU", "-aec", "IMAGINGFLOW", "127.0.0.1", server.Port.ToString(CultureInfo.InvariantCulture), sourcePath],
                TimeSpan.FromSeconds(30));

            Assert.NotEqual(0, result.ExitCode);
            Assert.Equal(1, ingestion.CallCount);
        }
        finally
        {
            File.Delete(sourcePath);
        }
    }

    [Fact]
    public async Task Storescu_ReceivesFailure_WhenIngestionThrows()
    {
        var ingestion = new FakeIngestionService { Exception = new InvalidOperationException("boom") };
        await using var server = await InProcessScp.StartAsync(ingestion, new FakeSpoolStorage());
        var sourcePath = CreateSyntheticFile();
        try
        {
            var result = await ProcessHelpers.RunAsync(
                "storescu",
                ["-aet", "TEST_SCU", "-aec", "IMAGINGFLOW", "127.0.0.1", server.Port.ToString(CultureInfo.InvariantCulture), sourcePath],
                TimeSpan.FromSeconds(30));

            Assert.NotEqual(0, result.ExitCode);
            Assert.Equal(1, ingestion.CallCount);
        }
        finally
        {
            File.Delete(sourcePath);
        }
    }

    [Fact]
    public async Task Storescu_ReceivesSuccess_WhenNoRoute_AndPersistsObject()
    {
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-noroute-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        Directory.CreateDirectory(dataRoot);
        var spool = new SpoolStorage(dataRoot);
        var routing = new FakeRoutingEngine { Decision = RoutingDecision.NoRoute("NO_MATCHING_RULE") };
        var persistence = new FakePersistence();
        var ingestion = new CStoreIngestionService(spool, routing, persistence);
        await using var server = await InProcessScp.StartAsync(ingestion, spool);
        var sourcePath = CreateSyntheticFile();
        try
        {
            var result = await ProcessHelpers.RunAsync(
                "storescu",
                ["-aet", "TEST_SCU", "-aec", "IMAGINGFLOW", "127.0.0.1", server.Port.ToString(CultureInfo.InvariantCulture), sourcePath],
                TimeSpan.FromSeconds(30));

            Assert.Equal(0, result.ExitCode);
            Assert.Equal(1, persistence.CallCount);
            Assert.NotNull(persistence.LastData);
            Assert.Empty(persistence.LastData!.DestinationIds);
            Assert.Null(persistence.LastData.RuleId);
            Assert.NotEmpty(Directory.GetFiles(spool.Layout.ObjectsPath, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(spool.Layout.QuarantinePath));
        }
        finally
        {
            File.Delete(sourcePath);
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

    private static string CreateSyntheticFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-nofalse-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(null, path);
        return path;
    }

    private sealed class FakeIngestionService : ICStoreIngestionService
    {
        public CStoreIngestionResult Result { get; set; } = CStoreIngestionResult.Succeeded(Guid.NewGuid(), 1);

        public Exception? Exception { get; set; }

        public int CallCount { get; private set; }

        public Task<CStoreIngestionResult> IngestAsync(CStoreIngestionRequest request, CancellationToken cancellationToken)
        {
            CallCount++;
            if (Exception is not null)
            {
                throw Exception;
            }

            return Task.FromResult(Result);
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

    private sealed class FakeRoutingEngine : IRoutingEngine
    {
        public RoutingDecision Decision { get; set; } = RoutingDecision.NoRoute("NO_MATCHING_RULE");

        public Task<RoutingDecision> RouteAsync(CStoreMetadata metadata, CancellationToken cancellationToken)
            => Task.FromResult(Decision);
    }

    private sealed class FakePersistence : ICStorePersistence
    {
        public int CallCount { get; private set; }

        public PersistedObjectData? LastData { get; private set; }

        public Task<PersistedObjectResult> PersistAsync(PersistedObjectData data, CancellationToken cancellationToken)
        {
            CallCount++;
            LastData = data;
            return Task.FromResult(PersistedObjectResult.Succeeded(data.ObjectId, data.DestinationIds.Length));
        }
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

        public static async Task<InProcessScp> StartAsync(ICStoreIngestionService ingestion, ISpoolStorage spool)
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
                spool,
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
