using System.Text.Json;
using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Diagnostics;

namespace ImagingFlow.Gateway.UnitTests.Api;

public sealed class DiagnosticsApiMapperTests
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Contract_ExposesPathContentTypeAndErrorCodes()
    {
        Assert.Equal("/api/v1/diagnostics/bundle", DiagnosticsApiContract.Path);
        Assert.Equal("application/zip", DiagnosticsApiContract.ContentType);
        Assert.Equal("DIAGNOSTICS_BUNDLE_BLOCKED", DiagnosticsApiErrorCodes.BundleBlocked);
        Assert.Equal("DIAGNOSTICS_BUNDLE_UNAVAILABLE", DiagnosticsApiErrorCodes.Unavailable);
    }

    [Fact]
    public void ToBlockedResponse_MapsFileAndCategoryOnly()
    {
        var findings = new[]
        {
            new DiagnosticsBlockedFinding("configuration.json", SensitiveCategories.Phi),
            new DiagnosticsBlockedFinding("logs/log-001.log", SensitiveCategories.TokenOrSecret),
        };

        var response = DiagnosticsApiMapper.ToBlockedResponse(findings);

        Assert.Equal(DiagnosticsApiErrorCodes.BundleBlocked, response.Code);
        Assert.Equal(DiagnosticsApiMapper.BlockedMessage, response.Message);
        Assert.Equal(2, response.Findings.Count);
        Assert.Equal("configuration.json", response.Findings[0].File);
        Assert.Equal(SensitiveCategories.Phi, response.Findings[0].Category);
        Assert.Equal("logs/log-001.log", response.Findings[1].File);
        Assert.Equal(SensitiveCategories.TokenOrSecret, response.Findings[1].Category);

        var json = JsonSerializer.Serialize(response, WebJsonOptions);
        Assert.Contains("\"findings\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("DOE^JOHN", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ToBlockedResponse_NullFindings_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => DiagnosticsApiMapper.ToBlockedResponse(null!));
    }
}
