using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.UnitTests.Api;

public sealed class RouteApiMapperTests
{
    [Fact]
    public void TryMapCreate_RejectsNullRequest()
    {
        var mapped = RouteApiMapper.TryMapCreate(null, out var registration, out var errors);

        Assert.False(mapped);
        Assert.Null(registration);
        Assert.Single(errors);
    }

    [Fact]
    public void TryMapCreate_RequiresPriorityConditionsAndDestinationIds()
    {
        var mapped = RouteApiMapper.TryMapCreate(
            new RouteWriteRequest(null, null, null, null),
            out var registration,
            out var errors);

        Assert.False(mapped);
        Assert.Null(registration);
        Assert.Equal(3, errors.Count);
    }

    [Fact]
    public void TryMapCreate_MapsRequest_AndDefaultsEnabledToTrue()
    {
        var destination = Guid.NewGuid();

        var mapped = RouteApiMapper.TryMapCreate(
            new RouteWriteRequest(5, "{\"modality\":\"CT\"}", [destination], null),
            out var registration,
            out var errors);

        Assert.True(mapped);
        Assert.Empty(errors);
        Assert.NotNull(registration);
        Assert.Equal(5, registration!.Priority);
        Assert.Equal("{\"modality\":\"CT\"}", registration.Conditions);
        Assert.Equal([destination], registration.DestinationIds);
        Assert.True(registration.Enabled);
    }

    [Fact]
    public void TryMapCreate_PreservesEnabledFalse()
    {
        var mapped = RouteApiMapper.TryMapCreate(
            new RouteWriteRequest(5, "{\"modality\":\"CT\"}", [Guid.NewGuid()], false),
            out var registration,
            out _);

        Assert.True(mapped);
        Assert.False(registration!.Enabled);
    }

    [Fact]
    public void TryMapUpdate_RejectsNullRequest()
    {
        var mapped = RouteApiMapper.TryMapUpdate(null, out var update, out var errors);

        Assert.False(mapped);
        Assert.Null(update);
        Assert.Single(errors);
    }

    [Fact]
    public void TryMapUpdate_MapsOnlyProvidedFields()
    {
        var mapped = RouteApiMapper.TryMapUpdate(
            new RouteWriteRequest(null, null, null, false),
            out var update,
            out var errors);

        Assert.True(mapped);
        Assert.Empty(errors);
        Assert.NotNull(update);
        Assert.Null(update!.Priority);
        Assert.Null(update.Conditions);
        Assert.Null(update.DestinationIds);
        Assert.False(update.Enabled);
    }

    [Fact]
    public void ToResponse_MapsRuleDetails()
    {
        var rule = new RouteRuleDetails(Guid.NewGuid(), 2, "{\"default\":true}", [Guid.NewGuid()], true);

        var response = RouteApiMapper.ToResponse(rule);

        Assert.Equal(rule.Id, response.Id);
        Assert.Equal(rule.Priority, response.Priority);
        Assert.Equal(rule.Conditions, response.Conditions);
        Assert.Equal(rule.DestinationIds, response.DestinationIds);
        Assert.True(response.Enabled);
        Assert.Throws<ArgumentNullException>(() => RouteApiMapper.ToResponse(null!));
    }

    [Fact]
    public void ToError_MapsCodeMessageAndErrors()
    {
        var invalid = RouteRuleOperationResult.Invalid(["bad rule"]);

        var error = RouteApiMapper.ToError(invalid);

        Assert.Equal("VALIDATION_FAILED", error.Code);
        Assert.Equal(invalid.ErrorMessage, error.Message);
        Assert.Equal(["bad rule"], error.Details);
        Assert.Throws<ArgumentNullException>(() => RouteApiMapper.ToError(null!));
    }

    [Fact]
    public void ToError_FallsBackToOperationFailed()
    {
        var result = new RouteRuleOperationResult(RouteRuleOperationStatus.Success, null, null, null, []);

        var error = RouteApiMapper.ToError(result);

        Assert.Equal(RouteApiErrorCodes.OperationFailed, error.Code);
        Assert.Equal("The route rule operation failed.", error.Message);
        Assert.Empty(error.Details);
    }

    [Fact]
    public void TryParseListQuery_AppliesDefaults()
    {
        var valid = RouteApiMapper.TryParseListQuery(
            null,
            null,
            null,
            out var request,
            out var sortField,
            out var sortDescending,
            out var errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal(new PageRequest(1, Pagination.DefaultPageSize), request);
        Assert.Equal(RouteSortField.Priority, sortField);
        Assert.False(sortDescending);
    }

    [Fact]
    public void TryParseListQuery_ParsesPageSizeAndSort()
    {
        var valid = RouteApiMapper.TryParseListQuery(
            "3",
            "25",
            "id:asc",
            out var request,
            out var sortField,
            out var sortDescending,
            out var errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal(3, request!.Page);
        Assert.Equal(25, request.PageSize);
        Assert.Equal(RouteSortField.Id, sortField);
        Assert.False(sortDescending);
    }

    [Fact]
    public void TryParseListQuery_ReportsInvalidParameters()
    {
        var valid = RouteApiMapper.TryParseListQuery(
            "-1",
            "500",
            "priority:sideways",
            out var request,
            out _,
            out _,
            out var errors);

        Assert.False(valid);
        Assert.Null(request);
        Assert.Equal(3, errors.Count);
    }

    [Fact]
    public void ToPagedResponse_SortsByPriorityAndTieBreaksById()
    {
        var highId = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var lowId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var rules = new[]
        {
            new RouteRuleDetails(highId, 10, "{}", [Guid.NewGuid()], true),
            new RouteRuleDetails(lowId, 10, "{}", [Guid.NewGuid()], true),
        };

        var response = RouteApiMapper.ToPagedResponse(
            rules,
            new PageRequest(1, 50),
            RouteSortField.Priority,
            sortDescending: false);

        Assert.Equal(2, response.Total);
        Assert.Equal([lowId, highId], response.Items.Select(item => item.Id));
    }

    [Fact]
    public void ToPagedResponse_SupportsDescendingIdSort()
    {
        var first = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var second = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var rules = new[]
        {
            new RouteRuleDetails(first, 1, "{}", [Guid.NewGuid()], true),
            new RouteRuleDetails(second, 2, "{}", [Guid.NewGuid()], true),
        };

        var response = RouteApiMapper.ToPagedResponse(
            rules,
            new PageRequest(1, 50),
            RouteSortField.Id,
            sortDescending: true);

        Assert.Equal([second, first], response.Items.Select(item => item.Id));
    }
}
