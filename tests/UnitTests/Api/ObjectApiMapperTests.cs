using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.UnitTests.Api;

public sealed class ObjectApiMapperTests
{
    [Fact]
    public void TryParseListQuery_UsesDefaults_WhenParametersOmitted()
    {
        var parsed = ObjectApiMapper.TryParseListQuery(null, null, null, null, out var query, out var errors);

        Assert.True(parsed);
        Assert.Empty(errors);
        Assert.NotNull(query);
        Assert.Null(query!.RoutingStatus);
        Assert.Equal(ObjectApiMapper.DefaultListLimit, query.Limit);
        Assert.Equal(0, query.Offset);
        Assert.Equal(DicomObjectSortField.ReceivedAt, query.SortField);
        Assert.True(query.SortDescending);
    }

    [Fact]
    public void TryParseListQuery_ParsesRoutingStatusAndPagination()
    {
        var parsed = ObjectApiMapper.TryParseListQuery(" noroute ", "2", "10", null, out var query, out var errors);

        Assert.True(parsed);
        Assert.Empty(errors);
        Assert.Equal(RoutingStatus.NoRoute, query!.RoutingStatus);
        Assert.Equal(10, query.Limit);
        Assert.Equal(10, query.Offset);
    }

    [Fact]
    public void TryParseListQuery_ParsesSortFieldAndDirection()
    {
        var parsed = ObjectApiMapper.TryParseListQuery(null, null, null, "sizeBytes:asc", out var query, out var errors);

        Assert.True(parsed);
        Assert.Empty(errors);
        Assert.Equal(DicomObjectSortField.SizeBytes, query!.SortField);
        Assert.False(query.SortDescending);
    }

    [Theory]
    [InlineData("unknown", null, null, null)]
    [InlineData(null, "0", null, null)]
    [InlineData(null, null, "0", null)]
    [InlineData(null, null, "201", null)]
    [InlineData(null, null, "abc", null)]
    [InlineData(null, null, null, "unknown")]
    [InlineData(null, null, null, "receivedAt:sideways")]
    [InlineData(null, null, null, "receivedAt:asc:extra")]
    public void TryParseListQuery_RejectsInvalidInput(
        string? routingStatus,
        string? page,
        string? pageSize,
        string? sort)
    {
        var parsed = ObjectApiMapper.TryParseListQuery(routingStatus, page, pageSize, sort, out var query, out var errors);

        Assert.False(parsed);
        Assert.Null(query);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void ToPagedResponse_MapsItemsAndPagingMetadata()
    {
        var summary = CreateSummary();
        var result = new DicomObjectQueryResult([summary], 7);
        var query = new DicomObjectQuery(null, 10, 20);

        var response = ObjectApiMapper.ToPagedResponse(result, query);

        Assert.Equal(7, response.Total);
        Assert.Equal(3, response.Page);
        Assert.Equal(10, response.PageSize);
        var item = Assert.Single(response.Items);
        Assert.Equal(summary.Id, item.Id);
        Assert.Equal("Routed", item.RoutingStatus);
        Assert.Equal("Persisted", item.LocalStorageStatus);
        Assert.Equal("NotArchived", item.ArchiveStatus);
        Assert.Throws<ArgumentNullException>(() => ObjectApiMapper.ToPagedResponse(null!, query));
        Assert.Throws<ArgumentNullException>(() => ObjectApiMapper.ToPagedResponse(result, null!));
    }

    [Fact]
    public void ToPagedResponse_MapsEmptyResult()
    {
        var query = new DicomObjectQuery(null, ObjectApiMapper.DefaultListLimit, 0);

        var response = ObjectApiMapper.ToPagedResponse(new DicomObjectQueryResult([], 0), query);

        Assert.Equal(0, response.Total);
        Assert.Equal(1, response.Page);
        Assert.Equal(ObjectApiMapper.DefaultListLimit, response.PageSize);
        Assert.Empty(response.Items);
    }

    [Fact]
    public void ToSummaryResponse_MapsNullableStatuses()
    {
        var summary = CreateSummary() with
        {
            RoutingStatus = RoutingStatus.NoRoute,
            RouteRuleId = null,
            LocalStorageStatus = null,
            ArchiveStatus = null,
            JobCount = 0,
        };

        var response = ObjectApiMapper.ToSummaryResponse(summary);

        Assert.Equal("NoRoute", response.RoutingStatus);
        Assert.Null(response.RouteRuleId);
        Assert.Null(response.LocalStorageStatus);
        Assert.Null(response.ArchiveStatus);
        Assert.Equal(0, response.JobCount);
        Assert.Throws<ArgumentNullException>(() => ObjectApiMapper.ToSummaryResponse(null!));
    }

    private static DicomObjectSummary CreateSummary() => new(
        Guid.NewGuid(),
        "1.2.3.4",
        "1.2.840.10008.5.1.4.1.1.7",
        "1.2.3",
        "1.2.3.1",
        "CT",
        1024,
        "ABCDEF",
        "SCU",
        DateTimeOffset.UnixEpoch,
        RoutingStatus.Routed,
        Guid.NewGuid(),
        LocalStorageStatus.Persisted,
        ArchiveStatus.NotArchived,
        2);
}
