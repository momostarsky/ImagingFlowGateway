using System.Text;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Licensing;

namespace ImagingFlow.Gateway.UnitTests.Licensing;

public sealed class LicenseDocumentParserTests
{
    private const string ValidPayload =
        "{\"license_id\":\"lic-1\",\"customer\":\"ACME\",\"issued_at\":\"2026-01-01T00:00:00Z\","
        + "\"expires_at\":\"2027-01-01T00:00:00Z\",\"features\":[\"ui_branding\",\"ui_branding\"],"
        + "\"max_nodes\":5,\"max_instances\":2}";

    private static readonly string ValidSignature = Convert.ToBase64String(new byte[64]);

    [Fact]
    public void Parse_ValidPayloadWithDuplicateFeature_ReturnsDocumentAndDeduplicatesFeatures()
    {
        var json = Wrap(ValidPayload);

        var result = LicenseDocumentParser.Parse(json);

        Assert.True(result.Success);
        var document = Assert.IsType<LicenseDocument>(result.Document);
        Assert.Equal("lic-1", document.Payload.LicenseId);
        Assert.Equal("ACME", document.Payload.Customer);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), document.Payload.IssuedAt);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), document.Payload.ExpiresAt);
        Assert.Equal(["ui_branding"], document.Payload.Features);
        Assert.Equal(5, document.Payload.MaxNodes);
        Assert.Equal(2, document.Payload.MaxInstances);
        Assert.Null(document.Payload.GracePeriodDays);
        Assert.Equal(Encoding.UTF8.GetBytes(ValidPayload), document.PayloadBytes);
        Assert.Equal(new byte[64], document.Signature);
        Assert.Null(result.FailureCode);
    }

    [Fact]
    public void Parse_WithGracePeriod_ComputesDaysAndSupportsOffsetTimestamps()
    {
        var payload = "{\"license_id\":\"lic-1\",\"customer\":\"ACME\","
            + "\"issued_at\":\"2026-01-01T08:00:00+08:00\","
            + "\"expires_at\":\"2027-01-01T08:00:00+08:00\","
            + "\"features\":[],\"max_nodes\":1,\"max_instances\":1,\"grace_period_days\":0}";

        var result = LicenseDocumentParser.Parse(Wrap(payload));

        Assert.True(result.Success);
        Assert.Equal(0, result.Document!.Payload.GracePeriodDays);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), result.Document.Payload.IssuedAt);
        Assert.Empty(result.Document.Payload.Features);
    }

    [Fact]
    public void Parse_MaximumFeatureList_IsAcceptedAndOverLimitRejected()
    {
        var maxFeatures = Enumerable.Range(0, LicenseDocumentParser.MaxFeatures)
            .Select(index => $"\"feature_{index}\"")
            .ToArray();
        var maxPayload = Payload(features: $"[{string.Join(",", maxFeatures)}]");

        var maxResult = LicenseDocumentParser.Parse(Wrap(maxPayload));

        Assert.True(maxResult.Success);
        Assert.Equal(LicenseDocumentParser.MaxFeatures, maxResult.Document!.Payload.Features.Count);

        var overPayload = Payload(features: $"[{string.Join(",", maxFeatures)} , \"overflow\"]");
        var overResult = LicenseDocumentParser.Parse(Wrap(overPayload));
        Assert.False(overResult.Success);
        Assert.Equal(LicenseFailureCodes.FormatInvalid, overResult.FailureCode);
    }

    [Fact]
    public void Parse_NullOrMalformedRoot_ReturnsFormatInvalid()
    {
        var invalidRoots = new[]
        {
            null,
            "",
            "   ",
            "{",
            "[]",
            "{}",
            $"{{\"payload\":{ValidPayload}}}",
            $"{{\"signature\":\"{ValidSignature}\"}}",
            $"{{\"payload\":{ValidPayload},\"signature\":123}}",
            $"{{\"payload\":[1],\"signature\":\"{ValidSignature}\"}}",
            $"{{\"payload\":{ValidPayload},\"signature\":\"{ValidSignature}\",\"extra\":true}}",
            $"{{\"payload\":{ValidPayload},\"payload\":{ValidPayload},\"signature\":\"{ValidSignature}\"}}",
            $"{{\"payload\":{ValidPayload},\"signature\":\"{ValidSignature}\",\"signature\":\"{ValidSignature}\"}}",
        };

        foreach (var json in invalidRoots)
        {
            var result = LicenseDocumentParser.Parse(json);
            Assert.False(result.Success);
            Assert.Equal(LicenseFailureCodes.FormatInvalid, result.FailureCode);
            Assert.Null(result.Document);
        }
    }

    [Theory]
    [InlineData("{\"customer\":\"ACME\",\"issued_at\":\"2026-01-01T00:00:00Z\",\"expires_at\":\"2027-01-01T00:00:00Z\",\"features\":[],\"max_nodes\":1,\"max_instances\":1}")]
    [InlineData("{\"license_id\":\"lic-1\",\"issued_at\":\"2026-01-01T00:00:00Z\",\"expires_at\":\"2027-01-01T00:00:00Z\",\"features\":[],\"max_nodes\":1,\"max_instances\":1}")]
    [InlineData("{\"license_id\":\"lic-1\",\"customer\":\"ACME\",\"expires_at\":\"2027-01-01T00:00:00Z\",\"features\":[],\"max_nodes\":1,\"max_instances\":1}")]
    [InlineData("{\"license_id\":\"lic-1\",\"customer\":\"ACME\",\"issued_at\":\"2026-01-01T00:00:00Z\",\"features\":[],\"max_nodes\":1,\"max_instances\":1}")]
    [InlineData("{\"license_id\":\"lic-1\",\"customer\":\"ACME\",\"issued_at\":\"2026-01-01T00:00:00Z\",\"expires_at\":\"2027-01-01T00:00:00Z\",\"max_nodes\":1,\"max_instances\":1}")]
    [InlineData("{\"license_id\":\"lic-1\",\"customer\":\"ACME\",\"issued_at\":\"2026-01-01T00:00:00Z\",\"expires_at\":\"2027-01-01T00:00:00Z\",\"features\":[],\"max_instances\":1}")]
    [InlineData("{\"license_id\":\"lic-1\",\"customer\":\"ACME\",\"issued_at\":\"2026-01-01T00:00:00Z\",\"expires_at\":\"2027-01-01T00:00:00Z\",\"features\":[],\"max_nodes\":1}")]
    public void Parse_MissingRequiredPayloadField_ReturnsFormatInvalid(string payload)
    {
        AssertInvalidPayload(payload);
    }

    [Fact]
    public void Parse_InvalidFieldValues_ReturnsFormatInvalid()
    {
        var invalidPayloads = new[]
        {
            Payload(licenseId: "\" \""),
            Payload(licenseId: JsonSerializer.Serialize(new string('a', 129))),
            Payload(licenseId: "123"),
            Payload(customer: "\"\\t\""),
            Payload(customer: JsonSerializer.Serialize(new string('c', 257))),
            Payload(customer: "null"),
            Payload(issuedAt: "123"),
            Payload(issuedAt: "\"not-a-date\""),
            Payload(issuedAt: JsonSerializer.Serialize(new string('i', 65))),
            Payload(expiresAt: "\"not-a-date\""),
            Payload(features: "\"ui_branding\""),
            Payload(features: "[123]"),
            Payload(features: "[\" \"]"),
            Payload(features: "[null]"),
            Payload(features: $"[{JsonSerializer.Serialize(new string('f', 65))}]"),
            Payload(maxNodes: "0"),
            Payload(maxNodes: "-1"),
            Payload(maxNodes: "1000001"),
            Payload(maxNodes: "5.5"),
            Payload(maxNodes: "\"5\""),
            Payload(maxInstances: "0"),
            Payload(maxInstances: "1000001"),
            Payload(maxInstances: "null"),
            Payload(gracePeriodDays: "-1"),
            Payload(gracePeriodDays: "366"),
            Payload(gracePeriodDays: "\"30\""),
            "{" + $"\"license_id\":\"lic-1\",\"customer\":\"ACME\",\"issued_at\":\"2026-01-01T00:00:00Z\","
                + "\"expires_at\":\"2027-01-01T00:00:00Z\",\"features\":[],\"max_nodes\":1,\"max_instances\":1,"
                + "\"license_id\":\"lic-2\""
                + "}",
            "{" + $"\"license_id\":\"lic-1\",\"customer\":\"ACME\",\"issued_at\":\"2026-01-01T00:00:00Z\","
                + "\"expires_at\":\"2027-01-01T00:00:00Z\",\"features\":[],\"max_nodes\":1,\"max_instances\":1,"
                + "\"unknown\":true"
                + "}",
            Payload(issuedAt: "\"2026-01-01T00:00:00Z\"", expiresAt: "\"2026-01-01T00:00:00Z\""),
            Payload(issuedAt: "\"2026-06-01T00:00:00Z\"", expiresAt: "\"2026-01-01T00:00:00Z\""),
        };

        foreach (var payload in invalidPayloads)
        {
            AssertInvalidPayload(payload);
        }
    }

    [Fact]
    public void Parse_InvalidSignature_ReturnsFormatInvalid()
    {
        var invalidSignatures = new[]
        {
            "not-base64",
            Convert.ToBase64String(new byte[63]),
            Convert.ToBase64String(new byte[65]),
        };

        foreach (var signature in invalidSignatures)
        {
            var json = $"{{\"payload\":{ValidPayload},\"signature\":\"{signature}\"}}";
            var result = LicenseDocumentParser.Parse(json);
            Assert.False(result.Success);
            Assert.Equal(LicenseFailureCodes.FormatInvalid, result.FailureCode);
        }

        var blankSignature = LicenseDocumentParser.Parse(
            $"{{\"payload\":{ValidPayload},\"signature\":\" \"}}");
        Assert.False(blankSignature.Success);
        Assert.Equal(LicenseFailureCodes.FormatInvalid, blankSignature.FailureCode);
    }

    private static void AssertInvalidPayload(string payload)
    {
        var result = LicenseDocumentParser.Parse(Wrap(payload));
        Assert.False(result.Success);
        Assert.Equal(LicenseFailureCodes.FormatInvalid, result.FailureCode);
    }

    private static string Wrap(string payload) =>
        $"{{\"payload\":{payload},\"signature\":\"{ValidSignature}\"}}";

    private static string Payload(
        string licenseId = "\"lic-1\"",
        string customer = "\"ACME\"",
        string issuedAt = "\"2026-01-01T00:00:00Z\"",
        string expiresAt = "\"2027-01-01T00:00:00Z\"",
        string features = "[]",
        string maxNodes = "1",
        string maxInstances = "1",
        string? gracePeriodDays = null)
    {
        var grace = gracePeriodDays is null ? string.Empty : $",\"grace_period_days\":{gracePeriodDays}";
        return $"{{\"license_id\":{licenseId},\"customer\":{customer},"
            + $"\"issued_at\":{issuedAt},\"expires_at\":{expiresAt},"
            + $"\"features\":{features},\"max_nodes\":{maxNodes},\"max_instances\":{maxInstances}{grace}}}";
    }
}
