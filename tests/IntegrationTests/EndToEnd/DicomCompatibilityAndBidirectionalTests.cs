using System.Globalization;
using System.Text;
using FellowOakDicom;
using FellowOakDicom.Imaging.NativeCodec;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Dicom;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

public sealed class DicomCompatibilityAndBidirectionalTests
{
    [Fact]
    public async Task Compat001_DefaultOff_DeflatedTransferSyntax_IsRejectedWithoutSuccess()
    {
        var ingestion = new FakeIngestionService();
        var audit = new FakeAuditEventWriter();
        await using var server = await InProcessScp.StartAsync(ingestion, audit);
        var sourcePath = CreateFile(DicomTransferSyntax.DeflatedExplicitVRLittleEndian);
        var configPath = CreateDeflatedOnlyAssociationConfig();
        try
        {
            var result = await ProcessHelpers.RunAsync(
                "storescu",
                [
                    "-xf", configPath, "DeflatedProfile",
                    "-aet", "LEGACY_SCU",
                    "-aec", "IMAGINGFLOW",
                    "127.0.0.1",
                    server.Port.ToString(CultureInfo.InvariantCulture),
                    sourcePath,
                ],
                TimeSpan.FromSeconds(30));

            Assert.NotEqual(0, result.ExitCode);
            Assert.Equal(0, ingestion.CallCount);
            Assert.Empty(audit.Entries);
        }
        finally
        {
            File.Delete(sourcePath);
            File.Delete(configPath);
        }
    }

    [Fact]
    public async Task Compat001_PermissiveMode_AllowedCaller_AcceptsDeflatedAndAudits()
    {
        var ingestion = new FakeIngestionService();
        var audit = new FakeAuditEventWriter();
        var options = new DicomOptions
        {
            AeTitle = "IMAGINGFLOW",
            Compatibility = new DicomCompatibilityOptions
            {
                PermissiveParsingEnabled = true,
                AllowedCallingAeTitles = ["LEGACY_SCU"],
            },
        };
        await using var server = await InProcessScp.StartAsync(ingestion, audit, options);
        var sourcePath = CreateFile(DicomTransferSyntax.DeflatedExplicitVRLittleEndian);
        var configPath = CreateDeflatedOnlyAssociationConfig();
        try
        {
            var result = await ProcessHelpers.RunAsync(
                "storescu",
                [
                    "-xf", configPath, "DeflatedProfile",
                    "-aet", "LEGACY_SCU",
                    "-aec", "IMAGINGFLOW",
                    "127.0.0.1",
                    server.Port.ToString(CultureInfo.InvariantCulture),
                    sourcePath,
                ],
                TimeSpan.FromSeconds(30));

            Assert.True(result.ExitCode == 0, $"storescu failed with exit code {result.ExitCode}. Output: {result.Output}");
            Assert.Equal(1, ingestion.CallCount);
            Assert.Contains(
                audit.Entries,
                entry => entry.Action == DicomCompatibilityPolicy.PermissiveParsingAuditAction
                    && entry.Resource == "association:LEGACY_SCU");
            Assert.Contains(
                audit.Entries,
                entry => entry.Action == DicomCompatibilityPolicy.PermissiveParsingAuditAction
                    && entry.Resource.StartsWith("dicom_object:", StringComparison.Ordinal));
            Assert.All(
                audit.Entries,
                entry => Assert.Equal(ImagingFlow.Gateway.Core.Domain.AuditOutcome.Success, entry.Outcome));
        }
        finally
        {
            File.Delete(sourcePath);
            File.Delete(configPath);
        }
    }

    [Fact]
    public async Task Compat001_PermissiveMode_NonAllowedCaller_IsRejectedWithoutAudit()
    {
        var ingestion = new FakeIngestionService();
        var audit = new FakeAuditEventWriter();
        var options = new DicomOptions
        {
            AeTitle = "IMAGINGFLOW",
            Compatibility = new DicomCompatibilityOptions
            {
                PermissiveParsingEnabled = true,
                AllowedCallingAeTitles = ["LEGACY_SCU"],
            },
        };
        await using var server = await InProcessScp.StartAsync(ingestion, audit, options);
        var sourcePath = CreateFile(DicomTransferSyntax.DeflatedExplicitVRLittleEndian);
        var configPath = CreateDeflatedOnlyAssociationConfig();
        try
        {
            var result = await ProcessHelpers.RunAsync(
                "storescu",
                [
                    "-xf", configPath, "DeflatedProfile",
                    "-aet", "OTHER_SCU",
                    "-aec", "IMAGINGFLOW",
                    "127.0.0.1",
                    server.Port.ToString(CultureInfo.InvariantCulture),
                    sourcePath,
                ],
                TimeSpan.FromSeconds(30));

            Assert.NotEqual(0, result.ExitCode);
            Assert.Equal(0, ingestion.CallCount);
            Assert.Empty(audit.Entries);
        }
        finally
        {
            File.Delete(sourcePath);
            File.Delete(configPath);
        }
    }

    [Fact]
    public async Task FoDicomScu_ToGatewayScp_StoresSupportedObject()
    {
        DicomRuntime.EnsureInitialized();
        var ingestion = new FakeIngestionService();
        var audit = new FakeAuditEventWriter();
        await using var server = await InProcessScp.StartAsync(ingestion, audit);
        var sourcePath = CreateFile(DicomTransferSyntax.ExplicitVRLittleEndian);
        try
        {
            var client = DicomClientFactory.Create(
                "127.0.0.1",
                server.Port,
                false,
                "FODICOM_SCU",
                "IMAGINGFLOW");
            client.NegotiateAsyncOps();
            var request = new DicomCStoreRequest(DicomFile.Open(sourcePath));
            await client.AddRequestAsync(request);
            await client.SendAsync();

            Assert.Equal(1, ingestion.CallCount);
            Assert.Equal(
                SyntheticDicomFixtureGenerator.CreateUids(SyntheticDicomFixtureGenerator.DefaultFixtureKey).Instance,
                ingestion.Requests[0].Metadata.SopInstanceUid);
            Assert.Empty(audit.Entries);
        }
        finally
        {
            File.Delete(sourcePath);
        }
    }

    [Fact]
    public async Task GatewayScu_ToDcmtkStorescp_DeliversSupportedObject()
    {
        DicomRuntime.EnsureInitialized();
        var sourcePath = CreateFile(DicomTransferSyntax.ExplicitVRLittleEndian);
        var destination = Path.Combine(Path.GetTempPath(), $"ifgw-dcmtk-dest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(destination);
        var port = ProcessHelpers.GetFreePort();
        try
        {
            await using var storescp = BackgroundProcess.Start(
                "storescp",
                ["-od", destination, "-aet", "DEST_SCP", port.ToString(CultureInfo.InvariantCulture)]);
            await ProcessHelpers.WaitForDicomEchoAsync(port, "DEST_SCP", TimeSpan.FromSeconds(15));

            var scu = new DicomStoreScu(
                NullLoggerFactory.Instance,
                new DicomOptions { DeliveryRequestTimeoutSeconds = 10 });
            var result = await scu.SendAsync(
                new DicomStoreSendRequest(
                    "127.0.0.1",
                    port,
                    "IMAGINGFLOW",
                    "DEST_SCP",
                    sourcePath,
                    Guid.NewGuid().ToString("N")),
                CancellationToken.None);

            Assert.True(result.Success, $"DicomStoreScu failed: {result.ErrorCode} {result.ErrorMessage}");

            var destinationFile = await WaitForFileAsync(destination, TimeSpan.FromSeconds(15));
            Assert.NotNull(destinationFile);
            var delivered = DicomFile.Open(destinationFile!);
            Assert.Equal(
                SyntheticDicomFixtureGenerator.CreateUids(SyntheticDicomFixtureGenerator.DefaultFixtureKey).Instance,
                delivered.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID));
        }
        finally
        {
            File.Delete(sourcePath);
            if (Directory.Exists(destination))
            {
                Directory.Delete(destination, recursive: true);
            }
        }
    }

    private static string CreateFile(DicomTransferSyntax transferSyntax)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-compat-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { TransferSyntax = transferSyntax }, path);
        return path;
    }

    private static string CreateDeflatedOnlyAssociationConfig()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-compat-as-{Guid.NewGuid():N}.cfg");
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

    private static async Task<string?> WaitForFileAsync(string directory, TimeSpan timeout)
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

    private sealed class FakeIngestionService : ICStoreIngestionService
    {
        public int CallCount => Requests.Count;

        public List<CStoreIngestionRequest> Requests { get; } = [];

        public Task<CStoreIngestionResult> IngestAsync(CStoreIngestionRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(CStoreIngestionResult.Succeeded(Guid.NewGuid(), 1));
        }
    }

    private sealed class FakeAuditEventWriter : IAuditEventWriter
    {
        private readonly object _sync = new();
        private readonly List<AuditEntry> _entries = [];

        public IReadOnlyList<AuditEntry> Entries
        {
            get
            {
                lock (_sync)
                {
                    return _entries.ToArray();
                }
            }
        }

        public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                _entries.Add(entry);
            }

            return Task.CompletedTask;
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

        public static async Task<InProcessScp> StartAsync(
            ICStoreIngestionService ingestion,
            IAuditEventWriter auditEventWriter,
            DicomOptions? options = null)
        {
            DicomRuntime.EnsureInitialized();
            var services = new ServiceCollection();
            services.AddFellowOakDicom().AddTranscoderManager<NativeTranscoderManager>();
            var provider = services.BuildServiceProvider();
            var scope = provider.CreateScope();
            var dependencies = scope.ServiceProvider.GetRequiredService<DicomServerDependencies>();
            options ??= new DicomOptions { AeTitle = "IMAGINGFLOW" };
            var server = new GatewayCStoreScpServer(
                dependencies,
                ingestion,
                new FakeSpoolStorage(),
                options,
                auditEventWriter: auditEventWriter)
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
