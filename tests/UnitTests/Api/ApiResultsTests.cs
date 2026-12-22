using ImagingFlow.Gateway.Api;

namespace ImagingFlow.Gateway.UnitTests.Api;

public sealed class ApiResultsTests
{
    [Fact]
    public void Error_CreatesResponseWithEmptyDetailsByDefault()
    {
        var error = ApiResults.Error("CODE", "message");

        Assert.Equal("CODE", error.Code);
        Assert.Equal("message", error.Message);
        Assert.Empty(error.Details);
    }

    [Fact]
    public void Error_KeepsProvidedDetails()
    {
        var details = new[] { "page must be an integer." };

        var error = ApiResults.Error(ApiErrorCodes.InvalidQuery, "bad query", details);

        Assert.Equal("QUERY_INVALID", error.Code);
        Assert.Equal("bad query", error.Message);
        Assert.Same(details, error.Details);
    }

    [Fact]
    public void Paged_CreatesResponse()
    {
        var items = new[] { 1, 2 };

        var response = ApiResults.Paged(items, 2, 10, 15);

        Assert.Equal(items, response.Items);
        Assert.Equal(2, response.Page);
        Assert.Equal(10, response.PageSize);
        Assert.Equal(15, response.Total);
    }

    [Fact]
    public void PagedFromOffset_DerivesPageFromOffset()
    {
        var items = new[] { "a" };
        var response = ApiResults.PagedFromOffset(items, 25, 50, 120);

        Assert.Equal(3, response.Page);
        Assert.Equal(25, response.PageSize);
        Assert.Equal(120, response.Total);
        Assert.Equal(items, response.Items);
    }

    [Fact]
    public void PagedFromOffset_FirstPage_WhenOffsetZero()
    {
        var response = ApiResults.PagedFromOffset(Array.Empty<string>(), 50, 0, 0);

        Assert.Equal(1, response.Page);
        Assert.Equal(50, response.PageSize);
        Assert.Equal(0, response.Total);
    }

    [Fact]
    public void ApiErrorCodes_ExposeExpectedValues()
    {
        Assert.Equal("VALIDATION_FAILED", ApiErrorCodes.ValidationFailed);
        Assert.Equal("QUERY_INVALID", ApiErrorCodes.InvalidQuery);
    }
}
