using System.Text.Json;
using ImagingFlow.Gateway.Diagnostics;

namespace ImagingFlow.Gateway.UnitTests.Diagnostics;

public sealed class LogSummaryExporterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Export_SummarizesLevelsAndErrorCodesWithoutRawMessages()
    {
        var root = CreateTempDirectory("log-summary");
        try
        {
            var logs = Directory.CreateDirectory(Path.Combine(root, "logs")).FullName;
            File.WriteAllLines(
                Path.Combine(logs, "gateway.log"),
                [
                    $$"""{"timestamp":"{{Now.AddMinutes(-1):O}}","level":"Warning","message":"patient DOE^JOHN","errorCode":"GW_TIMEOUT"}""",
                    $$"""{"timestamp":"{{Now.AddMinutes(-2):O}}","level":"error","message":"token leaked","errorCode":"bad-code"}""",
                    $$"""{"timestamp":"{{Now.AddHours(-30):O}}","level":"info","message":"old","errorCode":"GW_OLD"}""",
                    "2026-12-23 [error] delivery failed errorCode=GW_DELIVERY_FAILED",
                    "plain debug line",
                    string.Empty,
                ]);

            var result = LogSummaryExporter.Export(logs, Now, CancellationToken.None);

            Assert.Equal(Now.AddHours(-24), result.WindowStart);
            Assert.Equal(Now, result.WindowEnd);
            Assert.Equal(1, result.SourceFileCount);
            Assert.Equal(4, result.TotalEntries);
            Assert.Equal(1, result.Levels["warn"]);
            Assert.Equal(2, result.Levels["error"]);
            Assert.Equal(1, result.Levels["debug"]);
            Assert.Equal(0, result.Levels["unknown"]);
            Assert.Equal(1, result.ErrorCodes["GW_TIMEOUT"]);
            Assert.Equal(1, result.ErrorCodes["GW_DELIVERY_FAILED"]);
            Assert.DoesNotContain("bad-code", result.ErrorCodes.Keys);
            Assert.DoesNotContain("GW_OLD", result.ErrorCodes.Keys);

            var finding = Assert.Single(result.RawFindings);
            Assert.Equal("logs/log-001.log", finding.File);
            Assert.Equal(SensitiveCategories.Phi, finding.Category);

            var serialized = JsonSerializer.Serialize(result);
            Assert.DoesNotContain("DOE^JOHN", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("token leaked", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("delivery failed", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("gateway.log", serialized, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Export_MissingLogsDirectory_ReturnsEmptySummary()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ifgw-log-missing-{Guid.NewGuid():N}");
        var result = LogSummaryExporter.Export(Path.Combine(root, "logs"), Now, CancellationToken.None);

        Assert.Equal(0, result.SourceFileCount);
        Assert.Equal(0, result.TotalEntries);
        Assert.Empty(result.ErrorCodes);
        Assert.Empty(result.RawFindings);
    }

    [Fact]
    public void Export_MultipleFiles_UsesAnonymousLabelsAndDetectsSecrets()
    {
        var root = CreateTempDirectory("log-summary-secret");
        try
        {
            var logs = Directory.CreateDirectory(Path.Combine(root, "logs")).FullName;
            File.WriteAllText(
                Path.Combine(logs, "alpha.log"),
                "2026-12-23 [error] lookup failed for patientId=12345");
            File.WriteAllText(
                Path.Combine(logs, "beta.log"),
                "2026-12-23 [warn] password=SuperSecret");

            var result = LogSummaryExporter.Export(logs, Now, CancellationToken.None);

            Assert.Equal(2, result.SourceFileCount);
            Assert.Equal(2, result.TotalEntries);
            Assert.Contains(
                result.RawFindings,
                item => item.File == "logs/log-001.log" && item.Category == SensitiveCategories.Phi);
            Assert.Contains(
                result.RawFindings,
                item => item.File == "logs/log-002.log" && item.Category == SensitiveCategories.TokenOrSecret);
            Assert.DoesNotContain(
                result.RawFindings,
                item => item.File.Contains("alpha.log", StringComparison.Ordinal)
                    || item.File.Contains("beta.log", StringComparison.Ordinal));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Export_InvalidArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(
            () => LogSummaryExporter.Export(null!, Now, CancellationToken.None));
    }

    private static string CreateTempDirectory(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
