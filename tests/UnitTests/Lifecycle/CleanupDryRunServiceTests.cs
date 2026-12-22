using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Lifecycle;

namespace ImagingFlow.Gateway.UnitTests.Lifecycle;

public sealed class CleanupDryRunServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RunAsync_CreatesDryRunJobAndEvent_WithoutDeletingFiles()
    {
        var existingFile = Path.Combine(Path.GetTempPath(), $"ifgw-dryrun-{Guid.NewGuid():N}.dcm");
        await File.WriteAllBytesAsync(existingFile, [1, 2, 3]);
        try
        {
            var candidateId = Guid.NewGuid();
            var facts = new List<CleanupObjectFacts>
            {
                Fact(candidateId, sizeBytes: 1000, createdAt: Now.AddDays(-100), transfers: [TransferJobStatus.Delivered], verifiedArchive: true),
                Fact(Guid.NewGuid(), sizeBytes: 500, createdAt: Now.AddDays(-10), transfers: [TransferJobStatus.Delivered], verifiedArchive: true),
                Fact(Guid.NewGuid(), sizeBytes: 700, createdAt: Now.AddDays(-100), transfers: [TransferJobStatus.Pending], verifiedArchive: true),
                Fact(Guid.NewGuid(), sizeBytes: 900, createdAt: Now.AddDays(-100), transfers: [TransferJobStatus.Delivered], verifiedArchive: false),
            };
            var jobRepository = new FakeJobRepository();
            var events = new FakeEventWriter();
            var service = Create(facts, DefaultPolicy(), jobRepository, events);

            var result = await service.RunAsync(CancellationToken.None);

            Assert.Equal(CleanupJobMode.DryRun, result.Job.Mode);
            Assert.Equal(CleanupJobStatus.Completed, result.Job.Status);
            Assert.Equal(1, result.Job.CandidateCount);
            Assert.Equal(1000, result.Job.CandidateBytes);
            Assert.Equal(0, result.Job.DeletedCount);
            Assert.Equal(1, jobRepository.CreateCount);
            Assert.Equal(1000, jobRepository.LastCandidateBytes);
            var candidate = Assert.Single(result.Candidates);
            Assert.Equal(candidateId, candidate.ObjectId);
            Assert.Equal(RetentionReasonCodes.Candidate, candidate.Decision.ReasonCode);
            Assert.Equal(3, result.Retained.Count);
            Assert.Contains(result.Retained, item => item.Decision.ReasonCode == RetentionReasonCodes.RetentionNotReached);
            Assert.Contains(result.Retained, item => item.Decision.ReasonCode == RetentionReasonCodes.TransferIncomplete);
            Assert.Contains(result.Retained, item => item.Decision.ReasonCode == RetentionReasonCodes.NoVerifiedArchive);
            var entry = Assert.Single(events.Entries);
            Assert.Equal(StorageProtectionEventType.CleanupDryRun, entry.EventType);
            Assert.Equal(CleanupDryRunService.DryRunEventReasonCode, entry.ReasonCode);
            Assert.Contains("deleted 0", entry.ReasonMessage, StringComparison.Ordinal);
            Assert.True(File.Exists(existingFile));
        }
        finally
        {
            if (File.Exists(existingFile))
            {
                File.Delete(existingFile);
            }
        }
    }

    [Fact]
    public async Task RunAsync_MarksHighRiskCandidate_WhenPolicyAllowsCleanupWithoutArchive()
    {
        var facts = new List<CleanupObjectFacts>
        {
            Fact(Guid.NewGuid(), sizeBytes: 2048, createdAt: Now.AddDays(-100), transfers: [TransferJobStatus.Delivered], verifiedArchive: false),
        };
        var jobRepository = new FakeJobRepository();
        var events = new FakeEventWriter();
        var policy = new StoragePolicySnapshot(90, null, null, CleanupEnabled: true, AllowCleanupWithoutArchive: true);
        var service = Create(facts, policy, jobRepository, events);

        var result = await service.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Job.CandidateCount);
        Assert.Equal(2048, result.Job.CandidateBytes);
        Assert.Equal(0, result.Job.DeletedCount);
        var candidate = Assert.Single(result.Candidates);
        Assert.True(candidate.Decision.IsHighRiskCandidate);
        Assert.Equal(RetentionReasonCodes.HighRiskNoArchive, candidate.Decision.ReasonCode);
        Assert.Contains("1 high-risk", Assert.Single(events.Entries).ReasonMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_UsesPolicyStoreDefault_WhenPolicyMissing()
    {
        var repository = new FakeJobRepository();
        var policyStore = new FakePolicyStore
        {
            Policy = new StoragePolicySnapshot(90, null, null, CleanupEnabled: false, AllowCleanupWithoutArchive: false),
        };
        var service = new CleanupDryRunService(
            new CleanupCandidateCalculator(new FakeFactProvider([])),
            policyStore,
            repository,
            new FakeEventWriter(),
            new FakeTimeProvider(Now));

        var result = await service.RunAsync(CancellationToken.None);

        Assert.Equal(1, policyStore.GetOrCreateCount);
        Assert.Equal(0, result.Job.CandidateCount);
        Assert.Equal(0, result.Job.CandidateBytes);
        Assert.Equal(0, result.Job.DeletedCount);
    }

    private static CleanupDryRunService Create(
        IReadOnlyList<CleanupObjectFacts> facts,
        StoragePolicySnapshot policy,
        FakeJobRepository jobRepository,
        FakeEventWriter events)
        => new(
            new CleanupCandidateCalculator(new FakeFactProvider(facts)),
            new FakePolicyStore { Policy = policy },
            jobRepository,
            events,
            new FakeTimeProvider(Now));

    private static CleanupObjectFacts Fact(
        Guid id,
        long sizeBytes,
        DateTimeOffset createdAt,
        IReadOnlyList<TransferJobStatus> transfers,
        bool verifiedArchive)
        => new(
            id,
            "1.2.840.10008.5.1.4.1.1.7",
            sizeBytes,
            LocalStorageStatus.Persisted,
            createdAt,
            transfers,
            verifiedArchive);

    private static StoragePolicySnapshot DefaultPolicy()
        => new(90, null, null, CleanupEnabled: true, AllowCleanupWithoutArchive: false);

    private sealed class FakeFactProvider : ICleanupFactProvider
    {
        private readonly IReadOnlyList<CleanupObjectFacts> _facts;

        public FakeFactProvider(IReadOnlyList<CleanupObjectFacts> facts) => _facts = facts;

        public Task<IReadOnlyList<CleanupObjectFacts>> GetFactsAsync(CancellationToken cancellationToken)
            => Task.FromResult(_facts);
    }

    private sealed class FakePolicyStore : IStoragePolicyStore
    {
        public StoragePolicySnapshot Policy { get; set; } = new(90, null, null, false, false);

        public int GetOrCreateCount { get; private set; }

        public Task<StoragePolicySnapshot> GetOrCreateAsync(CancellationToken cancellationToken)
        {
            GetOrCreateCount++;
            return Task.FromResult(Policy);
        }

        public Task<StoragePolicyUpdateResult> UpdateAsync(
            StoragePolicySnapshot policy,
            bool confirmHighRisk,
            CancellationToken cancellationToken)
            => Task.FromResult(StoragePolicyUpdateResult.Succeeded(policy));
    }

    private sealed class FakeJobRepository : ICleanupJobRepository
    {
        public int CreateCount { get; private set; }

        public int LastCandidateBytes { get; private set; }

        public Task<CleanupJobRecord> CreateDryRunAsync(
            int candidateCount,
            long candidateBytes,
            DateTimeOffset startedAt,
            CancellationToken cancellationToken)
        {
            CreateCount++;
            LastCandidateBytes = (int)candidateBytes;
            return Task.FromResult(new CleanupJobRecord(
                Guid.NewGuid(),
                CleanupJobMode.DryRun,
                CleanupJobStatus.Completed,
                candidateCount,
                candidateBytes,
                DeletedCount: 0,
                startedAt,
                startedAt));
        }

        public Task<IReadOnlyList<CleanupJobRecord>> ListRecentAsync(int limit, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<CleanupJobRecord>>([]);

        public Task<CleanupJobQueryResult> QueryAsync(
            CleanupJobQuery query,
            CancellationToken cancellationToken)
            => Task.FromResult(new CleanupJobQueryResult([], 0));
    }

    private sealed class FakeEventWriter : IStorageProtectionEventWriter
    {
        public List<StorageProtectionEventEntry> Entries { get; } = [];

        public Task WriteAsync(StorageProtectionEventEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FakeTimeProvider(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
