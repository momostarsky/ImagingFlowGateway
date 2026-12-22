using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Ingestion;

namespace ImagingFlow.Gateway.UnitTests.Ingestion;

public sealed class CStoreIngestionServiceTests
{
    private static readonly CStoreMetadata ValidMetadata = new(
        "1.2.3.4",
        "1.2.840.10008.5.1.4.1.1.7",
        "1.2.3",
        "1.2.3.1",
        "CT",
        "Head",
        "1.2.840.10008.1.2.1",
        "SCU");

    [Fact]
    public void Constructor_Throws_ForNullDependencies()
    {
        var spool = new FakeSpool();
        var routing = new FakeRouting();
        var persistence = new FakePersistence();

        Assert.Throws<ArgumentNullException>(() => new CStoreIngestionService(null!, routing, persistence));
        Assert.Throws<ArgumentNullException>(() => new CStoreIngestionService(spool, null!, persistence));
        Assert.Throws<ArgumentNullException>(() => new CStoreIngestionService(spool, routing, null!));
    }

    [Fact]
    public async Task IngestAsync_Succeeds_WhenAllStepsSucceed()
    {
        var spool = new FakeSpool();
        var routing = new FakeRouting { Decision = new RoutingDecision(true, [Guid.NewGuid()], Guid.NewGuid(), null) };
        var persistence = new FakePersistence();
        var service = new CStoreIngestionService(spool, routing, persistence);

        var result = await service.IngestAsync(CreateRequest(), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(CStoreFailureKind.None, result.FailureKind);
        Assert.Equal(spool.ObjectId, result.ObjectId);
        Assert.Equal(1, result.JobCount);
        Assert.Equal(1, spool.WriteCount);
        Assert.Equal(1, persistence.PersistCount);
        Assert.Equal(0, spool.QuarantineCount);
    }

    [Fact]
    public async Task IngestAsync_FailsValidation_AndQuarantines_WhenUidInvalid()
    {
        var spool = new FakeSpool();
        var service = new CStoreIngestionService(spool, new FakeRouting(), new FakePersistence());
        var request = CreateRequest() with { Metadata = ValidMetadata with { SopInstanceUid = "1..2" } };

        var result = await service.IngestAsync(request, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(CStoreFailureKind.Validation, result.FailureKind);
        Assert.Equal("VALIDATION_FAILED", result.ErrorCode);
        Assert.Equal(1, spool.QuarantineCount);
        Assert.Equal(0, spool.WriteCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task IngestAsync_FailsValidation_WhenTempPathBlank(string tempPath)
    {
        var spool = new FakeSpool();
        var service = new CStoreIngestionService(spool, new FakeRouting(), new FakePersistence());

        var result = await service.IngestAsync(CreateRequest() with { TempFilePath = tempPath }, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(CStoreFailureKind.Validation, result.FailureKind);
    }

    [Fact]
    public async Task IngestAsync_FailsValidation_WhenSizeNonPositive()
    {
        var service = new CStoreIngestionService(new FakeSpool(), new FakeRouting(), new FakePersistence());

        var result = await service.IngestAsync(CreateRequest() with { SizeBytes = 0 }, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(CStoreFailureKind.Validation, result.FailureKind);
    }

    [Fact]
    public async Task IngestAsync_FailsValidation_WhenChecksumBlank()
    {
        var service = new CStoreIngestionService(new FakeSpool(), new FakeRouting(), new FakePersistence());

        var result = await service.IngestAsync(CreateRequest() with { Sha256 = " " }, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(CStoreFailureKind.Validation, result.FailureKind);
    }

    [Theory]
    [InlineData("SopClassUid")]
    [InlineData("StudyInstanceUid")]
    [InlineData("SeriesInstanceUid")]
    [InlineData("TransferSyntaxUid")]
    public async Task IngestAsync_FailsValidation_WhenMetadataUidInvalid(string field)
    {
        var service = new CStoreIngestionService(new FakeSpool(), new FakeRouting(), new FakePersistence());
        var metadata = field switch
        {
            "SopClassUid" => ValidMetadata with { SopClassUid = "bad" },
            "StudyInstanceUid" => ValidMetadata with { StudyInstanceUid = "bad" },
            "SeriesInstanceUid" => ValidMetadata with { SeriesInstanceUid = "bad" },
            _ => ValidMetadata with { TransferSyntaxUid = "bad" },
        };

        var result = await service.IngestAsync(CreateRequest() with { Metadata = metadata }, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(CStoreFailureKind.Validation, result.FailureKind);
    }

    [Fact]
    public async Task IngestAsync_FailsStorage_AndQuarantines_WhenSpoolWriteThrows()
    {
        var spool = new FakeSpool { WriteException = new IOException("disk full") };
        var service = new CStoreIngestionService(spool, new FakeRouting(), new FakePersistence());

        var result = await service.IngestAsync(CreateRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(CStoreFailureKind.Storage, result.FailureKind);
        Assert.Equal("SPOOL_WRITE_FAILED", result.ErrorCode);
        Assert.Equal(1, spool.QuarantineCount);
    }

    [Fact]
    public async Task IngestAsync_FailsCapacity_AndDeletesTemp_WhenLeaseExhausted()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"ifgw-capacity-{Guid.NewGuid():N}.dcm");
        await File.WriteAllBytesAsync(tempPath, [1, 2, 3]);
        try
        {
            var spool = new FakeSpool
            {
                WriteException = new StorageCapacityException("CAPACITY_EXHAUSTED", "capacity exhausted"),
            };
            var service = new CStoreIngestionService(spool, new FakeRouting(), new FakePersistence());

            var result = await service.IngestAsync(CreateRequest() with { TempFilePath = tempPath }, CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal(CStoreFailureKind.Capacity, result.FailureKind);
            Assert.Equal("CAPACITY_EXHAUSTED", result.ErrorCode);
            Assert.Equal(1, spool.WriteCount);
            Assert.Equal(0, spool.QuarantineCount);
            Assert.False(File.Exists(tempPath));
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    [Fact]
    public async Task IngestAsync_FailsRouting_AndQuarantines_WhenRoutingThrows()
    {
        var spool = new FakeSpool();
        var routing = new FakeRouting { Exception = new InvalidOperationException("routing down") };
        var service = new CStoreIngestionService(spool, routing, new FakePersistence());

        var result = await service.IngestAsync(CreateRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(CStoreFailureKind.Routing, result.FailureKind);
        Assert.Equal("ROUTING_FAILED", result.ErrorCode);
        Assert.Equal(1, spool.QuarantineCount);
    }

    [Fact]
    public async Task IngestAsync_PersistsAndSucceeds_WhenNoRoute()
    {
        var spool = new FakeSpool();
        var routing = new FakeRouting { Decision = RoutingDecision.NoRoute("NO_MATCHING_RULE") };
        var persistence = new FakePersistence();
        var service = new CStoreIngestionService(spool, routing, persistence);

        var result = await service.IngestAsync(CreateRequest(), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(CStoreFailureKind.None, result.FailureKind);
        Assert.Equal(0, result.JobCount);
        Assert.Equal(1, persistence.PersistCount);
        Assert.Equal(1, spool.WriteCount);
        Assert.Equal(0, spool.QuarantineCount);
        Assert.NotNull(persistence.LastData);
        Assert.Empty(persistence.LastData!.DestinationIds);
        Assert.Null(persistence.LastData.RuleId);
        Assert.Null(persistence.LastData.RouteSnapshotHash);
    }

    [Fact]
    public async Task IngestAsync_PassesRouteDecisionSnapshot_WhenRouted()
    {
        var spool = new FakeSpool();
        var ruleId = Guid.NewGuid();
        var destinationId = Guid.NewGuid();
        var routing = new FakeRouting
        {
            Decision = new RoutingDecision(true, [destinationId], ruleId, null, "SNAPSHOT-HASH"),
        };
        var persistence = new FakePersistence();
        var service = new CStoreIngestionService(spool, routing, persistence);

        var result = await service.IngestAsync(CreateRequest(), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(1, result.JobCount);
        Assert.Equal(ruleId, persistence.LastData!.RuleId);
        Assert.Equal([destinationId], persistence.LastData.DestinationIds);
        Assert.Equal("SNAPSHOT-HASH", persistence.LastData.RouteSnapshotHash);
    }

    [Fact]
    public async Task IngestAsync_FailsPersistence_AndQuarantines_WhenPersistenceFails()
    {
        var spool = new FakeSpool();
        var routing = new FakeRouting { Decision = new RoutingDecision(true, [Guid.NewGuid()], Guid.NewGuid(), null) };
        var persistence = new FakePersistence { Result = PersistedObjectResult.Failed("DB_ERROR", "db down") };
        var service = new CStoreIngestionService(spool, routing, persistence);

        var result = await service.IngestAsync(CreateRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(CStoreFailureKind.Persistence, result.FailureKind);
        Assert.Equal("DB_ERROR", result.ErrorCode);
        Assert.Equal(1, spool.QuarantineCount);
    }

    [Fact]
    public async Task IngestAsync_IgnoresQuarantineFailure_WhenReportingOriginalError()
    {
        var spool = new FakeSpool { QuarantineException = new IOException("quarantine failed") };
        var service = new CStoreIngestionService(spool, new FakeRouting(), new FakePersistence());

        var result = await service.IngestAsync(CreateRequest() with { SizeBytes = 0 }, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(CStoreFailureKind.Validation, result.FailureKind);
    }

    [Fact]
    public async Task IngestAsync_Throws_ForNullRequest()
    {
        var service = new CStoreIngestionService(new FakeSpool(), new FakeRouting(), new FakePersistence());

        await Assert.ThrowsAsync<ArgumentNullException>(() => service.IngestAsync(null!, CancellationToken.None));
    }

    private static CStoreIngestionRequest CreateRequest() => new(
        "/tmp/incoming.dcm",
        ValidMetadata,
        1024,
        "ABCDEF");

    private sealed class FakeSpool : ISpoolStorage
    {
        public Guid ObjectId { get; private set; }

        public int WriteCount { get; private set; }

        public int QuarantineCount { get; private set; }

        public Exception? WriteException { get; init; }

        public Exception? QuarantineException { get; init; }

        public Task<SpoolWriteResult> WriteAsync(string sourcePath, Guid objectId, string sopInstanceUid, CancellationToken cancellationToken)
        {
            WriteCount++;
            ObjectId = objectId;
            if (WriteException is not null)
            {
                throw WriteException;
            }

            return Task.FromResult(new SpoolWriteResult(objectId, "spool/objects/ab/cd/x.dcm", "/data/spool/objects/ab/cd/x.dcm", 1024, "ABCDEF"));
        }

        public Task QuarantineAsync(string sourcePath, string reason, CancellationToken cancellationToken)
        {
            QuarantineCount++;
            if (QuarantineException is not null)
            {
                throw QuarantineException;
            }

            return Task.CompletedTask;
        }

        public string ResolvePath(string relativePath) => "/data/" + relativePath;
    }

    private sealed class FakeRouting : IRoutingEngine
    {
        public RoutingDecision Decision { get; init; } = new(true, [Guid.NewGuid()], Guid.NewGuid(), null);

        public Exception? Exception { get; init; }

        public Task<RoutingDecision> RouteAsync(CStoreMetadata metadata, CancellationToken cancellationToken)
        {
            if (Exception is not null)
            {
                throw Exception;
            }

            return Task.FromResult(Decision);
        }
    }

    private sealed class FakePersistence : ICStorePersistence
    {
        public PersistedObjectResult? Result { get; init; }

        public int PersistCount { get; private set; }

        public PersistedObjectData? LastData { get; private set; }

        public Task<PersistedObjectResult> PersistAsync(PersistedObjectData data, CancellationToken cancellationToken)
        {
            PersistCount++;
            LastData = data;
            return Task.FromResult(Result ?? PersistedObjectResult.Succeeded(data.ObjectId, data.DestinationIds.Length));
        }
    }
}
