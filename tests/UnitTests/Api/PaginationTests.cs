using System.Globalization;
using ImagingFlow.Gateway.Api;

namespace ImagingFlow.Gateway.UnitTests.Api;

public sealed class PaginationTests
{
    [Fact]
    public void TryParse_AppliesDefaults_WhenParametersMissing()
    {
        var errors = new List<string>();

        var valid = Pagination.TryParse(null, "  ", errors, out var page, out var pageSize);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal(1, page);
        Assert.Equal(50, pageSize);
    }

    [Fact]
    public void TryParse_TrimsAndParsesValidValues()
    {
        var errors = new List<string>();

        var valid = Pagination.TryParse(" 3 ", "200", errors, out var page, out var pageSize);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal(3, page);
        Assert.Equal(200, pageSize);
        Assert.Equal(400, new PageRequest(page, pageSize).Offset);
    }

    [Theory]
    [InlineData("abc", null, "page must be an integer.")]
    [InlineData("0", null, "page must be greater than or equal to 1.")]
    [InlineData("-1", null, "page must be greater than or equal to 1.")]
    [InlineData(null, "abc", "pageSize must be an integer.")]
    [InlineData(null, "0", "pageSize must be between 1 and 200.")]
    [InlineData(null, "-2", "pageSize must be between 1 and 200.")]
    [InlineData(null, "201", "pageSize must be between 1 and 200.")]
    public void TryParse_ReportsInvalidValues(string? page, string? pageSize, string expectedError)
    {
        var errors = new List<string>();

        var valid = Pagination.TryParse(page, pageSize, errors, out _, out _);

        Assert.False(valid);
        Assert.Contains(expectedError, errors);
    }

    [Fact]
    public void TryParse_ReportsAllInvalidValues_AndKeepsDefaults()
    {
        var errors = new List<string>();

        var valid = Pagination.TryParse("x", "500", errors, out var page, out var pageSize);

        Assert.False(valid);
        Assert.Equal(2, errors.Count);
        Assert.Equal(1, page);
        Assert.Equal(50, pageSize);
    }

    [Fact]
    public void TryParse_RejectsPageWhoseOffsetOverflows()
    {
        var errors = new List<string>();

        var valid = Pagination.TryParse(
            int.MaxValue.ToString(CultureInfo.InvariantCulture),
            "2",
            errors,
            out _,
            out _);

        Assert.False(valid);
        Assert.Equal(["page is too large for the requested pageSize."], errors);
    }

    [Fact]
    public void TryParse_NullErrors_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Pagination.TryParse(null, null, null!, out _, out _));
    }

    [Fact]
    public void TryParseSort_AppliesDefaults_WhenMissing()
    {
        var valid = Pagination.TryParseSort(
            " ",
            NodeSortField.Name,
            defaultDescending: false,
            out var field,
            out var descending,
            out var error);

        Assert.True(valid);
        Assert.Null(error);
        Assert.Equal(NodeSortField.Name, field);
        Assert.False(descending);
    }

    [Theory]
    [InlineData("aeTitle", NodeSortField.AeTitle, false)]
    [InlineData("AETITLE:desc", NodeSortField.AeTitle, true)]
    [InlineData("id:ASC", NodeSortField.Id, false)]
    [InlineData("name: desc ", NodeSortField.Name, true)]
    public void TryParseSort_ParsesFieldAndDirection(
        string sort,
        NodeSortField expectedField,
        bool expectedDescending)
    {
        var valid = Pagination.TryParseSort(
            sort,
            NodeSortField.Name,
            defaultDescending: false,
            out var field,
            out var descending,
            out var error);

        Assert.True(valid);
        Assert.Null(error);
        Assert.Equal(expectedField, field);
        Assert.Equal(expectedDescending, descending);
    }

    [Theory]
    [InlineData("unknown", "sort field 'unknown' is not supported. Supported fields: Name, Id, AeTitle.")]
    [InlineData("name:sideways", "sort direction must be 'asc' or 'desc'.")]
    [InlineData("name:", "sort direction must be 'asc' or 'desc'.")]
    [InlineData(":", "sort must be in the form 'field[:asc|desc]'.")]
    [InlineData("name:asc:extra", "sort must be in the form 'field[:asc|desc]'.")]
    public void TryParseSort_ReportsInvalidSort(string sort, string expectedError)
    {
        var valid = Pagination.TryParseSort(
            sort,
            NodeSortField.Name,
            defaultDescending: false,
            out var field,
            out var descending,
            out var error);

        Assert.False(valid);
        Assert.Equal(expectedError, error);
        Assert.Equal(NodeSortField.Name, field);
        Assert.False(descending);
    }

    [Fact]
    public void Slice_ReturnsRequestedPageAndTotal()
    {
        var source = new[] { 1, 2, 3, 4, 5 };

        var page = Pagination.Slice(source, 2, 2, item => item * 10);

        Assert.Equal(2, page.Page);
        Assert.Equal(2, page.PageSize);
        Assert.Equal(5, page.Total);
        Assert.Equal([30, 40], page.Items);
    }

    [Fact]
    public void Slice_ReturnsEmptyItems_WhenPageBeyondEnd()
    {
        var source = new[] { 1, 2 };

        var page = Pagination.Slice(source, 5, 10, item => item);

        Assert.Equal(5, page.Page);
        Assert.Equal(10, page.PageSize);
        Assert.Equal(2, page.Total);
        Assert.Empty(page.Items);
    }

    [Fact]
    public void Slice_HandlesEmptySource()
    {
        var page = Pagination.Slice(Array.Empty<int>(), 1, 50, item => item);

        Assert.Equal(1, page.Page);
        Assert.Equal(50, page.PageSize);
        Assert.Equal(0, page.Total);
        Assert.Empty(page.Items);
    }

    [Fact]
    public void Slice_ValidatesArguments()
    {
        Assert.Throws<ArgumentNullException>(
            () => Pagination.Slice<int, int>(null!, 1, 10, item => item));
        var source = new[] { 1 };
        Assert.Throws<ArgumentNullException>(
            () => Pagination.Slice<int, int>(source, 1, 10, null!));
    }
}
