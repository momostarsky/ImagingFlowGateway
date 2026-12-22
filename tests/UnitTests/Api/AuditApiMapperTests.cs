using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.UnitTests.Api;

public sealed class AuditApiMapperTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TryParseListQuery_AppliesDefaults()
    {
        var valid = AuditApiMapper.TryParseListQuery(
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            out var query,
            out var errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.NotNull(query);
        Assert.Null(query!.From);
        Assert.Null(query.To);
        Assert.Null(query.Actor);
        Assert.Null(query.Action);
        Assert.Null(query.Resource);
        Assert.Null(query.Outcome);
        Assert.Equal(50, query.Limit);
        Assert.Equal(0, query.Offset);
        Assert.Equal(AuditEventSortField.Timestamp, query.SortField);
        Assert.True(query.SortDescending);
    }

    [Fact]
    public void TryParseListQuery_ParsesFiltersPaginationAndSort()
    {
        var valid = AuditApiMapper.TryParseListQuery(
            " 2026-12-22T00:00:00Z ",
            "2026-12-22T23:59:59Z",
            " admin ",
            "node.create",
            "node:1",
            "denied",
            "3",
            "20",
            "actor:asc",
            out var query,
            out var errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal(BaseTime.AddHours(-12), query!.From);
        Assert.Equal(BaseTime.AddHours(11).AddMinutes(59).AddSeconds(59), query.To);
        Assert.Equal("admin", query.Actor);
        Assert.Equal("node.create", query.Action);
        Assert.Equal("node:1", query.Resource);
        Assert.Equal(AuditOutcome.Denied, query.Outcome);
        Assert.Equal(20, query.Limit);
        Assert.Equal(40, query.Offset);
        Assert.Equal(AuditEventSortField.Actor, query.SortField);
        Assert.False(query.SortDescending);
    }

    [Fact]
    public void TryParseListQuery_BlankFiltersBecomeNull()
    {
        var valid = AuditApiMapper.TryParseListQuery(
            " ",
            "",
            "  ",
            null,
            "\t",
            " ",
            null,
            null,
            null,
            out var query,
            out var errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Null(query!.From);
        Assert.Null(query.To);
        Assert.Null(query.Actor);
        Assert.Null(query.Action);
        Assert.Null(query.Resource);
        Assert.Null(query.Outcome);
    }

    [Fact]
    public void TryParseListQuery_ReportsAllInvalidParameters()
    {
        var valid = AuditApiMapper.TryParseListQuery(
            "not-a-date",
            "also-bad",
            null,
            null,
            null,
            "sideways",
            "0",
            "201",
            "unknown",
            out var query,
            out var errors);

        Assert.False(valid);
        Assert.Null(query);
        Assert.Equal(6, errors.Count);
        Assert.Contains("from must be an ISO-8601 date-time.", errors);
        Assert.Contains("to must be an ISO-8601 date-time.", errors);
        Assert.Contains("outcome must be one of: Success, Failure, Denied.", errors);
        Assert.Contains("sort field 'unknown' is not supported. Supported fields: Timestamp, Id, Actor, Action.", errors);
    }

    [Fact]
    public void TryParseListQuery_RejectsFromLaterThanTo()
    {
        var valid = AuditApiMapper.TryParseListQuery(
            BaseTime.ToString("O"),
            BaseTime.AddMinutes(-1).ToString("O"),
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            out var query,
            out var errors);

        Assert.False(valid);
        Assert.Null(query);
        Assert.Equal(["from must not be later than to."], errors);
    }

    [Theory]
    [InlineData("success", AuditOutcome.Success)]
    [InlineData("FAILURE", AuditOutcome.Failure)]
    [InlineData("Denied", AuditOutcome.Denied)]
    public void TryParseListQuery_ParsesOutcomeCaseInsensitively(string outcome, AuditOutcome expected)
    {
        var valid = AuditApiMapper.TryParseListQuery(
            null,
            null,
            null,
            null,
            null,
            outcome,
            null,
            null,
            null,
            out var query,
            out var errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal(expected, query!.Outcome);
    }

    [Fact]
    public void TryParseListQuery_RejectsInvalidSortDirection()
    {
        var valid = AuditApiMapper.TryParseListQuery(
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            "timestamp:sideways",
            out var query,
            out var errors);

        Assert.False(valid);
        Assert.Null(query);
        Assert.Equal(["sort direction must be 'asc' or 'desc'."], errors);
    }

    [Fact]
    public void TryParseListQuery_RejectsInvalidPageAndPageSize()
    {
        var valid = AuditApiMapper.TryParseListQuery(
            null,
            null,
            null,
            null,
            null,
            null,
            "-1",
            "0",
            null,
            out var query,
            out var errors);

        Assert.False(valid);
        Assert.Null(query);
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void ToResponse_MapsRecord()
    {
        var record = new AuditEventRecord(
            Guid.NewGuid(),
            "admin",
            "node.create",
            "node:1",
            BaseTime,
            AuditOutcome.Success);

        var response = AuditApiMapper.ToResponse(record);

        Assert.Equal(record.Id, response.Id);
        Assert.Equal("admin", response.Actor);
        Assert.Equal("node.create", response.Action);
        Assert.Equal("node:1", response.Resource);
        Assert.Equal(BaseTime, response.Timestamp);
        Assert.Equal("Success", response.Outcome);
        Assert.Throws<ArgumentNullException>(() => AuditApiMapper.ToResponse(null!));
    }

    [Fact]
    public void ToPagedResponse_MapsItemsAndPaging()
    {
        var record = new AuditEventRecord(
            Guid.NewGuid(),
            "auditor",
            "auth.login",
            "session",
            BaseTime,
            AuditOutcome.Failure);
        var query = new AuditEventQuery(
            null,
            null,
            null,
            null,
            null,
            null,
            25,
            50);
        var result = new AuditEventQueryResult([record], 120);

        var response = AuditApiMapper.ToPagedResponse(result, query);

        Assert.Equal(3, response.Page);
        Assert.Equal(25, response.PageSize);
        Assert.Equal(120, response.Total);
        Assert.Single(response.Items);
        Assert.Equal(record.Id, response.Items[0].Id);
        Assert.Equal("Failure", response.Items[0].Outcome);
    }

    [Fact]
    public void ToPagedResponse_HandlesEmptyResult()
    {
        var query = new AuditEventQuery(null, null, null, null, null, null, 50, 0);

        var response = AuditApiMapper.ToPagedResponse(new AuditEventQueryResult([], 0), query);

        Assert.Equal(1, response.Page);
        Assert.Equal(50, response.PageSize);
        Assert.Equal(0, response.Total);
        Assert.Empty(response.Items);
        Assert.Throws<ArgumentNullException>(() =>
        {
            AuditApiMapper.ToPagedResponse(null!, query);
        });
        Assert.Throws<ArgumentNullException>(() =>
        {
            AuditApiMapper.ToPagedResponse(new AuditEventQueryResult([], 0), null!);
        });
    }

    [Fact]
    public void AuditApiErrorCodes_ExposeExpectedValues()
    {
        Assert.Equal("AUDIT_QUERY_INVALID", AuditApiErrorCodes.InvalidQuery);
    }
}
