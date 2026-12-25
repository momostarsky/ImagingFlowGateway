using System.Text.RegularExpressions;

namespace ImagingFlow.Gateway.UnitTests.Docs;

public sealed class RepositoryDocumentationTests
{
    private static string RepositoryRoot => Architecture.RepositoryLayout.Root;

    private static string ReadRepositoryFile(params string[] relativeSegments) =>
        File.ReadAllText(Path.Combine([RepositoryRoot, .. relativeSegments]));

    [Theory]
    [InlineData("README.md")]
    [InlineData("CONTRIBUTING.md")]
    [InlineData("SECURITY.md")]
    [InlineData("LICENSE")]
    [InlineData(".env.example")]
    [InlineData(".gitignore")]
    [InlineData("docs/ci.md")]
    [InlineData("docs/logging-and-error-codes.md")]
    [InlineData("docs/security-checklist.md")]
    [InlineData("docs/security-risks.md")]
    [InlineData("docs/dependency-licenses.md")]
    [InlineData("docs/dcmtk-installation.md")]
    [InlineData("docs/dicom-support-matrix.md")]
    [InlineData("docs/dicom-support-matrix.en.md")]
    [InlineData("docs/ImagingFlowGatway技术方案.md")]
    [InlineData("docs/ImagingFlowGatway工作台账与进度.md")]
    [InlineData("docs/compatibility-matrix.md")]
    [InlineData("docs/known-issues.md")]
    [InlineData("docs/trial-feedback.md")]
    [InlineData("docs/verification/m7-t1-interop.md")]
    [InlineData("docs/verification/m7-t2-stability.md")]
    [InlineData("docs/verification/m7-t3-deployment.md")]
    [InlineData("docs/verification/m7-t4-compliance.md")]
    [InlineData("docs/api-contract-freeze.md")]
    [InlineData("docs/release-notes-1.0.md")]
    [InlineData("docs/migration-guide.md")]
    [InlineData("docs/v1.1-planning-baseline.md")]
    [InlineData("docs/verification/m8-t1-contract-freeze.md")]
    [InlineData("docs/verification/m8-t2-security.md")]
    [InlineData("docs/verification/m8-t3-release-rehearsal.md")]
    [InlineData("contracts/endpoints.snapshot.txt")]
    [InlineData("contracts/error-codes.snapshot.txt")]
    [InlineData("contracts/audit-actions.snapshot.txt")]
    [InlineData("contracts/config-keys.snapshot.txt")]
    [InlineData("contracts/openapi-v1.snapshot.json")]
    public void RequiredRepositoryFiles_ShouldExist(string relativePath)
    {
        var path = Path.Combine([RepositoryRoot, .. relativePath.Split('/')]);

        Assert.True(File.Exists(path), $"Missing required repository file: {path}");
    }

    [Fact]
    public void EnvExample_ShouldContainOnlyPlaceholders_AndBeAllowedByGitIgnore()
    {
        var envExample = ReadRepositoryFile(".env.example");
        var gitIgnore = ReadRepositoryFile(".gitignore");

        Assert.Contains("change-me", envExample, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-----BEGIN", envExample, StringComparison.Ordinal);
        Assert.DoesNotContain("ghp_", envExample, StringComparison.Ordinal);
        Assert.DoesNotContain("AKIA", envExample, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-", envExample, StringComparison.Ordinal);

        Assert.Contains(".env", gitIgnore, StringComparison.Ordinal);
        Assert.Contains("!.env.example", gitIgnore, StringComparison.Ordinal);
    }

    [Fact]
    public void Readme_ShouldDocumentBuildTestCommandsAndDocumentationLinks()
    {
        var readme = ReadRepositoryFile("README.md");

        Assert.Contains("./scripts/dev/build.sh", readme, StringComparison.Ordinal);
        Assert.Contains("./scripts/dev/test.sh", readme, StringComparison.Ordinal);
        Assert.Contains("./scripts/dev/verify-hosts.sh", readme, StringComparison.Ordinal);
        Assert.Contains("./scripts/dev/verify-docker.sh", readme, StringComparison.Ordinal);
        Assert.Contains("docs/ci.md", readme, StringComparison.Ordinal);
        Assert.Contains("docs/logging-and-error-codes.md", readme, StringComparison.Ordinal);
        Assert.Contains("docs/dcmtk-installation.md", readme, StringComparison.Ordinal);
        Assert.Contains("docs/dicom-support-matrix.md", readme, StringComparison.Ordinal);
        Assert.Contains("docs/dicom-support-matrix.en.md", readme, StringComparison.Ordinal);
        Assert.Contains("CONTRIBUTING.md", readme, StringComparison.Ordinal);
        Assert.Contains("SECURITY.md", readme, StringComparison.Ordinal);
        Assert.Contains("LICENSE", readme, StringComparison.Ordinal);
        Assert.Contains("fo-dicom.Codecs", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void Contributing_ShouldDocumentBranchStrategyAndPullRequestRequirements()
    {
        var contributing = ReadRepositoryFile("CONTRIBUTING.md");

        Assert.Contains("feature/<name>", contributing, StringComparison.Ordinal);
        Assert.Contains("fix/<name>", contributing, StringComparison.Ordinal);
        Assert.Contains("release/vX.Y.Z", contributing, StringComparison.Ordinal);
        Assert.Contains("v0.1.0-connectivity-mvp", contributing, StringComparison.Ordinal);
        Assert.Contains("--warnaserror", contributing, StringComparison.Ordinal);
        Assert.Contains("dotnet format", contributing, StringComparison.Ordinal);
        Assert.Contains("覆盖率", contributing, StringComparison.Ordinal);
        Assert.Contains("患者数据", contributing, StringComparison.Ordinal);
        Assert.Contains("Core", contributing, StringComparison.Ordinal);
        Assert.Contains("失败路径", contributing, StringComparison.Ordinal);
    }

    [Fact]
    public void SecurityChecklist_ShouldCoverRequiredReleaseCategories()
    {
        var checklist = ReadRepositoryFile("docs", "security-checklist.md");
        var risks = ReadRepositoryFile("docs", "security-risks.md");

        foreach (var keyword in new[]
                 {
                     "认证", "最小权限", "端口暴露", "日志、审计与脱敏", "TLS 与证书", "备份、恢复与密钥",
                     "非 root", "read_only", "security-risks:dispositions:begin", "xunit",
                 })
        {
            Assert.Contains(keyword, checklist + risks, StringComparison.Ordinal);
        }

        Assert.Contains("high", risks, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("critical", risks, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Deadline", risks, StringComparison.Ordinal);
    }

    [Fact]
    public void Security_ShouldDocumentReportingAndRepositoryControls()
    {
        var security = ReadRepositoryFile("SECURITY.md");

        Assert.Contains("Security Advisory", security, StringComparison.Ordinal);
        Assert.Contains("Secret Scanning", security, StringComparison.Ordinal);
        Assert.Contains("Dependabot", security, StringComparison.Ordinal);
        Assert.Contains("分支保护", security, StringComparison.Ordinal);
        Assert.Contains("PHI", security, StringComparison.Ordinal);
        Assert.Contains("不得记录", security, StringComparison.Ordinal);
        Assert.Contains("SyntheticDicomFixtureGenerator", security, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("VALIDATION_FAILED")]
    [InlineData("SPOOL_WRITE_FAILED")]
    [InlineData("ROUTING_FAILED")]
    [InlineData("NO_ROUTE")]
    [InlineData("NO_ROUTE_RULES")]
    [InlineData("NO_MATCHING_RULE")]
    [InlineData("PERSISTENCE_FAILED")]
    [InlineData("DUPLICATE_SOP_INSTANCE")]
    [InlineData("C_STORE_PARSE_FAILED")]
    [InlineData("DESTINATION_UNAVAILABLE")]
    [InlineData("OBJECT_NOT_FOUND")]
    [InlineData("INVALID_OBJECT_PATH")]
    [InlineData("OBJECT_FILE_MISSING")]
    [InlineData("INVALID_REQUEST")]
    [InlineData("ASSOCIATION_REJECTED")]
    [InlineData("DELIVERY_TIMEOUT")]
    [InlineData("DELIVERY_ERROR")]
    [InlineData("NO_RESPONSE")]
    [InlineData("DELIVERY_FAILED")]
    [InlineData("C_STORE_A700")]
    [InlineData("C_STORE_C000")]
    [InlineData("C_STORE_0110")]
    [InlineData("C_STORE_0213")]
    [InlineData("INVALID_DICOM_FILE")]
    [InlineData("UNSUPPORTED_SOP_CLASS")]
    [InlineData("UNSUPPORTED_TRANSFER_SYNTAX")]
    [InlineData("C_STORE_RECEIVED")]
    [InlineData("C_STORE_DELIVERED")]
    [InlineData("C_STORE_DELIVERY_FAILED")]
    [InlineData("TRANSFER_JOB_CLAIMED")]
    [InlineData("TRANSFER_JOB_LEASE_EXPIRED")]
    [InlineData("TRANSFER_JOB_RETRIED")]
    [InlineData("TRANSFER_JOB_REPLAYED")]
    [InlineData("TRANSFER_JOB_CANCELLED")]
    [InlineData("TRANSFER_JOB_TRANSITIONED")]
    [InlineData("JOB_NOT_FOUND")]
    [InlineData("INVALID_STATE_TRANSITION")]
    [InlineData("CONCURRENCY_CONFLICT")]
    [InlineData("ECHO_TIMEOUT")]
    [InlineData("ECHO_ERROR")]
    [InlineData("C_ECHO_0110")]
    [InlineData("NODE_NOT_FOUND")]
    [InlineData("DUPLICATE_AE_TITLE")]
    [InlineData("LOCAL_NODE_EXISTS")]
    [InlineData("DUPLICATE_ENDPOINT")]
    [InlineData("NODE_OPERATION_FAILED")]
    [InlineData("PERMISSIVE_PARSING_USED")]
    [InlineData("ROUTE_NOT_FOUND")]
    [InlineData("ROUTE_PRIORITY_CONFLICT")]
    [InlineData("ROUTE_OPERATION_FAILED")]
    [InlineData("OBJECT_QUERY_INVALID")]
    public void LoggingAndErrorCodesDoc_ShouldDocumentEveryErrorCodeAndAuditAction(string code)
    {
        var documentation = ReadRepositoryFile("docs", "logging-and-error-codes.md");

        Assert.Contains(code, documentation, StringComparison.Ordinal);
    }

    [Fact]
    public void LoggingAndErrorCodesDoc_ShouldDocumentPhiRulesAndDicomStatusMapping()
    {
        var documentation = ReadRepositoryFile("docs", "logging-and-error-codes.md");

        Assert.Contains("患者姓名", documentation, StringComparison.Ordinal);
        Assert.Contains("Pixel Data", documentation, StringComparison.Ordinal);
        Assert.Contains("私钥", documentation, StringComparison.Ordinal);
        Assert.Contains("A700", documentation, StringComparison.Ordinal);
        Assert.Contains("C000", documentation, StringComparison.Ordinal);
        Assert.Contains("0110", documentation, StringComparison.Ordinal);
        Assert.Contains("0213", documentation, StringComparison.Ordinal);
        Assert.Contains("LoggerMessage", documentation, StringComparison.Ordinal);
    }

    [Fact]
    public void ErrorCodesDocumented_ShouldExistInSourceCode()
    {
        var sourceRoot = Path.Combine(RepositoryRoot, "src", "ImagingFlow.Gateway.Modules");
        var source = string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
                .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Select(File.ReadAllText));

        string[] expectedCodes =
        [
            "VALIDATION_FAILED",
            "SPOOL_WRITE_FAILED",
            "ROUTING_FAILED",
            "NO_ROUTE",
            "NO_ROUTE_RULES",
            "NO_MATCHING_RULE",
            "PERSISTENCE_FAILED",
            "DUPLICATE_SOP_INSTANCE",
            "C_STORE_PARSE_FAILED",
            "DESTINATION_UNAVAILABLE",
            "OBJECT_NOT_FOUND",
            "INVALID_OBJECT_PATH",
            "OBJECT_FILE_MISSING",
            "INVALID_REQUEST",
            "ASSOCIATION_REJECTED",
            "DELIVERY_TIMEOUT",
            "DELIVERY_ERROR",
            "NO_RESPONSE",
            "DELIVERY_FAILED",
            "INVALID_DICOM_FILE",
            "UNSUPPORTED_SOP_CLASS",
            "UNSUPPORTED_TRANSFER_SYNTAX",
            "C_STORE_RECEIVED",
            "C_STORE_DELIVERED",
            "C_STORE_DELIVERY_FAILED",
            "TRANSFER_JOB_CLAIMED",
            "TRANSFER_JOB_LEASE_EXPIRED",
            "TRANSFER_JOB_RETRIED",
            "TRANSFER_JOB_REPLAYED",
            "TRANSFER_JOB_CANCELLED",
            "TRANSFER_JOB_TRANSITIONED",
            "JOB_NOT_FOUND",
            "INVALID_STATE_TRANSITION",
            "CONCURRENCY_CONFLICT",
            "ECHO_TIMEOUT",
            "ECHO_ERROR",
            "NODE_NOT_FOUND",
            "DUPLICATE_AE_TITLE",
            "LOCAL_NODE_EXISTS",
            "DUPLICATE_ENDPOINT",
            "NODE_OPERATION_FAILED",
            "PERMISSIVE_PARSING_USED",
            "ROUTE_NOT_FOUND",
            "ROUTE_PRIORITY_CONFLICT",
            "ROUTE_OPERATION_FAILED",
            "OBJECT_QUERY_INVALID",
        ];

        foreach (var code in expectedCodes)
        {
            Assert.Contains($"\"{code}\"", source, StringComparison.Ordinal);
        }

        Assert.Matches(new Regex("C_STORE_\\{statusCode:X4\\}", RegexOptions.CultureInvariant), source);
        Assert.Matches(new Regex("C_ECHO_\\{statusCode:X4\\}", RegexOptions.CultureInvariant), source);
    }

    [Fact]
    public void DcmtkInstallationDoc_ShouldDocumentInstallAndTools()
    {
        var documentation = ReadRepositoryFile("docs", "dcmtk-installation.md");

        Assert.Contains("apt-get install", documentation, StringComparison.Ordinal);
        Assert.Contains("dcmtk", documentation, StringComparison.Ordinal);
        Assert.Contains("3.6.6", documentation, StringComparison.Ordinal);
        Assert.Contains("storescu", documentation, StringComparison.Ordinal);
        Assert.Contains("storescp", documentation, StringComparison.Ordinal);
        Assert.Contains("echoscu", documentation, StringComparison.Ordinal);
        Assert.Contains("dcmdump", documentation, StringComparison.Ordinal);
        Assert.Contains("echoscp", documentation, StringComparison.Ordinal);
    }

    [Fact]
    public void Documentation_ShouldNotContainPrivateKeysOrTokens()
    {
        string[] files =
        [
            "README.md",
            "CONTRIBUTING.md",
            "SECURITY.md",
            "docs/ci.md",
            "docs/logging-and-error-codes.md",
            "docs/dcmtk-installation.md",
            "docs/dicom-support-matrix.md",
            "docs/dicom-support-matrix.en.md",
        ];

        foreach (var file in files)
        {
            var content = ReadRepositoryFile(file.Split('/'));

            Assert.DoesNotContain("-----BEGIN", content, StringComparison.Ordinal);
            Assert.DoesNotContain("ghp_", content, StringComparison.Ordinal);
            Assert.DoesNotContain("AKIA", content, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ResearchExportDocumentation_ShouldDescribeBoundariesAndAvoidAbsoluteClaims()
    {
        var manual = ReadRepositoryFile("docs", "anonymization-and-research-export.md");
        var boundary = ReadRepositoryFile("docs", "compliance-boundary.md");
        var operations = ReadRepositoryFile("docs", "operations.md");
        var changelog = ReadRepositoryFile("docs", "api-changelog.md");
        var logging = ReadRepositoryFile("docs", "logging-and-error-codes.md");
        var readme = ReadRepositoryFile("README.md");
        var combined = string.Concat(manual, boundary, operations, changelog, logging, readme);

        foreach (var keyword in new[]
                 {
                     "StrictSafeHarbor", "LongitudinalShift", "DEID_BURNED_IN_BLOCKED", "DEID_CANARY_HIT",
                     "MappingKeyPath", "research_exporter", "DEID_BURNED_IN_OVERRIDE", "burned_in_override",
                     "像素烧录", "独立审查", "不构成", "ExportCleanupEnabled",
                 })
        {
            Assert.Contains(keyword, combined, StringComparison.Ordinal);
        }

        Assert.Contains("/api/v1/research/query", changelog, StringComparison.Ordinal);
        Assert.Contains("/api/v1/deidentification/mappings", changelog, StringComparison.Ordinal);
        Assert.Contains("/api/v1/research/exports/{id}/manifest", changelog, StringComparison.Ordinal);
        Assert.Contains("EXPORT_PHI_SCAN_FAILED", logging, StringComparison.Ordinal);
        Assert.Contains("research_mapping_key", operations, StringComparison.Ordinal);
        Assert.Contains("anonymization-and-research-export.md", readme, StringComparison.Ordinal);
        Assert.Contains("compliance-boundary.md", readme, StringComparison.Ordinal);

        Assert.DoesNotContain("HIPAA Compliant", combined, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("HIPAA Certified", combined, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void M7Deliverables_ShouldDocumentValidationBoundariesAndAvoidAbsoluteClaims()
    {
        var readme = ReadRepositoryFile("README.md");
        var matrix = ReadRepositoryFile("docs", "compatibility-matrix.md");
        var knownIssues = ReadRepositoryFile("docs", "known-issues.md");
        var feedback = ReadRepositoryFile("docs", "trial-feedback.md");
        var boundary = ReadRepositoryFile("docs", "compliance-boundary.md");
        var plan = ReadRepositoryFile("docs", "M7里程碑开发任务计划.md");
        var ledger = ReadRepositoryFile("docs", "ImagingFlowGatway工作台账与进度.md");
        var combined = string.Concat(readme, matrix, knownIssues, feedback, boundary, plan, ledger);

        foreach (var keyword in new[]
                 {
                     "InteropPeer", "DCMTK", "M7-DEF-001", "M7-REQ-001", "脱敏证据摘要", "待现场",
                     "m7-interop.sh", "m7-stability.sh", "m7-deployment.sh", "m7-compliance.sh",
                 })
        {
            Assert.Contains(keyword, combined, StringComparison.Ordinal);
        }

        Assert.Contains("compatibility-matrix.md", readme, StringComparison.Ordinal);
        Assert.Contains("known-issues.md", readme, StringComparison.Ordinal);
        Assert.Contains("trial-feedback.md", readme, StringComparison.Ordinal);
        Assert.Contains("| M7 客户试用 | 0.9 | 已完成 | 100% | 4 | 4 |", ledger, StringComparison.Ordinal);
        Assert.Contains("| M8 V1.0 发布 | 1.0 | 已完成 | 100% | 3 | 3 |", ledger, StringComparison.Ordinal);
        Assert.Contains("| M7-T4 隐私合规试用交付 | 已完成", plan, StringComparison.Ordinal);

        Assert.True(File.Exists(Path.Combine(RepositoryRoot, "tools", "ImagingFlow.Gateway.InteropPeer", "ImagingFlow.Gateway.InteropPeer.csproj")));
        foreach (var script in new[]
                 {
                     "scripts/test/m7-interop.sh", "scripts/test/m7-stability.sh",
                     "scripts/test/m7-deployment.sh", "scripts/test/m7-compliance.sh",
                     "scripts/ops/package-release.sh",
                 })
        {
            Assert.True(File.Exists(Path.Combine(RepositoryRoot, script.Replace('/', Path.DirectorySeparatorChar))), $"Missing M7 script: {script}");
        }

        foreach (var document in new[] { readme, matrix, knownIssues, feedback })
        {
            Assert.DoesNotContain("HIPAA Compliant", document, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("HIPAA Certified", document, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void M8Deliverables_ShouldFreezeContractsSecurityAndRehearsalBaseline()
    {
        var readme = ReadRepositoryFile("README.md");
        var contract = ReadRepositoryFile("docs", "api-contract-freeze.md");
        var releaseNotes = ReadRepositoryFile("docs", "release-notes-1.0.md");
        var migrationGuide = ReadRepositoryFile("docs", "migration-guide.md");
        var knownIssues = ReadRepositoryFile("docs", "known-issues.md");
        var securityRisks = ReadRepositoryFile("docs", "security-risks.md");
        var baseline = ReadRepositoryFile("docs", "v1.1-planning-baseline.md");
        var boundary = ReadRepositoryFile("docs", "compliance-boundary.md");
        var t1 = ReadRepositoryFile("docs", "verification", "m8-t1-contract-freeze.md");
        var t2 = ReadRepositoryFile("docs", "verification", "m8-t2-security.md");
        var t3 = ReadRepositoryFile("docs", "verification", "m8-t3-release-rehearsal.md");
        var plan = ReadRepositoryFile("docs", "M8里程碑开发任务计划.md");
        var ledger = ReadRepositoryFile("docs", "ImagingFlowGatway工作台账与进度.md");
        var deployment = ReadRepositoryFile("docs", "deployment.md");
        var combined = string.Concat(readme, contract, releaseNotes, migrationGuide, knownIssues, securityRisks,
            baseline, t1, t2, t3, plan, ledger, deployment);

        foreach (var keyword in new[]
                 {
                     "default-strict-safe-harbor", "70b2f4be57f3257c87753ba832fb804a0cc1febff432831eb0539112aac9cc0a",
                     "eeaef448ab5028a712bdb8234bb62d1f89591df0b2aba508f44bbbe095cf57f4",
                     "20261225053759_M6ResearchSchema", "v1.1-planning-baseline.md",
                     "m8-t2-reproducibility.json", "m8-t3-rehearsal.json", "RESTORE_TARGET_NOT_EMPTY",
                     "install.sh", "IMAGINGFLOW_RELEASE_LINK", "102",
                 })
        {
            Assert.Contains(keyword, combined, StringComparison.Ordinal);
        }

        Assert.Contains("V1.0 终稿", boundary, StringComparison.Ordinal);
        Assert.Contains("| M8 V1.0 发布 | 1.0 | 已完成 | 100% | 3 | 3 |", ledger, StringComparison.Ordinal);
        Assert.Contains("| M8-T3", plan, StringComparison.Ordinal);
        Assert.Contains("docs/release-notes-1.0.md", readme, StringComparison.Ordinal);
        Assert.Contains("docs/migration-guide.md", readme, StringComparison.Ordinal);
        Assert.Contains("docs/api-contract-freeze.md", readme, StringComparison.Ordinal);
        Assert.Contains("docs/v1.1-planning-baseline.md", readme, StringComparison.Ordinal);
        Assert.Contains("M7-OBS-001", knownIssues, StringComparison.Ordinal);
        Assert.Contains("v1.1-planning-baseline.md", knownIssues, StringComparison.Ordinal);
        Assert.Contains("m8-sbom-check.json", securityRisks, StringComparison.Ordinal);
        Assert.Contains("contracts/endpoints.snapshot.txt", t1, StringComparison.Ordinal);
        Assert.Contains("m8-t2-release.sh", t2, StringComparison.Ordinal);
        Assert.Contains("scripts/test/m8-release-rehearsal.sh", t3, StringComparison.Ordinal);

        foreach (var script in new[]
                 {
                     "scripts/ops/package-native-release.sh", "scripts/ops/build-release-images.sh",
                     "scripts/ci/generate-sbom.sh", "scripts/ci/check-contracts.sh",
                     "scripts/test/m8-t2-release.sh", "scripts/test/m8-compliance.sh",
                     "scripts/test/m8-release-rehearsal.sh", "scripts/test/m8_release_rehearsal.py",
                     "deployment/install.sh",
                 })
        {
            Assert.True(File.Exists(Path.Combine(RepositoryRoot, script.Replace('/', Path.DirectorySeparatorChar))),
                $"Missing M8 script: {script}");
        }

        foreach (var document in new[] { readme, contract, releaseNotes, migrationGuide, baseline, t1, t2, t3 })
        {
            Assert.DoesNotContain("HIPAA Compliant", document, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("HIPAA Certified", document, StringComparison.OrdinalIgnoreCase);
        }
    }
}
