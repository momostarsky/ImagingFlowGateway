using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Dicom;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomEchoScuTests
{
    [Fact]
    public async Task SendAsync_Succeeds_WhenScpRespondsWithSuccess()
    {
        var client = new FakeDicomClient
        {
            OnSend = (request, _) =>
            {
                var echo = (DicomCEchoRequest)request;
                echo.OnResponseReceived?.Invoke(echo, new DicomCEchoResponse(echo, DicomStatus.Success));
                return Task.CompletedTask;
            },
        };

        var result = await CreateScu(client).SendAsync(
            new DicomEchoRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW"),
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.False(result.Retryable);
        Assert.Null(result.ErrorCode);
        Assert.Equal(DicomStatus.Success.Code, result.StatusCode);
    }

    [Fact]
    public async Task SendAsync_Succeeds_WhenScpRespondsWithWarning()
    {
        var client = new FakeDicomClient
        {
            OnSend = (request, _) =>
            {
                var echo = (DicomCEchoRequest)request;
                echo.OnResponseReceived?.Invoke(echo, new DicomCEchoResponse(echo, DicomStatus.Warning));
                return Task.CompletedTask;
            },
        };

        var result = await CreateScu(client).SendAsync(
            new DicomEchoRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW"),
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(DicomStatus.Warning.Code, result.StatusCode);
    }

    [Fact]
    public async Task SendAsync_ReturnsNonRetryableFailure_WhenScpRespondsWithFailureStatus()
    {
        var client = new FakeDicomClient
        {
            OnSend = (request, _) =>
            {
                var echo = (DicomCEchoRequest)request;
                echo.OnResponseReceived?.Invoke(echo, new DicomCEchoResponse(echo, DicomStatus.ProcessingFailure));
                return Task.CompletedTask;
            },
        };

        var result = await CreateScu(client).SendAsync(
            new DicomEchoRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.Retryable);
        Assert.Equal("C_ECHO_0110", result.ErrorCode);
        Assert.Equal(DicomStatus.ProcessingFailure.Code, result.StatusCode);
    }

    [Fact]
    public async Task SendAsync_ReturnsRetryableTimeout_WhenRequestTimesOut()
    {
        var client = new FakeDicomClient();
        client.OnSend = (_, _) =>
        {
            client.RaiseRequestTimedOut();
            return Task.CompletedTask;
        };

        var result = await CreateScu(client).SendAsync(
            new DicomEchoRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.True(result.Retryable);
        Assert.Equal("ECHO_TIMEOUT", result.ErrorCode);
    }

    [Fact]
    public async Task SendAsync_ReturnsRetryableTimeout_WhenAssociationRequestTimesOut()
    {
        var client = new FakeDicomClient
        {
            OnSend = (_, _) => throw new DicomAssociationRequestTimedOutException(5000, 3),
        };

        var result = await CreateScu(client).SendAsync(
            new DicomEchoRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.True(result.Retryable);
        Assert.Equal("ECHO_TIMEOUT", result.ErrorCode);
    }

    [Fact]
    public async Task SendAsync_ReturnsRetryableNoResponse_WhenNoResponseReceived()
    {
        var client = new FakeDicomClient();

        var result = await CreateScu(client).SendAsync(
            new DicomEchoRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.True(result.Retryable);
        Assert.Equal("NO_RESPONSE", result.ErrorCode);
    }

    [Fact]
    public async Task SendAsync_ReturnsNonRetryableFailure_WhenAssociationRejected()
    {
        var client = new FakeDicomClient
        {
            OnSend = (_, _) => throw new DicomAssociationRejectedException(
                DicomRejectResult.Permanent,
                DicomRejectSource.ServiceUser,
                DicomRejectReason.CalledAENotRecognized),
        };

        var result = await CreateScu(client).SendAsync(
            new DicomEchoRequest("127.0.0.1", 11112, "TEST_SCU", "WRONG_AE"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.Retryable);
        Assert.Equal("ASSOCIATION_REJECTED", result.ErrorCode);
    }

    [Fact]
    public async Task SendAsync_ReturnsRetryableError_WhenSendThrows()
    {
        var client = new FakeDicomClient { OnSend = (_, _) => throw new InvalidOperationException("network down") };

        var result = await CreateScu(client).SendAsync(
            new DicomEchoRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.True(result.Retryable);
        Assert.Equal("ECHO_ERROR", result.ErrorCode);
        Assert.Equal("network down", result.ErrorMessage);
    }

    [Fact]
    public async Task SendAsync_ReturnsRetryableTimeout_WhenSendIsCancelledWithoutCallerCancellation()
    {
        var client = new FakeDicomClient { OnSend = (_, _) => throw new OperationCanceledException("timed out") };

        var result = await CreateScu(client).SendAsync(
            new DicomEchoRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.True(result.Retryable);
        Assert.Equal("ECHO_TIMEOUT", result.ErrorCode);
    }

    [Fact]
    public async Task SendAsync_Throws_WhenCallerCancels()
    {
        var client = new FakeDicomClient { OnSend = (_, _) => throw new OperationCanceledException("cancelled") };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateScu(client).SendAsync(
            new DicomEchoRequest("127.0.0.1", 11112, "TEST_SCU", "IMAGINGFLOW"),
            cts.Token));
    }

    [Theory]
    [InlineData("", 11112, "TEST_SCU", "IMAGINGFLOW")]
    [InlineData("127.0.0.1", 0, "TEST_SCU", "IMAGINGFLOW")]
    [InlineData("127.0.0.1", 70000, "TEST_SCU", "IMAGINGFLOW")]
    [InlineData("127.0.0.1", 11112, "", "IMAGINGFLOW")]
    [InlineData("127.0.0.1", 11112, "TEST_SCU", " ")]
    public async Task SendAsync_ReturnsInvalidRequest_ForMissingFields(
        string host,
        int port,
        string callingAe,
        string calledAe)
    {
        var result = await CreateScu(new FakeDicomClient()).SendAsync(
            new DicomEchoRequest(host, port, callingAe, calledAe),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.Retryable);
        Assert.Equal("INVALID_REQUEST", result.ErrorCode);
    }

    [Fact]
    public async Task SendAsync_ThrowsForNullRequest()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => CreateScu(new FakeDicomClient()).SendAsync(null!, CancellationToken.None));
    }

    [Fact]
    public async Task SendAsync_ConfiguresAssociationParametersAndTimeout()
    {
        var client = new FakeDicomClient
        {
            OnSend = (request, _) =>
            {
                var echo = (DicomCEchoRequest)request;
                echo.OnResponseReceived?.Invoke(echo, new DicomCEchoResponse(echo, DicomStatus.Success));
                return Task.CompletedTask;
            },
        };
        var scu = new DicomEchoScu(
            NullLoggerFactory.Instance,
            new DicomOptions { DeliveryRequestTimeoutSeconds = 7 },
            (_, _, _, _, _) => client);

        await scu.SendAsync(
            new DicomEchoRequest("pacs.example.test", 104, "CALLING_AE", "CALLED_AE"),
            CancellationToken.None);

        Assert.Equal(7000, client.ClientOptions.ConnectionTimeoutInMs);
        Assert.Equal(7000, client.ClientOptions.AssociationRequestTimeoutInMs);
        Assert.Equal(7000, client.ClientOptions.AssociationReleaseTimeoutInMs);
        Assert.Equal(TimeSpan.FromSeconds(7), client.ServiceOptions.RequestTimeout);
        var echo = Assert.IsType<DicomCEchoRequest>(client.LastRequest);
        Assert.Equal(DicomCommandField.CEchoRequest, echo.Type);
        Assert.Equal(DicomUID.Verification, echo.SOPClassUID);
    }

    [Fact]
    public async Task SendAsync_PassesHostPortAndAeTitlesToClientFactory()
    {
        string? capturedHost = null;
        int capturedPort = 0;
        string? capturedCallingAe = null;
        string? capturedCalledAe = null;
        var client = new FakeDicomClient
        {
            OnSend = (request, _) =>
            {
                var echo = (DicomCEchoRequest)request;
                echo.OnResponseReceived?.Invoke(echo, new DicomCEchoResponse(echo, DicomStatus.Success));
                return Task.CompletedTask;
            },
        };
        var scu = new DicomEchoScu(
            NullLoggerFactory.Instance,
            new DicomOptions { DeliveryRequestTimeoutSeconds = 5 },
            (host, port, _, callingAe, calledAe) =>
            {
                capturedHost = host;
                capturedPort = port;
                capturedCallingAe = callingAe;
                capturedCalledAe = calledAe;
                return client;
            });

        await scu.SendAsync(
            new DicomEchoRequest("pacs.example.test", 104, "CALLING_AE", "CALLED_AE"),
            CancellationToken.None);

        Assert.Equal("pacs.example.test", capturedHost);
        Assert.Equal(104, capturedPort);
        Assert.Equal("CALLING_AE", capturedCallingAe);
        Assert.Equal("CALLED_AE", capturedCalledAe);
    }

    [Fact]
    public void ClassifyResponse_UsesStatusToString_WhenDescriptionEmpty()
    {
        var status = new DicomStatus("9999", DicomState.Failure, "");

        var result = CreateScu(new FakeDicomClient()).ClassifyResponse(status, false, "127.0.0.1", 11112);

        Assert.False(result.Success);
        Assert.False(result.Retryable);
        Assert.Equal("C_ECHO_9999", result.ErrorCode);
        Assert.Equal(status.ToString(), result.ErrorMessage);
        Assert.Equal(status.Code, result.StatusCode);
    }

    [Fact]
    public void ClassifyResponse_ReturnsSuccess_ForSuccessStatus()
    {
        var result = CreateScu(new FakeDicomClient()).ClassifyResponse(DicomStatus.Success, false, "127.0.0.1", 11112);

        Assert.True(result.Success);
        Assert.Equal(DicomStatus.Success.Code, result.StatusCode);
    }

    [Fact]
    public void ClassifyResponse_ReturnsTimeout_WhenTimedOut()
    {
        var result = CreateScu(new FakeDicomClient()).ClassifyResponse(DicomStatus.Success, true, "127.0.0.1", 11112);

        Assert.False(result.Success);
        Assert.True(result.Retryable);
        Assert.Equal("ECHO_TIMEOUT", result.ErrorCode);
    }

    [Fact]
    public void ClassifyResponse_ReturnsNoResponse_WhenStatusNull()
    {
        var result = CreateScu(new FakeDicomClient()).ClassifyResponse(null, false, "127.0.0.1", 11112);

        Assert.False(result.Success);
        Assert.True(result.Retryable);
        Assert.Equal("NO_RESPONSE", result.ErrorCode);
    }

    [Fact]
    public void Constructor_ThrowsForNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => new DicomEchoScu(null!, new DicomOptions()));
        Assert.Throws<ArgumentNullException>(() => new DicomEchoScu(NullLoggerFactory.Instance, null!));
    }

    [Fact]
    public async Task SendAsync_UsesDefaultClientFactory_WhenNoFactoryProvided()
    {
        var scu = new DicomEchoScu(NullLoggerFactory.Instance, new DicomOptions { DeliveryRequestTimeoutSeconds = 5 });

        var result = await scu.SendAsync(
            new DicomEchoRequest("", 11112, "TEST_SCU", "IMAGINGFLOW"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("INVALID_REQUEST", result.ErrorCode);
    }

    private static DicomEchoScu CreateScu(IDicomClient client)
        => new(NullLoggerFactory.Instance, new DicomOptions { DeliveryRequestTimeoutSeconds = 5 }, (_, _, _, _, _) => client);

    private sealed class FakeDicomClient : IDicomClient
    {
        public Func<DicomRequest, CancellationToken, Task>? OnSend { get; set; }

        public string Host { get; set; } = "127.0.0.1";

        public int Port { get; set; } = 11112;

        public FellowOakDicom.Network.Tls.ITlsInitiator? TlsInitiator { get; set; }

        public string CallingAe { get; set; } = "TEST_SCU";

        public string CalledAe { get; set; } = "IMAGINGFLOW";

        public ILogger Logger { get; set; } = NullLogger.Instance;

        public DicomServiceOptions ServiceOptions { get; set; } = new();

        public DicomClientOptions ClientOptions { get; set; } = new();

        public List<DicomPresentationContext> AdditionalPresentationContexts { get; set; } = [];

        public List<DicomExtendedNegotiation> AdditionalExtendedNegotiations { get; set; } = [];

        public bool RequireSuccessfulUserIdentityNegotiation { get; set; }

        public DicomUserIdentityNegotiation? UserIdentityNegotiation { get; set; }

        public System.Text.Encoding FallbackEncoding { get; set; } = System.Text.Encoding.ASCII;

        public DicomClientCStoreRequestHandler? OnCStoreRequest { get; set; }

        public DicomClientNEventReportRequestHandler? OnNEventReportRequest { get; set; }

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
}
