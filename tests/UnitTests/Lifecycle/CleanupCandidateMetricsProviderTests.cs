using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Lifecycle;

namespace ImagingFlow.Gateway.UnitTests.Lifecycle;

/// <summary>
/// 验证指标采集使用的清理候选统计复用保留判定且不区分高风险候选。
/// </summary>
public sealed class CleanupCandidateMetricsProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetCleanupCandidateCountAsync_CountsOnlyNormalCandidates()
    {
        var facts = new List<CleanupObjectFacts>
        {
            Fact(Now.AddDays(-120), [TransferJobStatus.Delivered], verifiedArchive: true),
            Fact(Now.AddDays(-120), [TransferJobStatus.Delivered], verifiedArchive: true),
            Fact(Now.AddDays(-120), [TransferJobStatus.Delivered], verifiedArchive: false),
            Fact(Now.AddDays(-5), [TransferJobStatus.Delivered], verifiedArchive: true),
            Fact(Now.AddDays(-120), [TransferJobStatus.Failed], verifiedArchive: true),
        };
        var policyStore = new FakePolicyStore
        {
            Policy = new StoragePolicySnapshot(90, null, null, CleanupEnabled: true, AllowCleanupWithoutArchive: true),
        };
        var provider = new CleanupCandidateMetricsProvider(
            new CleanupCandidateCalculator(new FakeFactProvider(facts)),
            policyStore);

        var count = await provider.GetCleanupCandidateCountAsync(Now, CancellationToken.None);

        Assert.Equal(3, count);
        Assert.Equal(1, policyStore.GetOrCreateCount);
    }

    [Fact]
    public async Task GetCleanupCandidateCountAsync_ReturnsZero_WhenNoObjects()
    {
        var provider = new CleanupCandidateMetricsProvider(
            new CleanupCandidateCalculator(new FakeFactProvider([])),
            new FakePolicyStore());

        var count = await provider.GetCleanupCandidateCountAsync(Now, CancellationToken.None);

        Assert.Equal(0, count);
    }

    [Fact]
    public void Constructor_RejectsNullDependencies()
    {
        var calculator = new CleanupCandidateCalculator(new FakeFactProvider([]));
        var policyStore = new FakePolicyStore();

        Assert.Throws<ArgumentNullException>(
            () => new CleanupCandidateMetricsProvider(null!, policyStore));
        Assert.Throws<ArgumentNullException>(
            () => new CleanupCandidateMetricsProvider(calculator, null!));
    }

    private static CleanupObjectFacts Fact(
        DateTimeOffset createdAt,
        IReadOnlyList<TransferJobStatus> transfers,
        bool verifiedArchive)
        => new(
            Guid.NewGuid(),
            null,
            1024,
            LocalStorageStatus.Persisted,
            createdAt,
            transfers,
            verifiedArchive);

    private sealed class FakeFactProvider(IReadOnlyList<CleanupObjectFacts> facts) : ICleanupFactProvider
    {
        public Task<IReadOnlyList<CleanupObjectFacts>> GetFactsAsync(CancellationToken cancellationToken)
            => Task.FromResult(facts);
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
}
