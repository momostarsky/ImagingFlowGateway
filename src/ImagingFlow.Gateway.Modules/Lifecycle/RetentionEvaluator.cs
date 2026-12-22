using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Lifecycle;


/// <summary>
/// Single source of truth for retention eligibility and cleanup red lines.
/// M2 only evaluates candidates; M5 cleanup execution must reuse this decision and must not duplicate gates.
/// </summary>
public static class RetentionEvaluator
{
    public static RetentionDecision Evaluate(
        CleanupObjectFacts facts,
        StoragePolicySnapshot policy,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(policy);

        if (facts.LocalStorageStatus != LocalStorageStatus.Persisted)
        {
            return new RetentionDecision(
                RetentionDecisionKind.Retain,
                RetentionReasonCodes.LocalNotPersisted,
                $"Local storage status is {facts.LocalStorageStatus}; object must be retained.");
        }

        if (facts.TransferStatuses.Count == 0 || facts.TransferStatuses.Any(status => status != TransferJobStatus.Delivered))
        {
            var anyFailed = facts.TransferStatuses.Any(status => status == TransferJobStatus.Failed);
            return anyFailed
                ? new RetentionDecision(
                    RetentionDecisionKind.Retain,
                    RetentionReasonCodes.TransferFailed,
                    "At least one transfer job failed; object must be retained.")
                : new RetentionDecision(
                    RetentionDecisionKind.Retain,
                    RetentionReasonCodes.TransferIncomplete,
                    "Not all transfer jobs are Delivered; object must be retained.");
        }

        if (!facts.LocalCreatedAt.HasValue
            || now - facts.LocalCreatedAt.Value < TimeSpan.FromDays(policy.RetentionDays))
        {
            return new RetentionDecision(
                RetentionDecisionKind.Retain,
                RetentionReasonCodes.RetentionNotReached,
                $"Retention period of {policy.RetentionDays} days has not been reached.");
        }

        if (!facts.HasVerifiedArchive)
        {
            return policy.AllowCleanupWithoutArchive
                ? new RetentionDecision(
                    RetentionDecisionKind.HighRiskCandidate,
                    RetentionReasonCodes.HighRiskNoArchive,
                    "No verified archive copy; marked as a high-risk candidate (dry-run only in M2).")
                : new RetentionDecision(
                    RetentionDecisionKind.Retain,
                    RetentionReasonCodes.NoVerifiedArchive,
                    "No verified archive copy exists and high-risk cleanup is not allowed.");
        }

        return new RetentionDecision(
            RetentionDecisionKind.Candidate,
            RetentionReasonCodes.Candidate,
            "Object is expired, fully delivered, and has a verified archive copy.");
    }
}
