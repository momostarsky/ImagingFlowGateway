using FellowOakDicom;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Dicom;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomStructuredLoggingTests
{
    [Fact]
    public async Task Scp_LogsCorrelationIdAcrossEchoAndStore_AndRedactsPhi()
    {
        var logger = new RecordingLogger();
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Succeeded(Guid.NewGuid(), 2),
        };
        var scp = CreateScp(logger, ingestion);
        var path = CreateSyntheticFile();
        try
        {
            await scp.OnCEchoRequestAsync(new DicomCEchoRequest());
            var response = await scp.OnCStoreRequestAsync(new DicomCStoreRequest(DicomFile.Open(path)));

            Assert.Equal(DicomState.Success, response.Status.State);
            Assert.Equal(2, logger.Entries.Count);

            var correlationIds = logger.Entries
                .Select(entry => entry.GetField("CorrelationId"))
                .ToArray();
            Assert.All(correlationIds, id => Assert.False(string.IsNullOrWhiteSpace(id)));
            Assert.Single(correlationIds.Distinct(StringComparer.Ordinal));

            var storeEntry = logger.Entries.Single(entry => entry.Message.Contains("C-STORE accepted", StringComparison.Ordinal));
            Assert.Equal(SyntheticDicomFixtureGenerator.CreateUids(SyntheticDicomFixtureGenerator.DefaultFixtureKey).Instance, storeEntry.GetField("SopInstanceUid"));
            Assert.Equal(new FileInfo(path).Length, Convert.ToInt64(storeEntry.GetField("SizeBytes"), System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal("2", storeEntry.GetField("JobCount"));

            foreach (var entry in logger.Entries)
            {
                Assert.DoesNotContain(SyntheticDicomFixtureGenerator.SyntheticPatientName, entry.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(SyntheticDicomFixtureGenerator.SyntheticPatientId, entry.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(SyntheticDicomFixtureGenerator.SyntheticAccessionNumber, entry.Message, StringComparison.Ordinal);
                foreach (var value in entry.Fields.Values)
                {
                    var text = value?.ToString();
                    Assert.DoesNotContain(SyntheticDicomFixtureGenerator.SyntheticPatientName, text, StringComparison.Ordinal);
                    Assert.DoesNotContain(SyntheticDicomFixtureGenerator.SyntheticPatientId, text, StringComparison.Ordinal);
                    Assert.DoesNotContain(SyntheticDicomFixtureGenerator.SyntheticAccessionNumber, text, StringComparison.Ordinal);
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Scp_LogsErrorCodeAndFailureKind_WhenIngestionFails()
    {
        var logger = new RecordingLogger();
        var ingestion = new FakeIngestionService
        {
            Result = CStoreIngestionResult.Failed(CStoreFailureKind.Routing, "NO_ROUTE", "No routing rule matched."),
        };
        var scp = CreateScp(logger, ingestion);
        var path = CreateSyntheticFile();
        try
        {
            var response = await scp.OnCStoreRequestAsync(new DicomCStoreRequest(DicomFile.Open(path)));

            Assert.NotEqual(DicomState.Success, response.Status.State);
            var entry = Assert.Single(
                logger.Entries,
                item => item.Message.Contains("C-STORE rejected", StringComparison.Ordinal));
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Equal("NO_ROUTE", entry.GetField("ErrorCode"));
            Assert.Equal("Routing", entry.GetField("FailureKind"));
            Assert.False(string.IsNullOrWhiteSpace(entry.GetField("CorrelationId")));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Scp_LogsCorrelationIdAndCallingAe_WhenAssociationRejected()
    {
        var logger = new RecordingLogger();
        var scp = CreateScp(logger, new FakeIngestionService());
        var association = new DicomAssociation("TEST_SCU", "OTHER_AE");
        association.PresentationContexts.Add(
            DicomUID.SecondaryCaptureImageStorage,
            [DicomTransferSyntax.ExplicitVRLittleEndian]);

        await scp.OnReceiveAssociationRequestAsync(association);

        var entry = Assert.Single(logger.Entries, item => item.Message.Contains("Rejected association", StringComparison.Ordinal));
        Assert.Equal("TEST_SCU", entry.GetField("CallingAe"));
        Assert.False(string.IsNullOrWhiteSpace(entry.GetField("CorrelationId")));
    }

    private static GatewayCStoreScp CreateScp(ILogger logger, FakeIngestionService ingestion)
    {
        DicomRuntime.EnsureInitialized();
        var dependencies = DicomRuntime.ServiceProvider.GetRequiredService<DicomServiceDependencies>();
        return new GatewayCStoreScp(
            new FakeNetworkStream(),
            System.Text.Encoding.ASCII,
            logger,
            dependencies,
            ingestion,
            new NoopSpoolStorage(),
            new DicomOptions());
    }

    private static string CreateSyntheticFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-log-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(null, path);
        return path;
    }

    private sealed class FakeNetworkStream : INetworkStream
    {
        private readonly MemoryStream _stream = new();

        public string RemoteHost => "127.0.0.1";

        public string LocalHost => "127.0.0.1";

        public int RemotePort => 11112;

        public int LocalPort => 11112;

        public Stream AsStream() => _stream;

        public void Dispose() => _stream.Dispose();
    }

    private sealed class FakeIngestionService : ICStoreIngestionService
    {
        public CStoreIngestionResult Result { get; set; } = CStoreIngestionResult.Succeeded(Guid.NewGuid(), 1);

        public Task<CStoreIngestionResult> IngestAsync(CStoreIngestionRequest request, CancellationToken cancellationToken)
            => Task.FromResult(Result);
    }

    private sealed class NoopSpoolStorage : ISpoolStorage
    {
        public Task<SpoolWriteResult> WriteAsync(string sourcePath, Guid objectId, string sopInstanceUid, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task QuarantineAsync(string sourcePath, string reason, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public string ResolvePath(string relativePath) => relativePath;
    }

    private sealed record LogEntry(LogLevel Level, string Message, IReadOnlyDictionary<string, object?> Fields)
    {
        public string? GetField(string name)
            => Fields.TryGetValue(name, out var value) ? value?.ToString() : null;
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var fields = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
                : new Dictionary<string, object?>(StringComparer.Ordinal);
            Entries.Add(new LogEntry(logLevel, formatter(state, exception), fields));
        }
    }
}
