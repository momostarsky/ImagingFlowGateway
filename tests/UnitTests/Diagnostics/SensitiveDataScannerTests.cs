using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Diagnostics;

namespace ImagingFlow.Gateway.UnitTests.Diagnostics;

public sealed class SensitiveDataScannerTests
{
    [Theory]
    [InlineData("Patient DOE^JOHN^M transferred.", SensitiveCategories.Phi)]
    [InlineData("ssn=123-45-6789", SensitiveCategories.Phi)]
    [InlineData("accessionNumber=ACC-2026-001", SensitiveCategories.Phi)]
    [InlineData("study 1.2.840.10008.5.1.4.1.1.7 stored", SensitiveCategories.DicomUid)]
    [InlineData("uid 2.25.12345678901234567890 exists", SensitiveCategories.DicomUid)]
    [InlineData("token ifg_ABCD1234_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa leaked", SensitiveCategories.TokenOrSecret)]
    [InlineData("Authorization: Bearer abcDEF123456", SensitiveCategories.TokenOrSecret)]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abcdefgh", SensitiveCategories.TokenOrSecret)]
    [InlineData("password=SuperSecret!", SensitiveCategories.TokenOrSecret)]
    [InlineData("-----BEGIN PRIVATE KEY-----", SensitiveCategories.PrivateKey)]
    [InlineData("Host=db.internal;Database=gateway;Username=gw;Password=Secret", SensitiveCategories.ConnectionString)]
    [InlineData("postgres://gw:secret@db.internal:5432/gateway", SensitiveCategories.ConnectionString)]
    public void ScanText_SensitivePattern_ReportsCategoryWithoutEchoingRawValue(string text, string expectedCategory)
    {
        var findings = SensitiveDataScanner.ScanText("sample.txt", text);

        var finding = Assert.Single(findings, item => item.Category == expectedCategory);
        Assert.Equal("sample.txt", finding.File);
        var rendered = string.Join("|", findings.Select(item => $"{item.File}:{item.Category}"));
        Assert.DoesNotContain("DOE^JOHN", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("123-45-6789", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("SuperSecret", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void ScanText_JsonSensitivePropertyNames_ReportsCategoriesWithoutValues()
    {
        const string json =
            """
            {
              "patientName": "DOE^JOHN",
              "accessionNumber": "ACC-1",
              "studyInstanceUid": "2.25.1234567890123456",
              "access_token": "abc",
              "privateKey": "hidden",
              "connectionString": "Host=db;Password=p"
            }
            """;

        var findings = SensitiveDataScanner.ScanText("payload.json", json);

        Assert.Contains(findings, item => item.Category == SensitiveCategories.Phi);
        Assert.Contains(findings, item => item.Category == SensitiveCategories.DicomUid);
        Assert.Contains(findings, item => item.Category == SensitiveCategories.TokenOrSecret);
        Assert.Contains(findings, item => item.Category == SensitiveCategories.PrivateKey);
        Assert.Contains(findings, item => item.Category == SensitiveCategories.ConnectionString);
        Assert.All(findings, item => Assert.Equal("payload.json", item.File));
        var rendered = string.Join("|", findings.Select(item => $"{item.File}:{item.Category}"));
        Assert.DoesNotContain("DOE^JOHN", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("ACC-1", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void ScanText_CleanBundleLikeJson_ReturnsNoFindings()
    {
        const string json =
            """
            {
              "serviceName": "ImagingFlow Gateway API",
              "applicationVersion": "1.2.3",
              "listenUrl": "http://127.0.0.1:5080",
              "runtimeVersion": "10.0.0",
              "entries": [
                { "key": "Database:ConnectionString", "isSet": true, "value": null },
                { "key": "Security:Https:CertificatePassword", "isSet": true, "value": null },
                { "key": "Auth:BootstrapAdminPasswordHash", "isSet": true, "value": null },
                { "key": "Gateway:EnvironmentName", "isSet": true, "value": "Production" }
              ],
              "errorCodes": { "GW_RETRY_EXHAUSTED": 3 }
            }
            """;

        var findings = SensitiveDataScanner.ScanText("bundle.json", json);

        Assert.Empty(findings);
    }

    [Fact]
    public void ScanFileBytes_DetectsSensitiveContentFromBytes()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("log line DOE^JOHN");
        var findings = SensitiveDataScanner.ScanFileBytes("logs/log-001.log", bytes);

        var finding = Assert.Single(findings);
        Assert.Equal("logs/log-001.log", finding.File);
        Assert.Equal(SensitiveCategories.Phi, finding.Category);
    }

    [Fact]
    public void ScanText_InvalidArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => SensitiveDataScanner.ScanText(null!, "x"));
        Assert.Throws<ArgumentException>(() => SensitiveDataScanner.ScanText("", "x"));
        Assert.Throws<ArgumentNullException>(() => SensitiveDataScanner.ScanText("file.txt", null!));
    }

    [Fact]
    public void Merge_DeduplicatesAndSortsFindings()
    {
        var merged = SensitiveDataScanner.Merge(
        [
            [
                new DiagnosticsBlockedFinding("b.json", SensitiveCategories.Phi),
                new DiagnosticsBlockedFinding("a.json", SensitiveCategories.DicomUid),
            ],
            [
                new DiagnosticsBlockedFinding("b.json", SensitiveCategories.Phi),
                new DiagnosticsBlockedFinding("a.json", SensitiveCategories.Phi),
            ],
        ]);

        Assert.Equal(
            [
                new DiagnosticsBlockedFinding("a.json", SensitiveCategories.DicomUid),
                new DiagnosticsBlockedFinding("a.json", SensitiveCategories.Phi),
                new DiagnosticsBlockedFinding("b.json", SensitiveCategories.Phi),
            ],
            merged);
    }
}
