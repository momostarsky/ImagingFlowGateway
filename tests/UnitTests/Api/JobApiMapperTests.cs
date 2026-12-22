using System.Security.Claims;
using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.UnitTests.Api;

public sealed class JobApiMapperTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 13, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TryParseListQuery_DefaultsAndParsesFilters()
    {
        var ok = JobApiMapper.TryParseListQuery(null, null, null, (int?)null, (int?)null, out var query, out var errors);

        Assert.True(ok);
        Assert.Empty(errors);
        Assert.NotNull(query);
        Assert.Null(query.Status);
        Assert.Null(query.DestinationId);
        Assert.Null(query.ObjectId);
        Assert.Equal(TransferJobOperationLimits.DefaultListLimit, query.Limit);
        Assert.Equal(0, query.Offset);

        var destinationId = Guid.NewGuid();
        var objectId = Guid.NewGuid();
        var filtered = JobApiMapper.TryParseListQuery(
            "retrywait",
            destinationId.ToString(),
            objectId.ToString(),
            25,
            10,
            out var filteredQuery,
            out var filteredErrors);

        Assert.True(filtered);
        Assert.Empty(filteredErrors);
        Assert.Equal(TransferJobStatus.RetryWait, filteredQuery!.Status);
        Assert.Equal(destinationId, filteredQuery.DestinationId);
        Assert.Equal(objectId, filteredQuery.ObjectId);
        Assert.Equal(25, filteredQuery.Limit);
        Assert.Equal(10, filteredQuery.Offset);
    }

    [Theory]
    [InlineData("not-a-status", null, null, null, null)]
    [InlineData("1", null, null, null, null)]
    [InlineData(null, "bad-guid", null, null, null)]
    [InlineData(null, "00000000-0000-0000-0000-000000000000", null, null, null)]
    [InlineData(null, null, "bad-guid", null, null)]
    [InlineData(null, null, null, 0, null)]
    [InlineData(null, null, null, 201, null)]
    [InlineData(null, null, null, null, -1)]
    public void TryParseListQuery_ReturnsErrors_ForInvalidParameters(
        string? status,
        string? destinationId,
        string? objectId,
        int? limit,
        int? offset)
    {
        var ok = JobApiMapper.TryParseListQuery(status, destinationId, objectId, limit, offset, out var query, out var errors);

        Assert.False(ok);
        Assert.Null(query);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void TryParseListQuery_StringOverload_ParsesPaginationAndDefaults()
    {
        var ok = JobApiMapper.TryParseListQuery("retrywait", null, null, "25", "10", out var query, out var errors);

        Assert.True(ok);
        Assert.Empty(errors);
        Assert.NotNull(query);
        Assert.Equal(TransferJobStatus.RetryWait, query!.Status);
        Assert.Equal(25, query.Limit);
        Assert.Equal(10, query.Offset);

        var defaults = JobApiMapper.TryParseListQuery(null, null, null, " ", null, out var defaultQuery, out var defaultErrors);
        Assert.True(defaults);
        Assert.Empty(defaultErrors);
        Assert.Equal(TransferJobOperationLimits.DefaultListLimit, defaultQuery!.Limit);
        Assert.Equal(0, defaultQuery.Offset);
    }

    [Theory]
    [InlineData("abc", null)]
    [InlineData(null, "abc")]
    [InlineData("0", null)]
    [InlineData(null, "-1")]
    public void TryParseListQuery_StringOverload_RejectsInvalidPagination(string? limit, string? offset)
    {
        var ok = JobApiMapper.TryParseListQuery(null, null, null, limit, offset, out var query, out var errors);

        Assert.False(ok);
        Assert.Null(query);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void ResolveActor_UsesDefaultFallback_WhenPrincipalMissingOrBlank()
    {
        Assert.Equal(JobApiMapper.DefaultActor, JobApiMapper.ResolveActor(null));
        Assert.Equal(JobApiMapper.DefaultActor, JobApiMapper.ResolveActor(new ClaimsPrincipal(new ClaimsIdentity())));
        Assert.Equal(
            JobApiMapper.DefaultActor,
            JobApiMapper.ResolveActor(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "   ")]))));
    }

    [Fact]
    public void ResolveActor_NormalizesPrincipalName()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "  alice  ")]));

        Assert.Equal("alice", JobApiMapper.ResolveActor(principal));
    }

    [Fact]
    public void ToListResponse_MapsItemsAndPaginationFields()
    {
        var item = new TransferJobListItem(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            TransferJobStatus.RetryWait,
            2,
            Now.AddMinutes(1),
            "ERR",
            "message",
            true,
            Now,
            Now.AddMinutes(-5));

        var response = JobApiMapper.ToListResponse(new TransferJobQueryResult([item], 7), 10, 20);

        Assert.Equal(7, response.Total);
        Assert.Equal(10, response.Limit);
        Assert.Equal(20, response.Offset);
        var mapped = Assert.Single(response.Items);
        Assert.Equal(item.Id, mapped.Id);
        Assert.Equal(item.ObjectId, mapped.ObjectId);
        Assert.Equal(item.DestinationId, mapped.DestinationId);
        Assert.Equal("RetryWait", mapped.Status);
        Assert.Equal(2, mapped.Attempts);
        Assert.Equal(item.NextRetryAt, mapped.NextRetryAt);
        Assert.Equal("ERR", mapped.LastErrorCode);
        Assert.Equal("message", mapped.LastErrorMessage);
        Assert.True(mapped.Paused);
        Assert.Equal(Now, mapped.StatusChangedAt);
        Assert.Equal(Now.AddMinutes(-5), mapped.CreatedAt);
    }

    [Fact]
    public void ToDetailsResponse_MapsSummariesRoutingAndAttempts()
    {
        var objectId = Guid.NewGuid();
        var destinationId = Guid.NewGuid();
        var details = new TransferJobDetails(
            Guid.NewGuid(),
            objectId,
            destinationId,
            TransferJobStatus.RetryWait,
            2,
            Now.AddSeconds(30),
            "C_STORE_TIMEOUT",
            "timeout",
            Now,
            Now.AddHours(-1),
            true,
            new TransferJobObjectSummary(
                objectId,
                "1.2.3",
                "1.2.840.10008.5.1.4.1.1.7",
                "1.2.3.1",
                "1.2.3.1.1",
                "CT",
                2048,
                "CHECKSUM"),
            new TransferJobDestinationSummary(destinationId, "PACS", "PACS_AE", "10.0.0.1", 11112, true),
            new TransferJobRoutingSummary(Guid.NewGuid(), "SNAP"),
            [
                new TransferJobAttemptSummary(
                    Guid.NewGuid(),
                    TransferAttemptResult.Failure,
                    "C_STORE_TIMEOUT",
                    "timeout",
                    Now.AddMinutes(-2),
                    Now.AddMinutes(-1)),
            ]);

        var response = JobApiMapper.ToDetailsResponse(details);

        Assert.Equal(details.Id, response.Id);
        Assert.Equal(details.ObjectId, response.ObjectId);
        Assert.Equal(details.DestinationId, response.DestinationId);
        Assert.Equal("RetryWait", response.Status);
        Assert.Equal(2, response.Attempts);
        Assert.Equal(details.NextRetryAt, response.NextRetryAt);
        Assert.Equal("C_STORE_TIMEOUT", response.LastErrorCode);
        Assert.Equal("timeout", response.LastErrorMessage);
        Assert.True(response.Paused);
        Assert.Equal(Now, response.StatusChangedAt);
        Assert.Equal(Now.AddHours(-1), response.CreatedAt);
        Assert.NotNull(response.DicomObject);
        Assert.Equal("1.2.3", response.DicomObject.SopInstanceUid);
        Assert.Equal(2048, response.DicomObject.Size);
        Assert.NotNull(response.Destination);
        Assert.Equal("PACS", response.Destination.Name);
        Assert.Equal(11112, response.Destination.Port);
        Assert.Equal(details.Routing.RouteRuleId, response.Routing.RouteRuleId);
        Assert.Equal("SNAP", response.Routing.RouteSnapshotHash);
        var attempt = Assert.Single(response.AttemptHistory);
        Assert.Equal("Failure", attempt.Result);
        Assert.Equal("C_STORE_TIMEOUT", attempt.ErrorCode);
        Assert.Equal(Now.AddMinutes(-1), attempt.EndedAt);
    }

    [Fact]
    public void ToDetailsResponse_MapsNullSummariesAndEmptyAttempts()
    {
        var details = new TransferJobDetails(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            TransferJobStatus.Pending,
            0,
            null,
            null,
            null,
            Now,
            Now,
            false,
            null,
            null,
            new TransferJobRoutingSummary(null, null),
            []);

        var response = JobApiMapper.ToDetailsResponse(details);

        Assert.Null(response.DicomObject);
        Assert.Null(response.Destination);
        Assert.Empty(response.AttemptHistory);
    }

    [Fact]
    public void ToOperationResponse_MapsOutcomeAndJob_AndRejectsMissingJob()
    {
        var details = new TransferJobDetails(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            TransferJobStatus.Cancelled,
            0,
            null,
            null,
            null,
            Now,
            Now,
            false,
            null,
            null,
            new TransferJobRoutingSummary(null, null),
            []);

        var response = JobApiMapper.ToOperationResponse(new TransferJobOperationResult(
            TransferJobOperationOutcome.Idempotent,
            TransferJobOperationErrorCodes.InvalidState,
            "ignored",
            details));

        Assert.Equal("Idempotent", response.Outcome);
        Assert.Equal(details.Id, response.Job.Id);
        Assert.Equal("Cancelled", response.Job.Status);
        Assert.Throws<InvalidOperationException>(() => JobApiMapper.ToOperationResponse(
            new TransferJobOperationResult(
                TransferJobOperationOutcome.Success,
                null,
                null,
                null)));
    }

    [Fact]
    public void ToError_MapsOperationResult()
    {
        var error = JobApiMapper.ToError(new TransferJobOperationResult(
            TransferJobOperationOutcome.InvalidState,
            TransferJobOperationErrorCodes.InvalidState,
            "job is in an invalid state",
            null));

        Assert.Equal(TransferJobOperationErrorCodes.InvalidState, error.ErrorCode);
        Assert.Equal("job is in an invalid state", error.ErrorMessage);
        Assert.Empty(error.Errors);
    }
}
