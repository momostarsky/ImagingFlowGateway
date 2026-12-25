using ImagingFlow.Gateway.CoverageGate;

namespace ImagingFlow.Gateway.UnitTests.Ci;

public sealed class CiConfigurationTests
{
    private static string RepositoryRoot => Architecture.RepositoryLayout.Root;

    private static string ReadRepositoryFile(params string[] relativeSegments) =>
        File.ReadAllText(Path.Combine([RepositoryRoot, .. relativeSegments]));

    [Fact]
    public void CiWorkflow_ShouldExist_AndDefineRequiredTriggersAndPermissions()
    {
        var workflow = ReadRepositoryFile(".github", "workflows", "ci.yml");

        Assert.Contains("pull_request:", workflow, StringComparison.Ordinal);
        Assert.Contains("branches:", workflow, StringComparison.Ordinal);
        Assert.Contains("- main", workflow, StringComparison.Ordinal);
        Assert.Contains("workflow_dispatch:", workflow, StringComparison.Ordinal);
        Assert.Contains("contents: read", workflow, StringComparison.Ordinal);
        Assert.Contains("cancel-in-progress: true", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void CiWorkflow_ShouldRunBuildFormatAndTests()
    {
        var workflow = ReadRepositoryFile(".github", "workflows", "ci.yml");

        Assert.Contains("actions/checkout@v4", workflow, StringComparison.Ordinal);
        Assert.Contains("actions/setup-dotnet@v4", workflow, StringComparison.Ordinal);
        Assert.Contains("dotnet-version: 10.0.x", workflow, StringComparison.Ordinal);
        Assert.Contains("dotnet restore ImagingFlowGateway.sln", workflow, StringComparison.Ordinal);
        Assert.Contains("dotnet build ImagingFlowGateway.sln --configuration Release --no-restore --warnaserror", workflow, StringComparison.Ordinal);
        Assert.Contains("dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore", workflow, StringComparison.Ordinal);
        Assert.Contains("bash scripts/ci/check-contracts.sh --no-evidence", workflow, StringComparison.Ordinal);
        Assert.Contains("bash scripts/test/m8-compliance.sh", workflow, StringComparison.Ordinal);
        Assert.Contains("tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj", workflow, StringComparison.Ordinal);
        Assert.Contains("--collect:\"XPlat Code Coverage\"", workflow, StringComparison.Ordinal);
        Assert.Contains("scripts/ci/check-coverage.sh", workflow, StringComparison.Ordinal);
        Assert.Contains("tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj", workflow, StringComparison.Ordinal);
        Assert.Contains("dcmtk", workflow, StringComparison.Ordinal);
        Assert.Contains("actions/upload-artifact@v4", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void CiWorkflow_ShouldGateMergeOnAggregateSuccessJob()
    {
        var workflow = ReadRepositoryFile(".github", "workflows", "ci.yml");

        Assert.Contains("ci_success:", workflow, StringComparison.Ordinal);
        Assert.Contains("if: always()", workflow, StringComparison.Ordinal);
        Assert.Contains("needs:", workflow, StringComparison.Ordinal);
        Assert.Contains("- build_and_static_checks", workflow, StringComparison.Ordinal);
        Assert.Contains("- unit_tests", workflow, StringComparison.Ordinal);
        Assert.Contains("- integration_tests", workflow, StringComparison.Ordinal);
        Assert.Contains("- auxiliary_tests", workflow, StringComparison.Ordinal);
        Assert.Contains("- security_baseline", workflow, StringComparison.Ordinal);
        Assert.Contains("All CI jobs passed.", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void CiWorkflow_ShouldRunSecurityBaselineScanJobWithArtifacts()
    {
        var workflow = ReadRepositoryFile(".github", "workflows", "ci.yml");

        Assert.Contains("security_baseline:", workflow, StringComparison.Ordinal);
        Assert.Contains("Security baseline and dependency scans", workflow, StringComparison.Ordinal);
        Assert.Contains("scripts/ci/check-vulnerabilities.sh", workflow, StringComparison.Ordinal);
        Assert.Contains("scripts/ci/generate-licenses.sh --check", workflow, StringComparison.Ordinal);
        Assert.Contains("scripts/ci/generate-sbom.sh --version 1.0.0 --no-evidence", workflow, StringComparison.Ordinal);
        Assert.Contains("artifacts/release/sbom-1.0.0.json", workflow, StringComparison.Ordinal);
        Assert.Contains("security-baseline-results", workflow, StringComparison.Ordinal);
        Assert.Contains("artifacts/security", workflow, StringComparison.Ordinal);
        Assert.Contains("needs.security_baseline.result", workflow, StringComparison.Ordinal);
        Assert.Contains("if-no-files-found: warn", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void CoverageGateScript_ShouldExist_AndInvokeCoverageGateTool()
    {
        var scriptPath = Path.Combine(RepositoryRoot, "scripts", "ci", "check-coverage.sh");
        Assert.True(File.Exists(scriptPath), $"Missing coverage gate script: {scriptPath}");

        var script = File.ReadAllText(scriptPath);

        Assert.Contains("set -euo pipefail", script, StringComparison.Ordinal);
        Assert.Contains("tools/ImagingFlow.Gateway.CoverageGate/ImagingFlow.Gateway.CoverageGate.csproj", script, StringComparison.Ordinal);
        Assert.Contains("--report", script, StringComparison.Ordinal);
        Assert.Contains("--summary", script, StringComparison.Ordinal);
    }

    [Fact]
    public void CoverageGateDefaults_ShouldMatchDocumentedThresholds()
    {
        var options = new CoverageGateOptions();

        Assert.Equal(80.0, options.MinLineRate);
        Assert.Equal(80.0, options.MinBranchRate);
        Assert.Equal(90.0, options.CoreMinLineRate);
        Assert.Equal(90.0, options.CoreMinBranchRate);
        Assert.Contains("Persistence/Migrations/", options.ExcludePatterns);
        Assert.Contains("Persistence/Entities/", options.ExcludePatterns);
        Assert.Contains("/obj/", options.ExcludePatterns);
        Assert.Contains("ImagingFlow.Gateway.Core", options.CorePackages);
        Assert.Contains("ImagingFlow.Gateway.Research", options.CorePackages);
        Assert.Contains("ImagingFlow.Gateway.Routing", options.CorePackages);
        Assert.Contains("ImagingFlow.Gateway.Jobs", options.CorePackages);
    }

    [Fact]
    public void DependabotConfiguration_ShouldCoverNuGetActionsAndDocker()
    {
        var dependabot = ReadRepositoryFile(".github", "dependabot.yml");

        Assert.Contains("version: 2", dependabot, StringComparison.Ordinal);
        Assert.Contains("package-ecosystem: \"nuget\"", dependabot, StringComparison.Ordinal);
        Assert.Contains("package-ecosystem: \"github-actions\"", dependabot, StringComparison.Ordinal);
        Assert.Contains("package-ecosystem: \"docker\"", dependabot, StringComparison.Ordinal);
        Assert.Contains("interval: \"weekly\"", dependabot, StringComparison.Ordinal);
    }

    [Fact]
    public void CiDocumentation_ShouldDescribeBranchProtectionAndCoverageGate()
    {
        var documentation = ReadRepositoryFile("docs", "ci.md");

        Assert.Contains("ci_success", documentation, StringComparison.Ordinal);
        Assert.Contains("Require status checks to pass before merging", documentation, StringComparison.Ordinal);
        Assert.Contains("Secret Scanning", documentation, StringComparison.Ordinal);
        Assert.Contains("Dependabot", documentation, StringComparison.Ordinal);
        Assert.Contains("≥ 80%", documentation, StringComparison.Ordinal);
        Assert.Contains("≥ 90%", documentation, StringComparison.Ordinal);
        Assert.Contains("scripts/ci/check-coverage.sh", documentation, StringComparison.Ordinal);
        Assert.Contains("security_baseline", documentation, StringComparison.Ordinal);
        Assert.Contains("scripts/ci/check-vulnerabilities.sh", documentation, StringComparison.Ordinal);
        Assert.Contains("scripts/ci/generate-licenses.sh", documentation, StringComparison.Ordinal);
        Assert.Contains("security-risks.md", documentation, StringComparison.Ordinal);
        Assert.Contains("security-checklist.md", documentation, StringComparison.Ordinal);
        Assert.Contains("dependency-licenses.md", documentation, StringComparison.Ordinal);
    }
}
