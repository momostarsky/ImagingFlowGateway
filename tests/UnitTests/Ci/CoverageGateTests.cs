using ImagingFlow.Gateway.CoverageGate;

namespace ImagingFlow.Gateway.UnitTests.Ci;

public sealed class CoverageGateTests
{
    private static readonly IReadOnlyList<string> DefaultExcludes = CoverageGateOptions.DefaultExcludePatterns;
    private static readonly IReadOnlyList<string> DefaultCorePackages = CoverageGateOptions.DefaultCorePackages;

    [Fact]
    public void ParseFile_ComputesLineAndBranchCounters_AndExcludesGeneratedFiles()
    {
        var reportPath = WriteReport(
            """
            <coverage line-rate="0.5" branch-rate="0.5" version="1.9">
              <packages>
                <package name="ImagingFlow.Gateway.Core" line-rate="1" branch-rate="1">
                  <classes>
                    <class name="ImagingFlow.Gateway.Core.Options" filename="Core/Options.cs" line-rate="1" branch-rate="1">
                      <lines>
                        <line number="1" hits="1" branch="False" />
                        <line number="2" hits="1" branch="True" condition-coverage="100% (2/2)" />
                      </lines>
                    </class>
                  </classes>
                </package>
                <package name="ImagingFlow.Gateway.Persistence" line-rate="0" branch-rate="1">
                  <classes>
                    <class name="ImagingFlow.Gateway.Persistence.Migrations.InitialCreate" filename="Persistence/Migrations/20261220053914_InitialCreate.cs" line-rate="0" branch-rate="1">
                      <lines>
                        <line number="1" hits="0" branch="False" />
                      </lines>
                    </class>
                    <class name="ImagingFlow.Gateway.Persistence.Entities.DicomObject" filename="Persistence/Entities/DicomObject.cs" line-rate="0" branch-rate="1">
                      <lines>
                        <line number="1" hits="0" branch="False" />
                      </lines>
                    </class>
                    <class name="ImagingFlow.Gateway.Persistence.GatewayDbContext" filename="Persistence/GatewayDbContext.cs" line-rate="1" branch-rate="1">
                      <lines>
                        <line number="1" hits="1" branch="False" />
                      </lines>
                    </class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """);

        try
        {
            var packages = CoberturaCoverageParser.ParseFile(reportPath, DefaultExcludes, DefaultCorePackages);

            Assert.Equal(2, packages.Count);

            var core = Assert.Single(packages, package => package.Name == "ImagingFlow.Gateway.Core");
            Assert.True(core.IsCore);
            Assert.Equal(2, core.Counters.LinesValid);
            Assert.Equal(2, core.Counters.LinesCovered);
            Assert.Equal(2, core.Counters.BranchesValid);
            Assert.Equal(2, core.Counters.BranchesCovered);

            var persistence = Assert.Single(packages, package => package.Name == "ImagingFlow.Gateway.Persistence");
            Assert.True(persistence.IsCore);
            Assert.Equal(1, persistence.Counters.LinesValid);
            Assert.Equal(1, persistence.Counters.LinesCovered);
        }
        finally
        {
            DeleteReport(reportPath);
        }
    }

    [Fact]
    public void ParseFiles_DiscoversReportsInDirectory_AndMergesDuplicateClasses()
    {
        var directory = CreateTempDirectory();
        try
        {
            var first = Path.Combine(directory, "a", "coverage.cobertura.xml");
            var second = Path.Combine(directory, "b", "coverage.cobertura.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(first)!);
            Directory.CreateDirectory(Path.GetDirectoryName(second)!);

            File.WriteAllText(
                first,
                """
                <coverage>
                  <packages>
                    <package name="ImagingFlow.Gateway.Core">
                      <classes>
                        <class name="ImagingFlow.Gateway.Core.Options" filename="Core/Options.cs">
                          <lines>
                            <line number="1" hits="1" branch="False" />
                            <line number="2" hits="0" branch="False" />
                          </lines>
                        </class>
                      </classes>
                    </package>
                  </packages>
                </coverage>
                """);
            File.WriteAllText(
                second,
                """
                <coverage>
                  <packages>
                    <package name="ImagingFlow.Gateway.Core">
                      <classes>
                        <class name="ImagingFlow.Gateway.Core.Options" filename="Core/Options.cs">
                          <lines>
                            <line number="1" hits="0" branch="False" />
                            <line number="2" hits="3" branch="False" />
                          </lines>
                        </class>
                      </classes>
                    </package>
                  </packages>
                </coverage>
                """);

            var packages = CoberturaCoverageParser.ParseFiles([directory], DefaultExcludes, DefaultCorePackages);

            var core = Assert.Single(packages);
            Assert.Equal(2, core.Counters.LinesValid);
            Assert.Equal(2, core.Counters.LinesCovered);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ParseFiles_Throws_WhenNoReportFound()
    {
        var directory = CreateTempDirectory();
        try
        {
            var exception = Assert.Throws<FileNotFoundException>(
                () => CoberturaCoverageParser.ParseFiles([directory], DefaultExcludes, DefaultCorePackages));

            Assert.Contains("coverage.cobertura.xml", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ParseFiles_Throws_WhenPathMissing()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}");

        Assert.Throws<FileNotFoundException>(
            () => CoberturaCoverageParser.ParseFiles([missing], DefaultExcludes, DefaultCorePackages));
    }

    [Fact]
    public void ParseFiles_Throws_WhenNoPathsProvided()
    {
        Assert.Throws<ArgumentException>(
            () => CoberturaCoverageParser.ParseFiles([], DefaultExcludes, DefaultCorePackages));
    }

    [Fact]
    public void Evaluate_Passes_WhenThresholdsMet()
    {
        var packages = new[]
        {
            new PackageCoverage("ImagingFlow.Gateway.Core", new CoverageCounters(9, 10, 9, 10), IsCore: true),
            new PackageCoverage("ImagingFlow.Gateway.Api", new CoverageCounters(8, 10, 8, 10), IsCore: false),
        };

        var result = CoverageGateEvaluator.Evaluate(packages, new CoverageGateOptions());

        Assert.True(result.Passed);
        Assert.Empty(result.Failures);
        Assert.Equal(17, result.Overall.LinesCovered);
        Assert.Equal(20, result.Overall.LinesValid);
    }

    [Fact]
    public void Evaluate_Fails_WhenOverallLineCoverageBelowThreshold()
    {
        var packages = new[]
        {
            new PackageCoverage("ImagingFlow.Gateway.Api", new CoverageCounters(7, 10, 10, 10), IsCore: false),
        };

        var result = CoverageGateEvaluator.Evaluate(packages, new CoverageGateOptions());

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, failure => failure.Contains("Overall line coverage", StringComparison.Ordinal));
    }

    [Fact]
    public void Evaluate_Fails_WhenCorePackageBelowCoreThreshold()
    {
        var packages = new[]
        {
            new PackageCoverage("ImagingFlow.Gateway.Core", new CoverageCounters(85, 100, 95, 100), IsCore: true),
            new PackageCoverage("ImagingFlow.Gateway.Api", new CoverageCounters(100, 100, 100, 100), IsCore: false),
        };

        var result = CoverageGateEvaluator.Evaluate(packages, new CoverageGateOptions());

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, failure => failure.Contains("ImagingFlow.Gateway.Core line coverage", StringComparison.Ordinal));
        Assert.Contains(result.Failures, failure => failure.Contains("90.0%", StringComparison.Ordinal));
    }

    [Fact]
    public void Evaluate_Fails_WhenCoreBranchCoverageBelowCoreThreshold()
    {
        var packages = new[]
        {
            new PackageCoverage("ImagingFlow.Gateway.Core", new CoverageCounters(100, 100, 85, 100), IsCore: true),
        };

        var result = CoverageGateEvaluator.Evaluate(packages, new CoverageGateOptions());

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, failure => failure.Contains("ImagingFlow.Gateway.Core branch coverage", StringComparison.Ordinal));
    }

    [Fact]
    public void Evaluate_Fails_WhenNoCoverageData()
    {
        var result = CoverageGateEvaluator.Evaluate([], new CoverageGateOptions());

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, failure => failure.Contains("No coverage data", StringComparison.Ordinal));
    }

    [Fact]
    public void Evaluate_ThrowsForNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => CoverageGateEvaluator.Evaluate(null!, new CoverageGateOptions()));
        Assert.Throws<ArgumentNullException>(() => CoverageGateEvaluator.Evaluate([], null!));
    }

    [Fact]
    public void Run_ReturnsZero_AndWritesSummary_WhenGatePasses()
    {
        var reportPath = WriteReport(
            """
            <coverage>
              <packages>
                <package name="ImagingFlow.Gateway.Core">
                  <classes>
                    <class name="ImagingFlow.Gateway.Core.Options" filename="Core/Options.cs">
                      <lines>
                        <line number="1" hits="1" branch="False" />
                        <line number="2" hits="1" branch="True" condition-coverage="100% (2/2)" />
                      </lines>
                    </class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """);
        var summaryPath = Path.Combine(Path.GetTempPath(), $"coverage-summary-{Guid.NewGuid():N}.json");
        var output = new StringWriter();
        var error = new StringWriter();

        try
        {
            var exitCode = CoverageGateApplication.Run(
                ["--report", reportPath, "--summary", summaryPath],
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.Contains("Coverage gate passed.", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, error.ToString());
            Assert.True(File.Exists(summaryPath));
            var summary = File.ReadAllText(summaryPath);
            Assert.Contains("\"Passed\": true", summary, StringComparison.Ordinal);
            Assert.Contains("ImagingFlow.Gateway.Core", summary, StringComparison.Ordinal);
        }
        finally
        {
            DeleteReport(reportPath);
            if (File.Exists(summaryPath))
            {
                File.Delete(summaryPath);
            }
        }
    }

    [Fact]
    public void Run_ReturnsOne_WhenGateFails()
    {
        var reportPath = WriteReport(
            """
            <coverage>
              <packages>
                <package name="ImagingFlow.Gateway.Core">
                  <classes>
                    <class name="ImagingFlow.Gateway.Core.Options" filename="Core/Options.cs">
                      <lines>
                        <line number="1" hits="0" branch="False" />
                      </lines>
                    </class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """);
        var output = new StringWriter();
        var error = new StringWriter();

        try
        {
            var exitCode = CoverageGateApplication.Run(["--report", reportPath], output, error);

            Assert.Equal(1, exitCode);
            Assert.Contains("Coverage gate failed:", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteReport(reportPath);
        }
    }

    [Fact]
    public void Run_ReturnsTwo_ForUnknownArgument()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var exitCode = CoverageGateApplication.Run(["--unknown"], output, error);

        Assert.Equal(2, exitCode);
        Assert.Contains("Unknown argument", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Run_ReturnsTwo_ForInvalidPercentage()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var exitCode = CoverageGateApplication.Run(["--min-line", "150"], output, error);

        Assert.Equal(2, exitCode);
        Assert.Contains("Invalid value", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Run_ReturnsZero_ForHelp()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var exitCode = CoverageGateApplication.Run(["--help"], output, error);

        Assert.Equal(0, exitCode);
        Assert.Contains("Usage:", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, error.ToString());
    }

    private static string WriteReport(string xml)
    {
        var path = Path.Combine(Path.GetTempPath(), $"coverage-{Guid.NewGuid():N}.xml");
        File.WriteAllText(path, xml);
        return path;
    }

    private static void DeleteReport(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"coverage-gate-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
