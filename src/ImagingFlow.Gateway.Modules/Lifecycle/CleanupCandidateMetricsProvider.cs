using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Lifecycle;

/// <summary>
/// 指标采集用：复用 M3 清理候选计算器统计当前候选数量，不触发删除。
/// </summary>
public sealed class CleanupCandidateMetricsProvider : ICleanupCandidateMetricsProvider
{
    private readonly CleanupCandidateCalculator _calculator;
    private readonly IStoragePolicyStore _policyStore;

    public CleanupCandidateMetricsProvider(
        CleanupCandidateCalculator calculator,
        IStoragePolicyStore policyStore)
    {
        _calculator = calculator ?? throw new ArgumentNullException(nameof(calculator));
        _policyStore = policyStore ?? throw new ArgumentNullException(nameof(policyStore));
    }

    public async Task<int> GetCleanupCandidateCountAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var policy = await _policyStore.GetOrCreateAsync(cancellationToken).ConfigureAwait(false);
        var evaluations = await _calculator.EvaluateAsync(policy, now, cancellationToken).ConfigureAwait(false);
        return evaluations.Count(item => item.Decision.IsCandidate);
    }
}
