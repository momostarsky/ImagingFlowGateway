using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Lifecycle;

/// <summary>
/// Evaluates cleanup candidates and records a dry-run cleanup job. It never deletes files.
/// </summary>
public sealed class CleanupDryRunService
{
    public const string DryRunEventReasonCode = "CLEANUP_DRY_RUN";

    private readonly CleanupCandidateCalculator _calculator;
    private readonly IStoragePolicyStore _policyStore;
    private readonly ICleanupJobRepository _jobRepository;
    private readonly IStorageProtectionEventWriter _eventWriter;
    private readonly TimeProvider _timeProvider;

    public CleanupDryRunService(
        CleanupCandidateCalculator calculator,
        IStoragePolicyStore policyStore,
        ICleanupJobRepository jobRepository,
        IStorageProtectionEventWriter eventWriter,
        TimeProvider? timeProvider = null)
    {
        _calculator = calculator ?? throw new ArgumentNullException(nameof(calculator));
        _policyStore = policyStore ?? throw new ArgumentNullException(nameof(policyStore));
        _jobRepository = jobRepository ?? throw new ArgumentNullException(nameof(jobRepository));
        _eventWriter = eventWriter ?? throw new ArgumentNullException(nameof(eventWriter));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<CleanupDryRunResult> RunAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var policy = await _policyStore.GetOrCreateAsync(cancellationToken).ConfigureAwait(false);
        var evaluations = await _calculator
            .EvaluateAsync(policy, now, cancellationToken)
            .ConfigureAwait(false);
        var candidates = evaluations.Where(item => item.Decision.IsCandidate).ToArray();
        var retained = evaluations.Where(item => !item.Decision.IsCandidate).ToArray();
        var candidateBytes = candidates.Sum(item => item.SizeBytes);
        var highRiskCount = candidates.Count(item => item.Decision.IsHighRiskCandidate);

        var job = await _jobRepository
            .CreateDryRunAsync(candidates.Length, candidateBytes, now, cancellationToken)
            .ConfigureAwait(false);

        await _eventWriter.WriteAsync(
            new StorageProtectionEventEntry(
                VolumeId: null,
                StorageProtectionEventType.CleanupDryRun,
                FromStatus: null,
                ToStatus: null,
                DryRunEventReasonCode,
                $"Cleanup dry-run evaluated {evaluations.Count} objects: {candidates.Length} candidates ({candidateBytes} bytes, {highRiskCount} high-risk); deleted 0.",
                CapacityBytes: 0,
                FreeBytes: 0,
                ReservedBytes: 0,
                ThresholdPercent: null,
                ThresholdBytes: null,
                SopInstanceUid: null,
                now),
            cancellationToken).ConfigureAwait(false);

        return new CleanupDryRunResult(job, candidates, retained);
    }
}
