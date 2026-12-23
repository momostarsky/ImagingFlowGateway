using System.Net;
using System.Net.Sockets;
using FellowOakDicom;
using FellowOakDicom.Imaging.NativeCodec;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using FellowOakDicom.Network.Tls;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Dicom;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomStoreScuTests
{
    [Fact]
    public async Task SendAsync_Succeeds_WhenScpAccepts()
    {
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Succeeded(Guid.NewGuid(), 1),
        };
        await using var server = await TestScpServer.StartAsync(ingestion);
        var path = CreateSyntheticFile();
        try
        {
            var scu = CreateScu();
            var result = await scu.SendAsync(
                new DicomStoreSendRequest("127.0.0.1", server.Port, "TEST_SCU", "IMAGINGFLOW", path, SyntheticDicomFixtureGenerator.CreateUids(SyntheticDicomFixtureGenerator.DefaultFixtureKey).Instance),
                CancellationToken.None);

            Assert.True(result.Success, $"ErrorCode={result.ErrorCode}, ErrorMessage={result.ErrorMessage}");
            Assert.Equal(1, ingestion.CallCount);
            var received = Assert.IsType<CStoreIngestionRequest>(ingestion.LastRequest);
            Assert.True(ingestion.TempFileExistedAtIngestion);
            Assert.Equal(SyntheticDicomFixtureGenerator.CreateUids(SyntheticDicomFixtureGenerator.DefaultFixtureKey).Instance, received.Metadata.SopInstanceUid);
            Assert.Equal("TEST_SCU", received.Metadata.SourceAeTitle);
            Assert.Equal(ingestion.TempFileSizeAtIngestion, received.SizeBytes);
            Assert.True(received.SizeBytes > 0);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_ReturnsNonRetryableFailure_WhenScpRejectsValidation()
    {
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Failed(CStoreFailureKind.Validation, "VALIDATION_FAILED", "bad dataset"),
        };
        await using var server = await TestScpServer.StartAsync(ingestion);
        var path = CreateSyntheticFile();
        try
        {
            var result = await CreateScu().SendAsync(
                new DicomStoreSendRequest("127.0.0.1", server.Port, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.False(result.Retryable);
            Assert.Equal("C_STORE_C000", result.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_ReturnsRetryableFailure_WhenScpReturnsOutOfResources()
    {
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Failed(CStoreFailureKind.Capacity, "CAPACITY", "spool full"),
        };
        await using var server = await TestScpServer.StartAsync(ingestion);
        var path = CreateSyntheticFile();
        try
        {
            var result = await CreateScu().SendAsync(
                new DicomStoreSendRequest("127.0.0.1", server.Port, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.True(result.Retryable);
            Assert.Equal("C_STORE_A700", result.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_ReturnsNonRetryableFailure_WhenAssociationRejected()
    {
        var ingestion = new FakeIngestionService();
        await using var server = await TestScpServer.StartAsync(ingestion);
        var path = CreateSyntheticFile();
        try
        {
            var result = await CreateScu().SendAsync(
                new DicomStoreSendRequest("127.0.0.1", server.Port, "TEST_SCU", "WRONG_AE", path, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.False(result.Retryable);
            Assert.Equal("ASSOCIATION_REJECTED", result.ErrorCode);
            Assert.Equal(0, ingestion.CallCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_ReturnsRetryableFailure_WhenConnectionRefused()
    {
        var port = GetFreePort();
        var path = CreateSyntheticFile();
        try
        {
            var result = await CreateScu().SendAsync(
                new DicomStoreSendRequest("127.0.0.1", port, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.True(result.Retryable);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_ReturnsInvalidRequest_ForMissingFields()
    {
        var result = await CreateScu().SendAsync(
            new DicomStoreSendRequest("", 11112, "TEST_SCU", "IMAGINGFLOW", "/tmp/x.dcm", "2.25.1"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.Retryable);
        Assert.Equal("INVALID_REQUEST", result.ErrorCode);
    }

    [Fact]
    public async Task SendAsync_ReturnsObjectFileMissing_WhenFileDoesNotExist()
    {
        var result = await CreateScu().SendAsync(
            new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.dcm"), "2.25.1"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.Retryable);
        Assert.Equal("OBJECT_FILE_MISSING", result.ErrorCode);
    }

    [Fact]
    public async Task SendAsync_ReturnsUnsupportedSopClass_WithoutCreatingClient()
    {
        var path = CreateUnsupportedSopClassFile();
        var factoryCalled = false;
        var scu = new DicomStoreScu(
            NullLoggerFactory.Instance,
            new DicomOptions { DeliveryRequestTimeoutSeconds = 5 },
            (_, _, _, _, _) =>
            {
                factoryCalled = true;
                return new FakeDicomClient();
            });
        try
        {
            var result = await scu.SendAsync(
                new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.False(result.Retryable);
            Assert.Equal(DicomObjectValidator.UnsupportedSopClassErrorCode, result.ErrorCode);
            Assert.False(factoryCalled);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_ReturnsUnsupportedTransferSyntax_WithoutCreatingClient()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-scu-deflated-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(
            new SyntheticDicomFixtureSpec { TransferSyntax = DicomTransferSyntax.DeflatedExplicitVRLittleEndian },
            path);
        var factoryCalled = false;
        var scu = new DicomStoreScu(
            NullLoggerFactory.Instance,
            new DicomOptions { DeliveryRequestTimeoutSeconds = 5 },
            (_, _, _, _, _) =>
            {
                factoryCalled = true;
                return new FakeDicomClient();
            });
        try
        {
            var result = await scu.SendAsync(
                new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.False(result.Retryable);
            Assert.Equal(DicomObjectValidator.UnsupportedTransferSyntaxErrorCode, result.ErrorCode);
            Assert.False(factoryCalled);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_ReturnsInvalidDicomFile_WhenFileIsNotDicom()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-scu-bad-{Guid.NewGuid():N}.dcm");
        File.WriteAllText(path, "not a dicom file");
        try
        {
            var result = await CreateScu().SendAsync(
                new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.False(result.Retryable);
            Assert.Equal(DicomObjectValidator.InvalidDicomFileErrorCode, result.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_Throws_WhenCancelled()
    {
        var path = CreateSyntheticFile();
        try
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateScu().SendAsync(
                new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1"),
                cts.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_ThrowsForNullRequest()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => CreateScu().SendAsync(null!, CancellationToken.None));
    }

    [Fact]
    public async Task SendAsync_ReturnsRetryableTimeout_WhenRequestTimesOut()
    {
        var path = CreateSyntheticFile();
        try
        {
            var client = new FakeDicomClient();
            client.OnSend = (_, _) =>
            {
                client.RaiseRequestTimedOut();
                return Task.CompletedTask;
            };
            var scu = CreateScu(client);

            var result = await scu.SendAsync(
                new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.True(result.Retryable);
            Assert.Equal("DELIVERY_TIMEOUT", result.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_ReturnsRetryableNoResponse_WhenNoResponseReceived()
    {
        var path = CreateSyntheticFile();
        try
        {
            var client = new FakeDicomClient();
            var scu = CreateScu(client);

            var result = await scu.SendAsync(
                new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.True(result.Retryable);
            Assert.Equal("NO_RESPONSE", result.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_ReturnsSuccess_WhenResponseIsWarning()
    {
        var path = CreateSyntheticFile();
        try
        {
            var client = new FakeDicomClient
            {
                OnSend = (request, _) =>
                {
                    var cstore = (DicomCStoreRequest)request;
                    cstore.OnResponseReceived?.Invoke(cstore, CreateResponse(0xB000));
                    return Task.CompletedTask;
                },
            };
            var scu = CreateScu(client);

            var result = await scu.SendAsync(
                new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1"),
                CancellationToken.None);

            Assert.True(result.Success);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ClassifyResponse_UsesStatusToString_WhenDescriptionEmpty()
    {
        var status = new DicomStatus("9999", DicomState.Failure, "");
        var scu = CreateScu();

        var result = scu.ClassifyResponse(status, false, "127.0.0.1", 11112);

        Assert.False(result.Success);
        Assert.False(result.Retryable);
        Assert.Equal("C_STORE_9999", result.ErrorCode);
        Assert.Equal(status.ToString(), result.ErrorMessage);
    }

    [Fact]
    public void ClassifyResponse_ReturnsRetryableFailure_ForRetryableStatus()
    {
        var scu = CreateScu();

        var result = scu.ClassifyResponse(DicomStatus.StorageStorageOutOfResources, false, "127.0.0.1", 11112);

        Assert.False(result.Success);
        Assert.True(result.Retryable);
        Assert.Equal("C_STORE_A700", result.ErrorCode);
    }

    [Fact]
    public void ClassifyResponse_ReturnsSuccess_ForSuccessStatus()
    {
        var scu = CreateScu();

        var result = scu.ClassifyResponse(DicomStatus.Success, false, "127.0.0.1", 11112);

        Assert.True(result.Success);
    }

    [Fact]
    public async Task SendAsync_ReturnsRetryableTimeout_WhenSendIsCancelledWithoutCallerCancellation()
    {
        var path = CreateSyntheticFile();
        try
        {
            var client = new FakeDicomClient { OnSend = (_, _) => throw new OperationCanceledException("timed out") };
            var scu = CreateScu(client);

            var result = await scu.SendAsync(
                new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.True(result.Retryable);
            Assert.Equal("DELIVERY_TIMEOUT", result.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_ReturnsAssociationAborted_WhenSendThrowsAssociationAborted()
    {
        var path = CreateSyntheticFile();
        try
        {
            var client = new FakeDicomClient
            {
                OnSend = (_, _) => throw new DicomAssociationAbortedException(
                    DicomAbortSource.ServiceUser,
                    DicomAbortReason.NotSpecified),
            };
            var scu = CreateScu(client);

            var result = await scu.SendAsync(
                new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.False(result.Retryable);
            Assert.Equal(DicomStatusMapper.AssociationAbortedErrorCode, result.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_ReturnsRetryableError_WhenSendThrows()
    {
        var path = CreateSyntheticFile();
        try
        {
            var client = new FakeDicomClient { OnSend = (_, _) => throw new InvalidOperationException("network down") };
            var scu = CreateScu(client);

            var result = await scu.SendAsync(
                new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1"),
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.True(result.Retryable);
            Assert.Equal("DELIVERY_ERROR", result.ErrorCode);
            Assert.Equal("network down", result.ErrorMessage);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_UsesTlsInitiator_WhenUseTlsAndInitiatorPresent()
    {
        var path = CreateSyntheticFile();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var initiator = new RecordingTlsInitiator();
        var factoryCalled = false;
        var scu = new DicomStoreScu(
            NullLoggerFactory.Instance,
            new DicomOptions { DeliveryRequestTimeoutSeconds = 5 },
            (_, _, _, _, _) =>
            {
                factoryCalled = true;
                return new FakeDicomClient();
            },
            initiator);
        try
        {
            var acceptTask = listener.AcceptTcpClientAsync();
            var sendTask = scu.SendAsync(
                new DicomStoreSendRequest("127.0.0.1", port, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1", UseTls: true),
                CancellationToken.None);
            using var accepted = await acceptTask.WaitAsync(TimeSpan.FromSeconds(10));

            var result = await sendTask.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(initiator.Invoked);
            Assert.False(factoryCalled);
            Assert.False(result.Success);
            Assert.True(result.Retryable);
            Assert.Equal("DELIVERY_ERROR", result.ErrorCode);
            Assert.Contains("fake tls invoked", result.ErrorMessage, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SendAsync_PassesUseTlsToClientFactory_WhenNoInitiator()
    {
        var path = CreateSyntheticFile();
        bool? observedUseTls = null;
        var scu = new DicomStoreScu(
            NullLoggerFactory.Instance,
            new DicomOptions { DeliveryRequestTimeoutSeconds = 5 },
            (_, _, useTls, _, _) =>
            {
                observedUseTls = useTls;
                return new FakeDicomClient();
            });
        try
        {
            await scu.SendAsync(
                new DicomStoreSendRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW", path, "2.25.1", UseTls: true),
                CancellationToken.None);

            Assert.True(observedUseTls);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static DicomStoreScu CreateScu()
        => new(NullLoggerFactory.Instance, new DicomOptions { DeliveryRequestTimeoutSeconds = 5 });

    private static DicomStoreScu CreateScu(IDicomClient client)
        => new(NullLoggerFactory.Instance, new DicomOptions { DeliveryRequestTimeoutSeconds = 5 }, (_, _, _, _, _) => client);

    private static DicomCStoreResponse CreateResponse(ushort statusCode)
    {
        var command = new DicomDataset();
        command.Add(DicomTag.CommandField, (ushort)DicomCommandField.CStoreResponse);
        command.Add(DicomTag.MessageIDBeingRespondedTo, (ushort)1);
        command.Add(DicomTag.Status, statusCode);
        command.Add(DicomTag.AffectedSOPInstanceUID, "2.25.1");
        command.Add(DicomTag.AffectedSOPClassUID, "1.2.840.10008.5.1.4.1.1.7");
        return new DicomCStoreResponse(command);
    }

    private static string CreateSyntheticFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-scu-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(null, path);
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
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-scu-sop-{Guid.NewGuid():N}.dcm");
        file.Save(path);
        return path;
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class RecordingTlsInitiator : ITlsInitiator
    {
        public bool Invoked { get; private set; }

        public Stream InitiateTls(Stream plainStream, string remoteAddress, int remotePort)
        {
            Invoked = true;
            throw new InvalidOperationException("fake tls invoked");
        }
    }

    private sealed class FakeDicomClient : IDicomClient
    {
        public Func<DicomRequest, CancellationToken, Task>? OnSend { get; set; }

        public string Host { get; set; } = "127.0.0.1";

        public int Port { get; set; } = 11112;

        public FellowOakDicom.Network.Tls.ITlsInitiator? TlsInitiator { get; set; }

        public string CallingAe { get; set; } = "TEST_SCU";

        public string CalledAe { get; set; } = "IMAGINGFLOW";

        public Microsoft.Extensions.Logging.ILogger Logger { get; set; } = NullLogger.Instance;

        public DicomServiceOptions ServiceOptions { get; set; } = new();

        public FellowOakDicom.Network.Client.DicomClientOptions ClientOptions { get; set; } = new();

        public List<DicomPresentationContext> AdditionalPresentationContexts { get; set; } = [];

        public List<DicomExtendedNegotiation> AdditionalExtendedNegotiations { get; set; } = [];

        public bool RequireSuccessfulUserIdentityNegotiation { get; set; }

        public DicomUserIdentityNegotiation? UserIdentityNegotiation { get; set; }

        public System.Text.Encoding FallbackEncoding { get; set; } = System.Text.Encoding.ASCII;

        public FellowOakDicom.Network.Client.DicomClientCStoreRequestHandler? OnCStoreRequest { get; set; }

        public FellowOakDicom.Network.Client.DicomClientNEventReportRequestHandler? OnNEventReportRequest { get; set; }

        public bool IsSendRequired => true;

#pragma warning disable CS0067
        public event EventHandler<FellowOakDicom.Network.Client.EventArguments.AssociationAcceptedEventArgs>? AssociationAccepted;

        public event EventHandler<FellowOakDicom.Network.Client.EventArguments.AssociationRejectedEventArgs>? AssociationRejected;

        public event EventHandler? AssociationReleased;

        public event EventHandler<FellowOakDicom.Network.Client.EventArguments.AssociationRequestTimedOutEventArgs>? AssociationRequestTimedOut;

#pragma warning disable CS0618
        public event EventHandler<FellowOakDicom.Network.Client.EventArguments.StateChangedEventArgs>? StateChanged;
#pragma warning restore CS0618
#pragma warning restore CS0067

        public event EventHandler<FellowOakDicom.Network.Client.EventArguments.RequestTimedOutEventArgs>? RequestTimedOut;

        public void NegotiateAsyncOps(int invoked = 0, int performed = 0)
        {
        }

        public void NegotiateUserIdentity(DicomUserIdentityNegotiation userIdentityNegotiation)
        {
        }

        public Task AddRequestAsync(DicomRequest dicomRequest)
        {
            LastRequest = dicomRequest;
            return Task.CompletedTask;
        }

        public Task AddRequestsAsync(IEnumerable<DicomRequest> dicomRequests) => Task.CompletedTask;

        public Task SendAsync(CancellationToken cancellationToken, DicomClientCancellationMode cancellationMode)
            => OnSend?.Invoke(LastRequest!, cancellationToken) ?? Task.CompletedTask;

        public DicomRequest? LastRequest { get; private set; }

        public void RaiseRequestTimedOut()
            => RequestTimedOut?.Invoke(this, new FellowOakDicom.Network.Client.EventArguments.RequestTimedOutEventArgs(LastRequest!, TimeSpan.FromSeconds(1)));
    }

    private sealed class FakeIngestionService : ICStoreIngestionService
    {
        public CStoreIngestionResult Result { get; set; } = CStoreIngestionResult.Succeeded(Guid.NewGuid(), 1);

        public CStoreIngestionRequest? LastRequest { get; private set; }

        public bool TempFileExistedAtIngestion { get; private set; }

        public long TempFileSizeAtIngestion { get; private set; }

        public int CallCount { get; private set; }

        public Task<CStoreIngestionResult> IngestAsync(CStoreIngestionRequest request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            TempFileExistedAtIngestion = File.Exists(request.TempFilePath);
            TempFileSizeAtIngestion = TempFileExistedAtIngestion ? new FileInfo(request.TempFilePath).Length : 0;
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

    private sealed class TestScpServer : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly GatewayCStoreScpServer _server;
        private readonly Task _listenTask;

        private TestScpServer(ServiceProvider provider, GatewayCStoreScpServer server, Task listenTask, int port)
        {
            _provider = provider;
            _server = server;
            _listenTask = listenTask;
            Port = port;
        }

        public int Port { get; }

        public static async Task<TestScpServer> StartAsync(ICStoreIngestionService ingestion)
        {
            DicomRuntime.EnsureInitialized();
            Exception? lastError = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var services = new ServiceCollection();
                services.AddFellowOakDicom().AddTranscoderManager<NativeTranscoderManager>();
                var provider = services.BuildServiceProvider();
                var scope = provider.CreateScope();
                var dependencies = scope.ServiceProvider.GetRequiredService<DicomServerDependencies>();
                var server = new GatewayCStoreScpServer(
                    dependencies,
                    ingestion,
                    new FakeSpoolStorage(),
                    new DicomOptions())
                {
                    ServiceScope = scope,
                };

                var port = GetFreePort();
                var listenTask = server.StartAsync(
                    "127.0.0.1",
                    port,
                    null,
                    null,
                    new DicomServiceOptions(),
                    null,
                    new DicomServerOptions { MaxClientsAllowed = 4 });

                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (!server.IsListening && !listenTask.IsCompleted && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(20);
                }

                if (server.IsListening)
                {
                    return new TestScpServer(provider, server, listenTask, port);
                }

                lastError = server.Exception ?? (listenTask.IsFaulted ? listenTask.Exception : null);
                server.Dispose();
                provider.Dispose();
                await Task.Delay(50);
            }

            throw new InvalidOperationException("The test DICOM SCP did not start listening.", lastError);
        }

        public async ValueTask DisposeAsync()
        {
            _server.Dispose();
            try
            {
                await _listenTask;
            }
            catch (Exception)
            {
                // The listener task is expected to end with an exception when the server is disposed.
            }

            _provider.Dispose();
        }
    }
}
