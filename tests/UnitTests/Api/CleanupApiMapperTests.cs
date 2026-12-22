using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.UnitTests.Api;

public sealed class CleanupApiMapperTests
{
    [Fact]
    public void ToJobResponse_MapsFields()
    {
        var startedAt = DateTimeOffset.UtcNow;
        var job = new CleanupJobRecord(
            Guid.NewGuid(),
            CleanupJobMode.DryRun,
            CleanupJobStatus.Completed,
            3,
            4096,
            0,
            startedAt,
            startedAt);

        var response = CleanupApiMapper.ToJobResponse(job);

        Assert.Equal(job.Id, response.Id);
        Assert.Equal("DryRun", response.Mode);
        Assert.Equal("Completed", response.Status);
        Assert.Equal(3, response.CandidateCount);
        Assert.Equal(4096, response.CandidateBytes);
        Assert.Equal(0, response.DeletedCount);
        Assert.Equal(startedAt, response.StartedAt);
        Assert.Equal(startedAt, response.FinishedAt);
    }

    [Fact]
    public void ToDryRunResponse_MapsCandidatesAndHighRiskCount()
    {
        var startedAt = DateTimeOffset.UtcNow;
        var job = new CleanupJobRecord(
            Guid.NewGuid(),
            CleanupJobMode.DryRun,
            CleanupJobStatus.Completed,
            2,
            2048,
            0,
            startedAt,
            startedAt);
        var candidates = new[]
        {
            new CleanupCandidateEvaluation(
                Guid.NewGuid(),
                "1.2.3",
                1024,
                new RetentionDecision(RetentionDecisionKind.Candidate, RetentionReasonCodes.Candidate, "ok")),
            new CleanupCandidateEvaluation(
                Guid.NewGuid(),
                "1.2.4",
                1024,
                new RetentionDecision(RetentionDecisionKind.HighRiskCandidate, RetentionReasonCodes.HighRiskNoArchive, "risk")),
        };
        var result = new CleanupDryRunResult(job, candidates, []);

        var response = CleanupApiMapper.ToDryRunResponse(result);

        Assert.Equal(job.Id, response.Id);
        Assert.Equal("DryRun", response.Mode);
        Assert.Equal(2, response.CandidateCount);
        Assert.Equal(0, response.DeletedCount);
        Assert.Equal(1, response.HighRiskCandidateCount);
        Assert.Equal(2, response.Candidates.Count);
        Assert.Equal("Candidate", response.Candidates[0].Decision);
        Assert.Equal("HighRiskCandidate", response.Candidates[1].Decision);
        Assert.Equal(RetentionReasonCodes.HighRiskNoArchive, response.Candidates[1].ReasonCode);
    }

    [Fact]
    public void TryParseJobsQuery_AppliesDefaults()
    {
        var valid = CleanupApiMapper.TryParseJobsQuery(null, null, null, out var query, out var errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal(Pagination.DefaultPageSize, query!.Limit);
        Assert.Equal(0, query.Offset);
        Assert.Equal(CleanupJobSortField.StartedAt, query.SortField);
        Assert.True(query.SortDescending);
    }

    [Fact]
    public void TryParseJobsQuery_ParsesPageAndSort()
    {
        var valid = CleanupApiMapper.TryParseJobsQuery("3", "20", "status:asc", out var query, out var errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal(20, query!.Limit);
        Assert.Equal(40, query.Offset);
        Assert.Equal(CleanupJobSortField.Status, query.SortField);
        Assert.False(query.SortDescending);
    }

    [Theory]
    [InlineData("0", "50")]
    [InlineData("-1", "50")]
    [InlineData("1", "0")]
    [InlineData("1", "201")]
    [InlineData("x", "50")]
    public void TryParseJobsQuery_RejectsInvalidPaging(string page, string pageSize)
    {
        var valid = CleanupApiMapper.TryParseJobsQuery(page, pageSize, null, out var query, out var errors);

        Assert.False(valid);
        Assert.Null(query);
        Assert.Single(errors);
    }

    [Fact]
    public void TryParseJobsQuery_RejectsUnknownSort()
    {
        var valid = CleanupApiMapper.TryParseJobsQuery(null, null, "unknown", out var query, out var errors);

        Assert.False(valid);
        Assert.Null(query);
        Assert.Single(errors);
    }

    [Fact]
    public void ToPagedResponse_MapsItemsAndPaging()
    {
        var startedAt = DateTimeOffset.UtcNow;
        var record = new CleanupJobRecord(
            Guid.NewGuid(),
            CleanupJobMode.DryRun,
            CleanupJobStatus.Completed,
            2,
            1024,
            0,
            startedAt,
            startedAt);
        var result = new CleanupJobQueryResult([record], 7);
        var query = new CleanupJobQuery(50, 100);

        var response = CleanupApiMapper.ToPagedResponse(result, query);

        Assert.Equal(7, response.Total);
        Assert.Equal(3, response.Page);
        Assert.Equal(50, response.PageSize);
        Assert.Single(response.Items);
        Assert.Equal(record.Id, response.Items[0].Id);
        Assert.Throws<ArgumentNullException>(() => CleanupApiMapper.ToPagedResponse(null!, query));
        Assert.Throws<ArgumentNullException>(() => CleanupApiMapper.ToPagedResponse(result, null!));
    }
}
