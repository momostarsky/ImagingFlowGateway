using ImagingFlow.Gateway.Core.Configuration;

namespace ImagingFlow.Gateway.UnitTests.Configuration;

public sealed class DatabaseOptionsTests
{
    [Fact]
    public void Validate_ReturnsNoErrors_WhenConnectionStringProvided()
    {
        var options = new DatabaseOptions
        {
            ConnectionString = "Host=localhost;Database=imagingflow_gateway;Username=imagingflow;Password=secret",
        };

        var errors = DatabaseOptionsValidator.Validate(options);

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void Validate_ReturnsError_WhenConnectionStringBlank(string connectionString)
    {
        var options = new DatabaseOptions { ConnectionString = connectionString };

        var errors = DatabaseOptionsValidator.Validate(options);

        var error = Assert.Single(errors);
        Assert.Contains("ConnectionString", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_ThrowsForNullOptions()
    {
        Assert.Throws<ArgumentNullException>(() => DatabaseOptionsValidator.Validate(null!));
    }
}
