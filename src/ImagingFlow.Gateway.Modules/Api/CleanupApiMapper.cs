using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Api;

public static class CleanupApiMapper
{
    public static CleanupJobResponse ToJobResponse(CleanupJobRecord job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new CleanupJobResponse(
            job.Id,
            job.Mode.ToString(),
            job.Status.ToString(),
            job.CandidateCount,
            job.CandidateBytes,
            job.DeletedCount,
            job.StartedAt,
            job.FinishedAt);
    }

    public static CleanupDryRunResponse ToDryRunResponse(CleanupDryRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var job = result.Job;
        var candidates = result.Candidates
            .Select(item => new CleanupDryRunCandidateResponse(
                item.ObjectId,
                item.SopInstanceUid,
                item.SizeBytes,
                item.Decision.Kind.ToString(),
                item.Decision.ReasonCode))
            .ToArray();
        return new CleanupDryRunResponse(
            job.Id,
            job.Mode.ToString(),
            job.Status.ToString(),
            job.CandidateCount,
            job.CandidateBytes,
            job.DeletedCount,
            job.StartedAt,
            job.FinishedAt,
            candidates.Count(item => item.Decision == nameof(RetentionDecisionKind.HighRiskCandidate)),
            candidates);
    }

    public static bool TryParseJobsLimit(int? limit, out int parsedLimit, out List<string> errors)
    {
        errors = [];
        var requested = limit ?? CleanupApiLimits.DefaultLimit;
        if (requested <= 0)
        {
            errors.Add("limit must be greater than 0.");
            parsedLimit = CleanupApiLimits.DefaultLimit;
            return false;
        }

        parsedLimit = Math.Min(requested, CleanupApiLimits.MaxLimit);
        return true;
    }
}
