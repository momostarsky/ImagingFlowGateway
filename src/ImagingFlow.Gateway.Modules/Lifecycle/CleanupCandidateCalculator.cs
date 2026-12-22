using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Lifecycle;

public sealed class CleanupCandidateCalculator
{
    private readonly ICleanupFactProvider _factProvider;

    public CleanupCandidateCalculator(ICleanupFactProvider factProvider)
    {
        _factProvider = factProvider ?? throw new ArgumentNullException(nameof(factProvider));
    }

    public async Task<IReadOnlyList<CleanupCandidateEvaluation>> EvaluateAsync(
        StoragePolicySnapshot policy,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var facts = await _factProvider.GetFactsAsync(cancellationToken).ConfigureAwait(false);
        return facts
            .Select(fact => new CleanupCandidateEvaluation(
                fact.ObjectId,
                fact.SopInstanceUid,
                fact.SizeBytes,
                RetentionEvaluator.Evaluate(fact, policy, now)))
            .ToArray();
    }
}
