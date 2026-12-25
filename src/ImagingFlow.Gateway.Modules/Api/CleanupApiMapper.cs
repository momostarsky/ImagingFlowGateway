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
            job.FinishedAt,
            job.TotalBytes,
            job.FailedCount);
    }

    public static CleanupRecordResponse ToRecordResponse(CleanupRecordDetails record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new CleanupRecordResponse(
            record.Id,
            record.CleanupJobId,
            record.ObjectId,
            record.SopInstanceUid,
            record.LocalPath,
            record.SizeBytes,
            record.VerifiedCopyId,
            record.Reason,
            record.Outcome.ToString(),
            record.DeletedAt,
            record.ErrorCode,
            record.ErrorMessage);
    }

    public static CleanupRecordsResponse ToRecordsResponse(
        Guid cleanupJobId,
        IReadOnlyList<CleanupRecordDetails> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        return new CleanupRecordsResponse(
            cleanupJobId,
            records.Select(ToRecordResponse).ToArray());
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

    public static PagedResponse<CleanupJobResponse> ToPagedResponse(
        CleanupJobQueryResult result,
        CleanupJobQuery query)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(query);
        return ApiResults.PagedFromOffset(
            result.Items.Select(ToJobResponse).ToArray(),
            query.Limit,
            query.Offset,
            result.Total);
    }

    public static bool TryParseJobsQuery(
        string? page,
        string? pageSize,
        string? sort,
        out CleanupJobQuery? query,
        out List<string> errors)
    {
        errors = [];
        var valid = Pagination.TryParse(page, pageSize, errors, out var parsedPage, out var parsedPageSize);
        if (!Pagination.TryParseSort(
            sort,
            CleanupJobSortField.StartedAt,
            defaultDescending: true,
            out var sortField,
            out var sortDescending,
            out var sortError))
        {
            errors.Add(sortError!);
        }

        if (errors.Count > 0)
        {
            valid = false;
        }

        query = valid
            ? new CleanupJobQuery(
                parsedPageSize,
                (parsedPage - 1) * parsedPageSize,
                sortField,
                sortDescending)
            : null;
        return valid;
    }
}
