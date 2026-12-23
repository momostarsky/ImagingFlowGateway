using System.Diagnostics;
using System.Text.Json.Nodes;

namespace ImagingFlow.Gateway.IntegrationTests.Security;

public sealed class SecurityBaselineIntegrationTests
{
    private static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "ImagingFlowGateway.sln")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            throw new InvalidOperationException("Unable to locate repository root from test output directory.");
        }
    }

    [Fact]
    public async Task CheckVulnerabilitiesScript_OnRepository_ShouldPassAndProduceReports()
    {
        var tempOutput = Path.Combine(Path.GetTempPath(), $"ifg-m4b-t5-security-{Guid.NewGuid():N}");
        try
        {
            var riskFile = Path.Combine(RepositoryRoot, "docs", "security-risks.md");
            var result = await RunBashAsync(
                Path.Combine(RepositoryRoot, "scripts", "ci", "check-vulnerabilities.sh"),
                "--risk-file", riskFile,
                "--output-dir", tempOutput);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("violations=0", result.StdOut, StringComparison.Ordinal);

            var reportPath = Path.Combine(tempOutput, "security-baseline-report.json");
            var vulnerabilityPath = Path.Combine(tempOutput, "vulnerability-report.json");
            var deprecationPath = Path.Combine(tempOutput, "deprecation-report.json");
            var summaryPath = Path.Combine(tempOutput, "security-baseline-summary.md");
            Assert.True(File.Exists(reportPath));
            Assert.True(File.Exists(vulnerabilityPath));
            Assert.True(File.Exists(deprecationPath));
            Assert.True(File.Exists(summaryPath));

            var report = JsonNode.Parse(File.ReadAllText(reportPath))!;
            Assert.True(report["summary"]!["projectsScanned"]!.GetValue<int>() > 0);
            Assert.Equal(0, report["summary"]!["violations"]!.GetValue<int>());
            Assert.Equal(0, report["summary"]!["vulnerabilityFindings"]!.GetValue<int>());
            Assert.NotNull(report["summary"]!["deprecatedPackages"]);
            var summary = File.ReadAllText(summaryPath);
            Assert.Contains("Violations: 0", summary, StringComparison.Ordinal);
            Assert.Contains("xunit", summary, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempOutput))
            {
                Directory.Delete(tempOutput, recursive: true);
            }
        }
    }

    [Fact]
    public async Task GenerateLicensesScript_OnRepository_ShouldMatchCommittedList()
    {
        var result = await RunBashAsync(
            Path.Combine(RepositoryRoot, "scripts", "ci", "generate-licenses.sh"),
            "--check");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Dependency license list is up to date", result.StdOut, StringComparison.Ordinal);
    }

    private static async Task<ScriptResult> RunBashAsync(string scriptPath, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "/bin/bash",
            WorkingDirectory = RepositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(scriptPath);
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        Assert.True(process.Start(), $"Failed to start {scriptPath}");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await process.WaitForExitAsync(timeout.Token);
        return new ScriptResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    private sealed record ScriptResult(int ExitCode, string StdOut, string StdErr);
}
