using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.UnitTests.Api;

public sealed class ObjectApiMapperTests
{
    [Fact]
    public void TryParseListQuery_UsesDefaults_WhenParametersOmitted()
    {
        var parsed = ObjectApiMapper.TryParseListQuery(null, (int?)null, (int?)null, out var query, out var errors);

        Assert.True(parsed);
        Assert.Empty(errors);
        Assert.NotNull(query);
        Assert.Null(query!.RoutingStatus);
        Assert.Equal(ObjectApiMapper.DefaultListLimit, query.Limit);
        Assert.Equal(0, query.Offset);
    }

    [Fact]
    public void TryParseListQuery_ParsesRoutingStatusCaseInsensitively()
    {
        var parsed = ObjectApiMapper.TryParseListQuery(" noroute ", 10, 5, out var query, out var errors);

        Assert.True(parsed);
        Assert.Empty(errors);
        Assert.Equal(RoutingStatus.NoRoute, query!.RoutingStatus);
        Assert.Equal(10, query.Limit);
        Assert.Equal(5, query.Offset);
    }

    [Theory]
    [InlineData("unknown", null, null)]
    [InlineData(null, 0, null)]
    [InlineData(null, 201, null)]
    [InlineData(null, null, -1)]
    public void TryParseListQuery_RejectsInvalidInput(string? routingStatus, int? limit, int? offset)
    {
        var parsed = ObjectApiMapper.TryParseListQuery(routingStatus, limit, offset, out var query, out var errors);

        Assert.False(parsed);
        Assert.Null(query);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void TryParseListQuery_StringOverload_ParsesPaginationAndDefaults()
    {
        var parsed = ObjectApiMapper.TryParseListQuery(" noroute ", "10", "5", out var query, out var errors);

        Assert.True(parsed);
        Assert.Empty(errors);
        Assert.Equal(RoutingStatus.NoRoute, query!.RoutingStatus);
        Assert.Equal(10, query.Limit);
        Assert.Equal(5, query.Offset);

        var defaults = ObjectApiMapper.TryParseListQuery(null, " ", null, out var defaultQuery, out var defaultErrors);
        Assert.True(defaults);
        Assert.Empty(defaultErrors);
        Assert.Equal(ObjectApiMapper.DefaultListLimit, defaultQuery!.Limit);
        Assert.Equal(0, defaultQuery.Offset);
    }

    [Theory]
    [InlineData("abc", null)]
    [InlineData(null, "abc")]
    [InlineData("0", null)]
    [InlineData("201", null)]
    [InlineData(null, "-1")]
    public void TryParseListQuery_StringOverload_RejectsInvalidPagination(string? limit, string? offset)
    {
        var parsed = ObjectApiMapper.TryParseListQuery(null, limit, offset, out var query, out var errors);

        Assert.False(parsed);
        Assert.Null(query);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void ToListResponse_MapsItemsAndPagingMetadata()
    {
        var summary = CreateSummary();
        var result = new DicomObjectQueryResult([summary], 7);

        var response = ObjectApiMapper.ToListResponse(result, 10, 5);

        Assert.Equal(7, response.Total);
        Assert.Equal(10, response.Limit);
        Assert.Equal(5, response.Offset);
        var item = Assert.Single(response.Items);
        Assert.Equal(summary.Id, item.Id);
        Assert.Equal("Routed", item.RoutingStatus);
        Assert.Equal("Persisted", item.LocalStorageStatus);
        Assert.Equal("NotArchived", item.ArchiveStatus);
        Assert.Throws<ArgumentNullException>(() => ObjectApiMapper.ToListResponse(null!, 10, 0));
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
