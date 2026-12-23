using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Delivery;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.UnitTests.Delivery;

public sealed class TransferDeliveryProcessorTests
{
    private static readonly TransferDeliveryOptions DefaultOptions = new()
    {
        MaxAttempts = 5,
        RequestTimeout = TimeSpan.FromSeconds(30),
        BaseRetryDelay = TimeSpan.FromSeconds(5),
        MaxRetryDelay = TimeSpan.FromMinutes(5),
    };

    [Fact]
    public void Constructor_Throws_ForNullDependencies()
    {
        var store = new FakeJobStore();
        var scu = new FakeScu();
        var spool = new FakeSpool();

        Assert.Throws<ArgumentNullException>(() => new TransferDeliveryProcessor(null!, scu, spool, DefaultOptions));
        Assert.Throws<ArgumentNullException>(() => new TransferDeliveryProcessor(store, null!, spool, DefaultOptions));
        Assert.Throws<ArgumentNullException>(() => new TransferDeliveryProcessor(store, scu, null!, DefaultOptions));
        Assert.Throws<ArgumentNullException>(() => new TransferDeliveryProcessor(store, scu, spool, null!));
    }

    [Fact]
    public async Task ProcessNextAsync_ReturnsFalse_WhenNoJobClaimed()
    {
        var processor = new TransferDeliveryProcessor(new FakeJobStore { Claim = null }, new FakeScu(), new FakeSpool(), DefaultOptions);

        var processed = await processor.ProcessNextAsync(CancellationToken.None);

        Assert.False(processed);
    }

    [Fact]
    public async Task ProcessNextAsync_Fails_WhenNodeMissing()
    {
        var store = new FakeJobStore { Node = null };
        var processor = new TransferDeliveryProcessor(store, new FakeScu(), new FakeSpool(), DefaultOptions);

        var processed = await processor.ProcessNextAsync(CancellationToken.None);

        Assert.True(processed);
        Assert.Equal(TransferJobStatus.Failed, store.Completion!.Status);
        Assert.Equal("DESTINATION_UNAVAILABLE", store.Completion.ErrorCode);
    }

    [Fact]
    public async Task ProcessNextAsync_Delivers_WithUseTlsFromNode()
    {
        var tempFile = CreateTempFile();
        try
        {
            var store = new FakeJobStore { Node = Node() with { UseTls = true } };
            var scu = new FakeScu { Result = DicomStoreSendResult.Succeeded() };
            var spool = new FakeSpool { ResolvedPath = tempFile };
            var processor = new TransferDeliveryProcessor(store, scu, spool, DefaultOptions);

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.True(scu.LastRequest!.UseTls);
            Assert.Equal(TransferJobStatus.Delivered, store.Completion!.Status);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_Fails_WhenNodeDisabled()
    {
        var store = new FakeJobStore { Node = Node() with { Enabled = false } };
        var processor = new TransferDeliveryProcessor(store, new FakeScu(), new FakeSpool(), DefaultOptions);

        await processor.ProcessNextAsync(CancellationToken.None);

        Assert.Equal(TransferJobStatus.Failed, store.Completion!.Status);
        Assert.Equal("DESTINATION_UNAVAILABLE", store.Completion.ErrorCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ProcessNextAsync_Fails_WhenNodeHostBlank(string? host)
    {
        var store = new FakeJobStore { Node = Node() with { Host = host } };
        var processor = new TransferDeliveryProcessor(store, new FakeScu(), new FakeSpool(), DefaultOptions);

        await processor.ProcessNextAsync(CancellationToken.None);

        Assert.Equal("DESTINATION_UNAVAILABLE", store.Completion!.ErrorCode);
    }

    [Fact]
    public async Task ProcessNextAsync_Fails_WhenNodePortInvalid()
    {
        var store = new FakeJobStore { Node = Node() with { Port = 0 } };
        var processor = new TransferDeliveryProcessor(store, new FakeScu(), new FakeSpool(), DefaultOptions);

        await processor.ProcessNextAsync(CancellationToken.None);

        Assert.Equal("DESTINATION_UNAVAILABLE", store.Completion!.ErrorCode);
    }

    [Fact]
    public async Task ProcessNextAsync_Fails_WhenObjectMissing()
    {
        var store = new FakeJobStore { Object = null };
        var processor = new TransferDeliveryProcessor(store, new FakeScu(), new FakeSpool(), DefaultOptions);

        await processor.ProcessNextAsync(CancellationToken.None);

        Assert.Equal(TransferJobStatus.Failed, store.Completion!.Status);
        Assert.Equal("OBJECT_NOT_FOUND", store.Completion.ErrorCode);
    }

    [Fact]
    public async Task ProcessNextAsync_Fails_WhenObjectPathInvalid()
    {
        var store = new FakeJobStore();
        var spool = new FakeSpool { ResolveException = new ArgumentException("bad path") };
        var processor = new TransferDeliveryProcessor(store, new FakeScu(), spool, DefaultOptions);

        await processor.ProcessNextAsync(CancellationToken.None);

        Assert.Equal(TransferJobStatus.Failed, store.Completion!.Status);
        Assert.Equal("INVALID_OBJECT_PATH", store.Completion.ErrorCode);
    }

    [Fact]
    public async Task ProcessNextAsync_Fails_WhenObjectFileMissing()
    {
        var store = new FakeJobStore();
        var spool = new FakeSpool { ResolvedPath = "/tmp/does-not-exist-imagingflow-test.dcm" };
        var processor = new TransferDeliveryProcessor(store, new FakeScu(), spool, DefaultOptions);

        await processor.ProcessNextAsync(CancellationToken.None);

        Assert.Equal(TransferJobStatus.Failed, store.Completion!.Status);
        Assert.Equal("OBJECT_FILE_MISSING", store.Completion.ErrorCode);
    }

    [Fact]
    public async Task ProcessNextAsync_Delivers_WhenScuSucceeds()
    {
        var tempFile = CreateTempFile();
        try
        {
            var store = new FakeJobStore();
            var scu = new FakeScu { Result = DicomStoreSendResult.Succeeded() };
            var spool = new FakeSpool { ResolvedPath = tempFile };
            var processor = new TransferDeliveryProcessor(store, scu, spool, DefaultOptions);

            var processed = await processor.ProcessNextAsync(CancellationToken.None);

            Assert.True(processed);
            Assert.Equal(TransferJobStatus.Delivered, store.Completion!.Status);
            Assert.Equal(TransferAttemptResult.Success, store.Completion.Result);
            Assert.Null(store.Completion.NextRetryAt);
            Assert.Equal("127.0.0.1", scu.LastRequest!.Host);
            Assert.Equal(11112, scu.LastRequest.Port);
            Assert.Equal("DEST", scu.LastRequest.CalledAe);
            Assert.Equal("1.2.3.4", scu.LastRequest.SopInstanceUid);
            Assert.False(scu.LastRequest.UseTls);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_SchedulesRetry_WhenRetryableFailureBelowMaxAttempts()
    {
        var tempFile = CreateTempFile();
        try
        {
            var store = new FakeJobStore { Claim = Claim(attempts: 0) };
            var scu = new FakeScu { Result = DicomStoreSendResult.Failed(true, "DELIVERY_TIMEOUT", "timed out") };
            var processor = new TransferDeliveryProcessor(store, scu, new FakeSpool { ResolvedPath = tempFile }, DefaultOptions);
            var before = DateTimeOffset.UtcNow;

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.Equal(TransferJobStatus.RetryWait, store.Completion!.Status);
            Assert.Equal(TransferAttemptResult.Failure, store.Completion.Result);
            Assert.Equal("DELIVERY_TIMEOUT", store.Completion.ErrorCode);
            Assert.NotNull(store.Completion.NextRetryAt);
            Assert.InRange(store.Completion.NextRetryAt!.Value, before.AddSeconds(4), DateTimeOffset.UtcNow.AddSeconds(6));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_MovesToDeadLetter_WhenRetryableFailureReachesMaxAttempts()
    {
        var tempFile = CreateTempFile();
        try
        {
            var store = new FakeJobStore { Claim = Claim(attempts: 4) };
            var scu = new FakeScu { Result = DicomStoreSendResult.Failed(true, "DELIVERY_TIMEOUT", "timed out") };
            var processor = new TransferDeliveryProcessor(store, scu, new FakeSpool { ResolvedPath = tempFile }, DefaultOptions);

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.Equal(TransferJobStatus.DeadLetter, store.Completion!.Status);
            Assert.Equal(TransferAttemptResult.Failure, store.Completion.Result);
            Assert.Equal("DELIVERY_TIMEOUT", store.Completion.ErrorCode);
            Assert.Null(store.Completion.NextRetryAt);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_SchedulesRetry_WhenBelowMaxAttemptsBoundary()
    {
        var tempFile = CreateTempFile();
        try
        {
            var store = new FakeJobStore { Claim = Claim(attempts: 3) };
            var scu = new FakeScu { Result = DicomStoreSendResult.Failed(true, "DELIVERY_TIMEOUT", "timed out") };
            var processor = new TransferDeliveryProcessor(
                store,
                scu,
                new FakeSpool { ResolvedPath = tempFile },
                DefaultOptions,
                retryPolicy: new RetryPolicy(DefaultOptions, () => 0.5));

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.Equal(TransferJobStatus.RetryWait, store.Completion!.Status);
            Assert.Equal(TransferAttemptResult.Failure, store.Completion.Result);
            Assert.NotNull(store.Completion.NextRetryAt);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_Fails_WhenPermanentCStoreStatusFailure()
    {
        var tempFile = CreateTempFile();
        try
        {
            var store = new FakeJobStore();
            var scu = new FakeScu { Result = DicomStoreSendResult.Failed(false, "C_STORE_C000", "store failed") };
            var processor = new TransferDeliveryProcessor(store, scu, new FakeSpool { ResolvedPath = tempFile }, DefaultOptions);

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.Equal(TransferJobStatus.Failed, store.Completion!.Status);
            Assert.Equal("C_STORE_C000", store.Completion.ErrorCode);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_Retries_WhenRetryableCStoreStatusCode()
    {
        var tempFile = CreateTempFile();
        try
        {
            var store = new FakeJobStore();
            var scu = new FakeScu { Result = DicomStoreSendResult.Failed(true, "C_STORE_A701", "out of resources") };
            var processor = new TransferDeliveryProcessor(store, scu, new FakeSpool { ResolvedPath = tempFile }, DefaultOptions);

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.Equal(TransferJobStatus.RetryWait, store.Completion!.Status);
            Assert.Equal("C_STORE_A701", store.Completion.ErrorCode);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_RecordsUnknownAndSchedulesRetry_WhenOutcomeUnknown()
    {
        var tempFile = CreateTempFile();
        try
        {
            var claim = Claim(attempts: 0);
            var store = new FakeJobStore { Claim = claim };
            var scu = new FakeScu { Result = DicomStoreSendResult.Failed(false, "ASSOCIATION_ABORTED", "aborted") };
            var transitions = new FakeTransitionService();
            var processor = new TransferDeliveryProcessor(
                store,
                scu,
                new FakeSpool { ResolvedPath = tempFile },
                DefaultOptions,
                retryPolicy: new RetryPolicy(DefaultOptions, () => 0.5),
                transitionService: transitions);

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.Equal(TransferJobStatus.Unknown, store.Completion!.Status);
            Assert.Equal(TransferAttemptResult.Unknown, store.Completion.Result);
            Assert.Equal("ASSOCIATION_ABORTED", store.Completion.ErrorCode);
            Assert.Null(store.Completion.NextRetryAt);

            var transition = Assert.Single(transitions.Requests);
            Assert.Equal(claim.JobId, transition.JobId);
            Assert.Equal(TransferJobStatus.RetryWait, transition.TargetStatus);
            Assert.Equal(TransferJobTransitionReasons.UnknownRetry, transition.ReasonCode);
            Assert.Equal("WORKER", transition.Actor);
            Assert.Equal("ASSOCIATION_ABORTED", transition.ErrorCode);
            Assert.NotNull(transition.NextRetryAt);
            Assert.Null(transition.Attempt);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_MarksUnknownAsFailed_WhenUnknownOutcomeAtMaxAttempts()
    {
        var tempFile = CreateTempFile();
        try
        {
            var claim = Claim(attempts: 4);
            var store = new FakeJobStore { Claim = claim };
            var scu = new FakeScu { Result = DicomStoreSendResult.Failed(false, "DELIVERY_UNKNOWN", "uncertain") };
            var transitions = new FakeTransitionService();
            var processor = new TransferDeliveryProcessor(
                store,
                scu,
                new FakeSpool { ResolvedPath = tempFile },
                DefaultOptions,
                transitionService: transitions);

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.Equal(TransferJobStatus.Unknown, store.Completion!.Status);
            Assert.Equal(TransferAttemptResult.Unknown, store.Completion.Result);

            var transition = Assert.Single(transitions.Requests);
            Assert.Equal(TransferJobStatus.Failed, transition.TargetStatus);
            Assert.Equal(TransferJobTransitionReasons.MaxAttemptsExceeded, transition.ReasonCode);
            Assert.Null(transition.NextRetryAt);
            Assert.Null(transition.Attempt);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_RetriesUnknownDirectly_WhenTransitionServiceMissing()
    {
        var tempFile = CreateTempFile();
        try
        {
            var store = new FakeJobStore();
            var scu = new FakeScu { Result = DicomStoreSendResult.Failed(false, "DELIVERY_UNKNOWN", "uncertain") };
            var processor = new TransferDeliveryProcessor(
                store,
                scu,
                new FakeSpool { ResolvedPath = tempFile },
                DefaultOptions,
                retryPolicy: new RetryPolicy(DefaultOptions, () => 0.5));

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.Equal(TransferJobStatus.RetryWait, store.Completion!.Status);
            Assert.Equal(TransferAttemptResult.Unknown, store.Completion.Result);
            Assert.Equal("DELIVERY_UNKNOWN", store.Completion.ErrorCode);
            Assert.NotNull(store.Completion.NextRetryAt);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_TreatsMissingErrorCodeAsUnknown()
    {
        var tempFile = CreateTempFile();
        try
        {
            var store = new FakeJobStore();
            var scu = new FakeScu { Result = DicomStoreSendResult.Failed(false, string.Empty, "no code") };
            var processor = new TransferDeliveryProcessor(store, scu, new FakeSpool { ResolvedPath = tempFile }, DefaultOptions);

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.Equal(TransferJobStatus.RetryWait, store.Completion!.Status);
            Assert.Equal(TransferAttemptResult.Unknown, store.Completion.Result);
            Assert.Equal("DELIVERY_FAILED", store.Completion.ErrorCode);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_LogsSopInstanceUid_WhenOutcomeUnknown()
    {
        var tempFile = CreateTempFile();
        try
        {
            var store = new FakeJobStore();
            var scu = new FakeScu { Result = DicomStoreSendResult.Failed(false, "DELIVERY_UNKNOWN", "uncertain") };
            var logger = new CapturingLogger<TransferDeliveryProcessor>();
            var processor = new TransferDeliveryProcessor(
                store,
                scu,
                new FakeSpool { ResolvedPath = tempFile },
                DefaultOptions,
                logger: logger);

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.Contains(logger.Messages, message => message.Contains("1.2.3.4", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_Fails_WhenNonRetryableFailure()
    {
        var tempFile = CreateTempFile();
        try
        {
            var store = new FakeJobStore();
            var scu = new FakeScu { Result = DicomStoreSendResult.Failed(false, "ASSOCIATION_REJECTED", "rejected") };
            var processor = new TransferDeliveryProcessor(store, scu, new FakeSpool { ResolvedPath = tempFile }, DefaultOptions);

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.Equal(TransferJobStatus.Failed, store.Completion!.Status);
            Assert.Equal("ASSOCIATION_REJECTED", store.Completion.ErrorCode);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_TreatsScuTimeoutAsRetryable()
    {
        var tempFile = CreateTempFile();
        try
        {
            var store = new FakeJobStore();
            var scu = new FakeScu { Exception = new OperationCanceledException("timeout") };
            var processor = new TransferDeliveryProcessor(store, scu, new FakeSpool { ResolvedPath = tempFile }, DefaultOptions);

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.Equal(TransferJobStatus.RetryWait, store.Completion!.Status);
            Assert.Equal("DELIVERY_TIMEOUT", store.Completion.ErrorCode);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_TreatsScuExceptionAsRetryable()
    {
        var tempFile = CreateTempFile();
        try
        {
            var store = new FakeJobStore();
            var scu = new FakeScu { Exception = new InvalidOperationException("network down") };
            var processor = new TransferDeliveryProcessor(store, scu, new FakeSpool { ResolvedPath = tempFile }, DefaultOptions);

            await processor.ProcessNextAsync(CancellationToken.None);

            Assert.Equal(TransferJobStatus.RetryWait, store.Completion!.Status);
            Assert.Equal("DELIVERY_ERROR", store.Completion.ErrorCode);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_PropagatesCancellation_WhenOuterTokenCancelled()
    {
        var tempFile = CreateTempFile();
        try
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var store = new FakeJobStore();
            var scu = new FakeScu { Exception = new OperationCanceledException(cts.Token) };
            var processor = new TransferDeliveryProcessor(store, scu, new FakeSpool { ResolvedPath = tempFile }, DefaultOptions);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processor.ProcessNextAsync(cts.Token));
            Assert.Null(store.Completion);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(4, 40)]
    [InlineData(5, 80)]
    [InlineData(6, 160)]
    [InlineData(7, 300)]
    [InlineData(20, 300)]
    public void ComputeRetryDelay_UsesExponentialBackoffCappedAtMax(int attempts, int expectedSeconds)
    {
        var processor = new TransferDeliveryProcessor(
            new FakeJobStore(),
            new FakeScu(),
            new FakeSpool(),
            DefaultOptions,
            retryPolicy: new RetryPolicy(DefaultOptions, () => 0.5));

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), processor.ComputeRetryDelay(attempts));
    }

    private static string CreateTempFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"imagingflow-delivery-{Guid.NewGuid():N}.dcm");
        File.WriteAllBytes(path, [1, 2, 3]);
        return path;
    }

    private static DicomNodeData Node() => new(Guid.NewGuid(), "Destination", "DEST", "127.0.0.1", 11112, true);

    private static TransferJobClaim Claim(int attempts) => new(
        Guid.NewGuid(),
        Guid.NewGuid(),
        Guid.NewGuid(),
        attempts,
        "1.2.3.4",
        "spool/objects/ab/cd/x.dcm",
        "ABCDEF",
        1024);

    private sealed class FakeJobStore : ITransferJobStore
    {
        public TransferJobClaim? Claim { get; init; } = Claim(0);

        public DicomNodeData? Node { get; init; } = Node();

        public DicomObjectData? Object { get; init; } = new(Guid.NewGuid(), "1.2.3.4", "spool/objects/ab/cd/x.dcm", "ABCDEF", 1024);

        public TransferJobCompletion? Completion { get; private set; }

        public Task<TransferJobClaim?> ClaimNextAsync(DateTimeOffset now, CancellationToken cancellationToken)
            => Task.FromResult(Claim);

        public Task CompleteAsync(Guid jobId, TransferJobCompletion completion, CancellationToken cancellationToken)
        {
            Completion = completion;
            return Task.CompletedTask;
        }

        public Task<DicomNodeData?> GetNodeAsync(Guid nodeId, CancellationToken cancellationToken)
            => Task.FromResult(Node);

        public Task<DicomObjectData?> GetObjectAsync(Guid objectId, CancellationToken cancellationToken)
            => Task.FromResult(Object);
    }

    private sealed class FakeScu : IDicomStoreScu
    {
        public DicomStoreSendResult Result { get; init; } = DicomStoreSendResult.Succeeded();

        public Exception? Exception { get; init; }

        public DicomStoreSendRequest? LastRequest { get; private set; }

        public Task<DicomStoreSendResult> SendAsync(DicomStoreSendRequest request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            if (Exception is not null)
            {
                throw Exception;
            }

            return Task.FromResult(Result);
        }
    }

    private sealed class FakeSpool : ISpoolStorage
    {
        public string ResolvedPath { get; init; } = "/tmp/imagingflow-test.dcm";

        public Exception? ResolveException { get; init; }

        public Task<SpoolWriteResult> WriteAsync(string sourcePath, Guid objectId, string sopInstanceUid, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task QuarantineAsync(string sourcePath, string reason, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public string ResolvePath(string relativePath)
        {
            if (ResolveException is not null)
            {
                throw ResolveException;
            }

            return ResolvedPath;
        }
    }

    private sealed class FakeTransitionService : ITransferJobTransitionService
    {
        public List<TransferJobTransitionRequest> Requests { get; } = [];

        public Task<TransferJobTransitionResult> TransitionAsync(
            TransferJobTransitionRequest request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new TransferJobTransitionResult(
                TransferJobTransitionOutcome.Success,
                request.JobId,
                TransferJobStatus.Unknown,
                request.TargetStatus,
                request.ReasonCode,
                null,
                null));
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
