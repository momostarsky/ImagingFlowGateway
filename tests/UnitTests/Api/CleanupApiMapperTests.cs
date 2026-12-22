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

    [Theory]
    [InlineData(null, 50)]
    [InlineData(10, 10)]
    [InlineData(500, 200)]
    public void TryParseJobsLimit_AppliesDefaultsAndClamp(int? limit, int expected)
    {
        var parsed = CleanupApiMapper.TryParseJobsLimit(limit, out var parsedLimit, out var errors);

        Assert.True(parsed);
        Assert.Empty(errors);
        Assert.Equal(expected, parsedLimit);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void TryParseJobsLimit_RejectsNonPositive(int limit)
    {
        var parsed = CleanupApiMapper.TryParseJobsLimit(limit, out var parsedLimit, out var errors);

        Assert.False(parsed);
        Assert.Single(errors);
        Assert.Equal(CleanupApiLimits.DefaultLimit, parsedLimit);
    }
}
