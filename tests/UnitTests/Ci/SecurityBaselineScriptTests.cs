using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ImagingFlow.Gateway.UnitTests.Ci;

public sealed class SecurityBaselineScriptTests
{
    private static string RepositoryRoot => Architecture.RepositoryLayout.Root;

    private static string CheckVulnerabilitiesScriptPath =>
        Path.Combine(RepositoryRoot, "scripts", "ci", "check-vulnerabilities.sh");

    private static string GenerateLicensesScriptPath =>
        Path.Combine(RepositoryRoot, "scripts", "ci", "generate-licenses.sh");

    private static string EmptyScanDocument =>
        """{"projects":[{"path":"src/App/App.csproj","frameworks":[{"framework":"net10.0","topLevelPackages":[],"transitivePackages":[]}]}]}""";

    [Fact]
    public void CheckVulnerabilitiesScript_ShouldExist_AndConfigureNuGetScans()
    {
        Assert.True(File.Exists(CheckVulnerabilitiesScriptPath));
        Assert.True(File.Exists(GenerateLicensesScriptPath));

        var checkScript = File.ReadAllText(CheckVulnerabilitiesScriptPath);
        var licenseScript = File.ReadAllText(GenerateLicensesScriptPath);

        Assert.Contains("set -euo pipefail", checkScript, StringComparison.Ordinal);
        Assert.Contains("--vulnerable --include-transitive --format json", checkScript, StringComparison.Ordinal);
        Assert.Contains("--deprecated --format json", checkScript, StringComparison.Ordinal);
        Assert.Contains("artifacts/security", checkScript, StringComparison.Ordinal);
        Assert.Contains("security-risks:dispositions:begin", checkScript, StringComparison.Ordinal);
        Assert.Contains("set -euo pipefail", licenseScript, StringComparison.Ordinal);
        Assert.Contains("--include-transitive --format json", licenseScript, StringComparison.Ordinal);
        Assert.Contains("--check", licenseScript, StringComparison.Ordinal);
        Assert.Contains("docs/dependency-licenses.md", licenseScript, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckVulnerabilitiesScript_CleanScan_ShouldPassAndWriteReports()
    {
        using var workspace = new TemporaryWorkspace();
        var vulnerablePath = workspace.Write("vulnerable.json", EmptyScanDocument);
        var deprecatedPath = workspace.Write("deprecated.json", EmptyScanDocument);
        var riskPath = workspace.Write("security-risks.md", RiskRegister());
        var outputDir = workspace.PathOf("reports");

        var result = await RunScriptAsync(
            CheckVulnerabilitiesScriptPath,
            "--vulnerable-input", vulnerablePath,
            "--deprecated-input", deprecatedPath,
            "--risk-file", riskPath,
            "--output-dir", outputDir,
            "--today", "2026-12-23");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("violations=0", result.StdOut, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(outputDir, "security-baseline-report.json")));
        Assert.True(File.Exists(Path.Combine(outputDir, "vulnerability-report.json")));
        Assert.True(File.Exists(Path.Combine(outputDir, "deprecation-report.json")));
        Assert.True(File.Exists(Path.Combine(outputDir, "security-baseline-summary.md")));

        var report = ReadJson(Path.Combine(outputDir, "security-baseline-report.json"));
        Assert.Equal(1, report["summary"]!["projectsScanned"]!.GetValue<int>());
        Assert.Equal(0, report["summary"]!["vulnerabilityFindings"]!.GetValue<int>());
        Assert.Equal(0, report["summary"]!["deprecatedPackages"]!.GetValue<int>());
        Assert.Equal(0, report["summary"]!["violations"]!.GetValue<int>());
        var summary = File.ReadAllText(Path.Combine(outputDir, "security-baseline-summary.md"));
        Assert.Contains("Violations: 0", summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckVulnerabilitiesScript_HighVulnerabilityWithoutDisposition_ShouldFail()
    {
        using var workspace = new TemporaryWorkspace();
        var vulnerablePath = workspace.Write(
            "vulnerable.json",
            VulnerabilityDocument("Contoso.Lib", "1.2.3", "High", "https://github.com/advisories/GHSA-1111-2222-3333"));
        var deprecatedPath = workspace.Write("deprecated.json", EmptyScanDocument);
        var riskPath = workspace.Write("security-risks.md", RiskRegister());
        var outputDir = workspace.PathOf("reports");

        var result = await RunScriptAsync(
            CheckVulnerabilitiesScriptPath,
            "--vulnerable-input", vulnerablePath,
            "--deprecated-input", deprecatedPath,
            "--risk-file", riskPath,
            "--output-dir", outputDir,
            "--today", "2026-12-23");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Security baseline violation [vulnerability]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("Contoso.Lib", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("GHSA-1111-2222-3333", result.StdErr, StringComparison.Ordinal);

        var report = ReadJson(Path.Combine(outputDir, "security-baseline-report.json"));
        Assert.Equal(1, report["summary"]!["violations"]!.GetValue<int>());
        Assert.Equal("violation", report["vulnerabilities"]![0]!["status"]!.GetValue<string>());
        Assert.Contains("no active disposition", report["violations"]![0]!["reason"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Critical")]
    [InlineData("Weird")]
    public async Task CheckVulnerabilitiesScript_CriticalOrUnknownSeverity_ShouldFail(string severity)
    {
        using var workspace = new TemporaryWorkspace();
        var vulnerablePath = workspace.Write(
            "vulnerable.json",
            VulnerabilityDocument("Contoso.Lib", "1.2.3", severity, "GHSA-aaaa-bbbb-cccc"));
        var deprecatedPath = workspace.Write("deprecated.json", EmptyScanDocument);
        var riskPath = workspace.Write("security-risks.md", RiskRegister());
        var outputDir = workspace.PathOf("reports");

        var result = await RunScriptAsync(
            CheckVulnerabilitiesScriptPath,
            "--vulnerable-input", vulnerablePath,
            "--deprecated-input", deprecatedPath,
            "--risk-file", riskPath,
            "--output-dir", outputDir,
            "--today", "2026-12-23");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Contoso.Lib", result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckVulnerabilitiesScript_TransitiveHighVulnerability_ShouldFail()
    {
        using var workspace = new TemporaryWorkspace();
        var vulnerablePath = workspace.Write(
            "vulnerable.json",
            VulnerabilityDocument("Transitive.Lib", "3.0.0", "High", "GHSA-dddd-eeee-ffff", transitive: true));
        var deprecatedPath = workspace.Write("deprecated.json", EmptyScanDocument);
        var riskPath = workspace.Write("security-risks.md", RiskRegister());
        var outputDir = workspace.PathOf("reports");

        var result = await RunScriptAsync(
            CheckVulnerabilitiesScriptPath,
            "--vulnerable-input", vulnerablePath,
            "--deprecated-input", deprecatedPath,
            "--risk-file", riskPath,
            "--output-dir", outputDir,
            "--today", "2026-12-23");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Transitive.Lib", result.StdErr, StringComparison.Ordinal);
        var report = ReadJson(Path.Combine(outputDir, "security-baseline-report.json"));
        Assert.Equal("Transitive.Lib", report["vulnerabilities"]![0]!["package"]!.GetValue<string>());
    }

    [Fact]
    public async Task CheckVulnerabilitiesScript_ModerateVulnerability_ShouldWarnWithoutBlocking()
    {
        using var workspace = new TemporaryWorkspace();
        var vulnerablePath = workspace.Write(
            "vulnerable.json",
            VulnerabilityDocument("Contoso.Lib", "1.2.3", "Moderate", "GHSA-5555-6666-7777"));
        var deprecatedPath = workspace.Write("deprecated.json", EmptyScanDocument);
        var riskPath = workspace.Write("security-risks.md", RiskRegister());
        var outputDir = workspace.PathOf("reports");

        var result = await RunScriptAsync(
            CheckVulnerabilitiesScriptPath,
            "--vulnerable-input", vulnerablePath,
            "--deprecated-input", deprecatedPath,
            "--risk-file", riskPath,
            "--output-dir", outputDir,
            "--today", "2026-12-23");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("warnings=1", result.StdOut, StringComparison.Ordinal);
        var report = ReadJson(Path.Combine(outputDir, "security-baseline-report.json"));
        Assert.Equal(1, report["summary"]!["warnings"]!.GetValue<int>());
        Assert.Equal(0, report["summary"]!["violations"]!.GetValue<int>());
        Assert.Equal("warning", report["vulnerabilities"]![0]!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task CheckVulnerabilitiesScript_ActiveDisposition_ShouldWaiveMatchingAdvisory()
    {
        using var workspace = new TemporaryWorkspace();
        var vulnerablePath = workspace.Write(
            "vulnerable.json",
            VulnerabilityDocument("Contoso.Lib", "1.2.3", "High", "https://github.com/advisories/GHSA-1111-2222-3333"));
        var deprecatedPath = workspace.Write("deprecated.json", EmptyScanDocument);
        var riskPath = workspace.Write(
            "security-risks.md",
            RiskRegister("| vulnerability | contoso.* | GHSA-1111-2222-3333 | 临时缓解并跟踪上游修复 | app-team | 2027-01-31 |"));
        var outputDir = workspace.PathOf("reports");

        var result = await RunScriptAsync(
            CheckVulnerabilitiesScriptPath,
            "--vulnerable-input", vulnerablePath,
            "--deprecated-input", deprecatedPath,
            "--risk-file", riskPath,
            "--output-dir", outputDir,
            "--today", "2026-12-23");

        Assert.Equal(0, result.ExitCode);
        var report = ReadJson(Path.Combine(outputDir, "security-baseline-report.json"));
        Assert.Equal(1, report["summary"]!["waived"]!.GetValue<int>());
        Assert.Equal(0, report["summary"]!["violations"]!.GetValue<int>());
        var finding = report["vulnerabilities"]![0]!;
        Assert.Equal("waived", finding["status"]!.GetValue<string>());
        Assert.Equal("app-team", finding["waiver"]!["owner"]!.GetValue<string>());
        Assert.Equal("2027-01-31", finding["waiver"]!["deadline"]!.GetValue<string>());
    }

    [Fact]
    public async Task CheckVulnerabilitiesScript_ExpiredDisposition_ShouldFail()
    {
        using var workspace = new TemporaryWorkspace();
        var vulnerablePath = workspace.Write(
            "vulnerable.json",
            VulnerabilityDocument("Contoso.Lib", "1.2.3", "Critical", "GHSA-1111-2222-3333"));
        var deprecatedPath = workspace.Write("deprecated.json", EmptyScanDocument);
        var riskPath = workspace.Write(
            "security-risks.md",
            RiskRegister("| vulnerability | Contoso.Lib | * | 到期测试 | app-team | 2026-01-01 |"));
        var outputDir = workspace.PathOf("reports");

        var result = await RunScriptAsync(
            CheckVulnerabilitiesScriptPath,
            "--vulnerable-input", vulnerablePath,
            "--deprecated-input", deprecatedPath,
            "--risk-file", riskPath,
            "--output-dir", outputDir,
            "--today", "2026-12-23");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("waiver expired on 2026-01-01", result.StdErr, StringComparison.Ordinal);
        var report = ReadJson(Path.Combine(outputDir, "security-baseline-report.json"));
        Assert.Equal(1, report["summary"]!["violations"]!.GetValue<int>());
        Assert.Contains("waiver expired on 2026-01-01", report["violations"]![0]!["reason"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckVulnerabilitiesScript_DeprecatedPackage_ShouldRequireDisposition()
    {
        using var workspace = new TemporaryWorkspace();
        var vulnerablePath = workspace.Write("vulnerable.json", EmptyScanDocument);
        var deprecatedPath = workspace.Write("deprecated.json", DeprecatedDocument("xunit", "2.9.3", "Legacy"));
        var unwaivedRiskPath = workspace.Write("unwaived-risks.md", RiskRegister());
        var unwaivedOutput = workspace.PathOf("unwaived-reports");

        var blocked = await RunScriptAsync(
            CheckVulnerabilitiesScriptPath,
            "--vulnerable-input", vulnerablePath,
            "--deprecated-input", deprecatedPath,
            "--risk-file", unwaivedRiskPath,
            "--output-dir", unwaivedOutput,
            "--today", "2026-12-23");

        Assert.Equal(1, blocked.ExitCode);
        Assert.Contains("Security baseline violation [deprecated]", blocked.StdErr, StringComparison.Ordinal);
        Assert.Contains("xunit", blocked.StdErr, StringComparison.Ordinal);

        var waivedRiskPath = workspace.Write(
            "waived-risks.md",
            RiskRegister("| deprecated | xunit | Legacy | 测试依赖迁移评估 | platform-team | 2027-06-30 |"));
        var waivedOutput = workspace.PathOf("waived-reports");

        var waived = await RunScriptAsync(
            CheckVulnerabilitiesScriptPath,
            "--vulnerable-input", vulnerablePath,
            "--deprecated-input", deprecatedPath,
            "--risk-file", waivedRiskPath,
            "--output-dir", waivedOutput,
            "--today", "2026-12-23");

        Assert.Equal(0, waived.ExitCode);
        var report = ReadJson(Path.Combine(waivedOutput, "security-baseline-report.json"));
        Assert.Equal(1, report["summary"]!["deprecatedPackages"]!.GetValue<int>());
        Assert.Equal(1, report["summary"]!["waived"]!.GetValue<int>());
        Assert.Equal(0, report["summary"]!["violations"]!.GetValue<int>());
    }

    [Fact]
    public async Task CheckVulnerabilitiesScript_InvalidRegisterOrMalformedInput_ShouldFailClosed()
    {
        using var workspace = new TemporaryWorkspace();
        var vulnerablePath = workspace.Write("vulnerable.json", EmptyScanDocument);
        var deprecatedPath = workspace.Write("deprecated.json", EmptyScanDocument);
        var invalidRegister = workspace.Write("invalid-risks.md", "# no disposition table");
        var outputDir = workspace.PathOf("reports");

        var missingRegisterResult = await RunScriptAsync(
            CheckVulnerabilitiesScriptPath,
            "--vulnerable-input", vulnerablePath,
            "--deprecated-input", deprecatedPath,
            "--risk-file", invalidRegister,
            "--output-dir", outputDir,
            "--today", "2026-12-23");

        Assert.Equal(2, missingRegisterResult.ExitCode);
        Assert.Contains("must contain a dispositions table", missingRegisterResult.StdErr, StringComparison.Ordinal);

        var malformedPath = workspace.Write("malformed.json", "{not-json");
        var validRegister = workspace.Write("security-risks.md", RiskRegister());
        var malformedResult = await RunScriptAsync(
            CheckVulnerabilitiesScriptPath,
            "--vulnerable-input", malformedPath,
            "--deprecated-input", deprecatedPath,
            "--risk-file", validRegister,
            "--output-dir", outputDir,
            "--today", "2026-12-23");

        Assert.Equal(2, malformedResult.ExitCode);
        Assert.Contains("invalid JSON", malformedResult.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenerateLicensesScript_ShouldParseExpressionLegacyUrlAndDeduplicate()
    {
        using var workspace = new TemporaryWorkspace();
        WriteNuspec(workspace, "Contoso.Lib", "1.2.3", "<license type=\"expression\">MIT</license>");
        WriteNuspec(workspace, "Legacy.Lib", "2.0.0", "<licenseUrl>http://opensource.org/licenses/MS-PL</licenseUrl>");
        var packagesPath = workspace.Write(
            "packages.json",
            PackagesDocument(
                ("Contoso.Lib", "1.2.3", "Contoso.Lib", "1.2.3"),
                ("Legacy.Lib", "2.0.0", "Contoso.Lib", "1.2.3")));
        var outputPath = workspace.PathOf("dependency-licenses.md");

        var generated = await RunScriptAsync(
            GenerateLicensesScriptPath,
            "--packages-input", packagesPath,
            "--nuget-cache", workspace.PathOf("nuget"),
            "--output", outputPath);

        Assert.Equal(0, generated.ExitCode);
        Assert.Contains("Wrote", generated.StdOut, StringComparison.Ordinal);
        var content = File.ReadAllText(outputPath);
        Assert.Contains("依赖包数量（含传递依赖）：2", content, StringComparison.Ordinal);
        Assert.Contains("| Contoso.Lib | 1.2.3 | MIT | expression |", content, StringComparison.Ordinal);
        Assert.Contains("| Legacy.Lib | 2.0.0 | MS-PL | licenseUrl: http://opensource.org/licenses/MS-PL |", content, StringComparison.Ordinal);
        Assert.True(
            content.IndexOf("Contoso.Lib", StringComparison.Ordinal) < content.IndexOf("Legacy.Lib", StringComparison.Ordinal),
            "License rows must be sorted by package id.");

        var upToDate = await RunScriptAsync(
            GenerateLicensesScriptPath,
            "--packages-input", packagesPath,
            "--nuget-cache", workspace.PathOf("nuget"),
            "--output", outputPath,
            "--check");
        Assert.Equal(0, upToDate.ExitCode);
        Assert.Contains("up to date (2 packages)", upToDate.StdOut, StringComparison.Ordinal);

        File.AppendAllText(outputPath, "drift\n");
        var drift = await RunScriptAsync(
            GenerateLicensesScriptPath,
            "--packages-input", packagesPath,
            "--nuget-cache", workspace.PathOf("nuget"),
            "--output", outputPath,
            "--check");
        Assert.Equal(1, drift.ExitCode);
        Assert.Contains("out of date", drift.StdErr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MIT OR Apache-2.0")]
    [InlineData("Apache-2.0 WITH LLVM-exception")]
    public async Task GenerateLicensesScript_AllowedCompoundExpression_ShouldPass(string expression)
    {
        using var workspace = new TemporaryWorkspace();
        WriteNuspec(workspace, "Compound.Lib", "1.0.0", $"<license type=\"expression\">{expression}</license>");
        var packagesPath = workspace.Write(
            "packages.json",
            PackagesDocument(("Compound.Lib", "1.0.0", null, null)));
        var outputPath = workspace.PathOf("licenses.md");

        var result = await RunScriptAsync(
            GenerateLicensesScriptPath,
            "--packages-input", packagesPath,
            "--nuget-cache", workspace.PathOf("nuget"),
            "--output", outputPath);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains($"| Compound.Lib | 1.0.0 | {expression} | expression |", File.ReadAllText(outputPath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<license type=\"expression\">GPL-3.0-only</license>", "license identifier 'GPL-3.0-only' is not allowed")]
    [InlineData("<license type=\"expression\">MIT OR AGPL-3.0-or-later</license>", "license identifier 'AGPL-3.0-or-later' is not allowed")]
    [InlineData("<licenseUrl>https://example.invalid/license</licenseUrl>", "unmapped legacy licenseUrl")]
    [InlineData("<license type=\"file\">LICENSE.txt</license>", "register the license text/expression manually")]
    public async Task GenerateLicensesScript_DisallowedOrUnknownLicense_ShouldFailWithoutWriting(
        string metadataXml,
        string expectedError)
    {
        using var workspace = new TemporaryWorkspace();
        WriteNuspec(workspace, "Blocked.Lib", "1.0.0", metadataXml);
        var packagesPath = workspace.Write(
            "packages.json",
            PackagesDocument(("Blocked.Lib", "1.0.0", null, null)));
        var outputPath = workspace.PathOf("licenses.md");

        var result = await RunScriptAsync(
            GenerateLicensesScriptPath,
            "--packages-input", packagesPath,
            "--nuget-cache", workspace.PathOf("nuget"),
            "--output", outputPath);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Dependency license policy violation: Blocked.Lib 1.0.0", result.StdErr, StringComparison.Ordinal);
        Assert.Contains(expectedError, result.StdErr, StringComparison.Ordinal);
        Assert.False(File.Exists(outputPath), "Policy violations must not write or overwrite the license list.");
    }

    [Fact]
    public async Task GenerateLicensesScript_MissingMetadataOrOutput_ShouldFailReadably()
    {
        using var workspace = new TemporaryWorkspace();
        var packagesPath = workspace.Write(
            "packages.json",
            PackagesDocument(("Missing.Lib", "1.0.0", null, null)));
        var outputPath = workspace.PathOf("licenses.md");

        var missingMetadata = await RunScriptAsync(
            GenerateLicensesScriptPath,
            "--packages-input", packagesPath,
            "--nuget-cache", workspace.PathOf("nuget"),
            "--output", outputPath);
        Assert.Equal(1, missingMetadata.ExitCode);
        Assert.Contains("NuGet metadata not found", missingMetadata.StdErr, StringComparison.Ordinal);

        WriteNuspec(workspace, "Contoso.Lib", "1.2.3", "<license type=\"expression\">MIT</license>");
        var validPackagesPath = workspace.Write(
            "valid-packages.json",
            PackagesDocument(("Contoso.Lib", "1.2.3", null, null)));
        var missingOutput = await RunScriptAsync(
            GenerateLicensesScriptPath,
            "--packages-input", validPackagesPath,
            "--nuget-cache", workspace.PathOf("nuget"),
            "--output", outputPath,
            "--check");
        Assert.Equal(1, missingOutput.ExitCode);
        Assert.Contains("is missing", missingOutput.StdErr, StringComparison.Ordinal);
    }

    private static JsonNode ReadJson(string path) => JsonNode.Parse(File.ReadAllText(path))!;

    private static string VulnerabilityDocument(
        string package,
        string version,
        string severity,
        string advisory,
        bool transitive = false)
    {
        var item = new
        {
            id = package,
            requestedVersion = version,
            resolvedVersion = version,
            vulnerabilities = new[] { new { severity, advisoryurl = advisory } },
        };
        object[] topLevelPackages = transitive ? Array.Empty<object>() : [item];
        object[] transitivePackages = transitive ? [item] : Array.Empty<object>();
        return JsonSerializer.Serialize(
            new
            {
                projects = new[]
                {
                    new
                    {
                        path = "src/App/App.csproj",
                        frameworks = new[]
                        {
                            new { framework = "net10.0", topLevelPackages, transitivePackages },
                        },
                    },
                },
            });
    }

    private static string DeprecatedDocument(string package, string version, string reason) =>
        JsonSerializer.Serialize(
            new
            {
                projects = new[]
                {
                    new
                    {
                        path = "tests/App.Tests/App.Tests.csproj",
                        frameworks = new[]
                        {
                            new
                            {
                                framework = "net10.0",
                                topLevelPackages = new[]
                                {
                                    new
                                    {
                                        id = package,
                                        requestedVersion = version,
                                        resolvedVersion = version,
                                        deprecationReasons = new[] { reason },
                                        alternativePackage = new { id = "xunit.v3", versionRange = "[3.0.0,)" },
                                    },
                                },
                                transitivePackages = Array.Empty<object>(),
                            },
                        },
                    },
                },
            });

    private static string RiskRegister(params string[] rows)
    {
        var body = rows.Length == 0 ? string.Empty : string.Join('\n', rows) + "\n";
        return $"""
            # 安全风险
            <!-- security-risks:dispositions:begin -->
            | Type | Package | Advisory | Disposition | Owner | Deadline |
            | --- | --- | --- | --- | --- | --- |
            {body}<!-- security-risks:dispositions:end -->
            """;
    }

    private static string PackagesDocument(params (string TopId, string TopVersion, string? TransitiveId, string? TransitiveVersion)[] items)
    {
        var topLevel = new List<object>();
        var transitive = new List<object>();
        foreach (var item in items)
        {
            topLevel.Add(new { id = item.TopId, requestedVersion = item.TopVersion, resolvedVersion = item.TopVersion });
            if (item.TransitiveId is not null && item.TransitiveVersion is not null)
            {
                transitive.Add(new { id = item.TransitiveId, resolvedVersion = item.TransitiveVersion });
            }
        }

        return JsonSerializer.Serialize(
            new
            {
                projects = new[]
                {
                    new
                    {
                        path = "src/App/App.csproj",
                        frameworks = new[] { new { framework = "net10.0", topLevelPackages = topLevel, transitivePackages = transitive } },
                    },
                },
            });
    }

    private static void WriteNuspec(TemporaryWorkspace workspace, string packageId, string version, string licenseMetadata)
    {
        var content = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>{packageId}</id>
                <version>{version}</version>
                {licenseMetadata}
              </metadata>
            </package>
            """;
        workspace.Write($"nuget/{packageId.ToLowerInvariant()}/{version.ToLowerInvariant()}/{packageId.ToLowerInvariant()}.nuspec", content);
    }

    private static async Task<ScriptResult> RunScriptAsync(string scriptPath, params string[] arguments)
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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);
        return new ScriptResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    private sealed record ScriptResult(int ExitCode, string StdOut, string StdErr);

    private sealed class TemporaryWorkspace : IDisposable
    {
        public TemporaryWorkspace()
        {
            Root = Path.Combine(Path.GetTempPath(), $"ifg-security-baseline-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string PathOf(params string[] relativeSegments) =>
            Path.Combine([Root, .. relativeSegments]);

        public string Write(string relativePath, string content)
        {
            var path = PathOf(relativePath.Split('/'));
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, content);
            return path;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (IOException)
            {
                // Best-effort cleanup for temporary test fixtures.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort cleanup for temporary test fixtures.
            }
        }
    }
}
