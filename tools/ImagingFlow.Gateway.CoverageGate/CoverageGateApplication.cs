using System.Globalization;
using System.Text.Json;
using System.Xml;

namespace ImagingFlow.Gateway.CoverageGate;

public static class CoverageGateApplication
{
    private const string DefaultReportPath = "artifacts/coverage";

    private static readonly JsonSerializerOptions SummaryJsonOptions = new()
    {
        WriteIndented = true,
    };

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        ParsedArguments parsed;
        try
        {
            parsed = ParseArguments(args);
        }
        catch (ArgumentException exception)
        {
            error.WriteLine(exception.Message);
            error.WriteLine(Usage);
            return 2;
        }

        if (parsed.ShowHelp)
        {
            output.WriteLine(Usage);
            return 0;
        }

        try
        {
            var packages = CoberturaCoverageParser.ParseFiles(
                parsed.ReportPaths,
                parsed.Options.ExcludePatterns,
                parsed.Options.CorePackages);
            var result = CoverageGateEvaluator.Evaluate(packages, parsed.Options);

            WriteSummary(result, parsed.Options, output);

            if (parsed.SummaryPath is not null)
            {
                WriteSummaryFile(result, parsed.SummaryPath);
            }

            if (!result.Passed)
            {
                error.WriteLine("Coverage gate failed:");
                foreach (var failure in result.Failures)
                {
                    error.WriteLine(FormattableString.Invariant($" - {failure}"));
                }

                return 1;
            }

            output.WriteLine("Coverage gate passed.");
            return 0;
        }
        catch (IOException exception)
        {
            error.WriteLine(exception.Message);
            return 2;
        }
        catch (UnauthorizedAccessException exception)
        {
            error.WriteLine(exception.Message);
            return 2;
        }
        catch (XmlException exception)
        {
            error.WriteLine(exception.Message);
            return 2;
        }
    }

    private static ParsedArguments ParseArguments(string[] args)
    {
        var reportPaths = new List<string>();
        var excludePatterns = new List<string>(CoverageGateOptions.DefaultExcludePatterns);
        var corePackages = new List<string>(CoverageGateOptions.DefaultCorePackages);
        var minLineRate = 80.0;
        var minBranchRate = 80.0;
        var coreMinLineRate = 90.0;
        var coreMinBranchRate = 90.0;
        string? summaryPath = null;
        var showHelp = false;

        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            switch (argument)
            {
                case "--help":
                case "-h":
                    showHelp = true;
                    break;
                case "--report":
                    reportPaths.Add(ReadValue(args, ref index, argument));
                    break;
                case "--exclude":
                    excludePatterns.Add(ReadValue(args, ref index, argument));
                    break;
                case "--core-package":
                    corePackages.Add(ReadValue(args, ref index, argument));
                    break;
                case "--summary":
                    summaryPath = ReadValue(args, ref index, argument);
                    break;
                case "--min-line":
                    minLineRate = ParsePercentage(ReadValue(args, ref index, argument), argument);
                    break;
                case "--min-branch":
                    minBranchRate = ParsePercentage(ReadValue(args, ref index, argument), argument);
                    break;
                case "--core-min-line":
                    coreMinLineRate = ParsePercentage(ReadValue(args, ref index, argument), argument);
                    break;
                case "--core-min-branch":
                    coreMinBranchRate = ParsePercentage(ReadValue(args, ref index, argument), argument);
                    break;
                default:
                    throw new ArgumentException($"Unknown argument: '{argument}'.", nameof(args));
            }
        }

        if (reportPaths.Count == 0)
        {
            reportPaths.Add(DefaultReportPath);
        }

        var options = new CoverageGateOptions
        {
            MinLineRate = minLineRate,
            MinBranchRate = minBranchRate,
            CoreMinLineRate = coreMinLineRate,
            CoreMinBranchRate = coreMinBranchRate,
            ExcludePatterns = excludePatterns,
            CorePackages = corePackages,
        };

        return new ParsedArguments(reportPaths, options, summaryPath, showHelp);
    }

    private static string ReadValue(string[] args, ref int index, string argument)
    {
        if (index + 1 >= args.Length)
        {
            throw new ArgumentException($"Missing value for argument '{argument}'.", nameof(args));
        }

        index++;
        var value = args[index];
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"Value for argument '{argument}' must not be empty.", nameof(args));
        }

        return value;
    }

    private static double ParsePercentage(string value, string argument)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            || parsed < 0.0
            || parsed > 100.0)
        {
            throw new ArgumentException(
                FormattableString.Invariant(
                    $"Invalid value for '{argument}': '{value}'. Expected a number between 0 and 100."),
                nameof(value));
        }

        return parsed;
    }

    private static void WriteSummary(CoverageGateResult result, CoverageGateOptions options, TextWriter output)
    {
        output.WriteLine(FormattableString.Invariant(
            $"Coverage gate summary (excluded: {string.Join(", ", options.ExcludePatterns)})"));

        foreach (var packageResult in result.Packages)
        {
            var package = packageResult.Package;
            var requirement = package.IsCore
                ? FormattableString.Invariant(
                    $"core >= {options.CoreMinLineRate:0.0}% line / {options.CoreMinBranchRate:0.0}% branch")
                : FormattableString.Invariant($"module >= {options.MinLineRate:0.0}% line");
            output.WriteLine(FormattableString.Invariant(
                $"Package: {package.Name} | lines {package.Counters.LinesCovered}/{package.Counters.LinesValid} ({package.Counters.LineRate * 100.0:0.0}%) | branches {package.Counters.BranchesCovered}/{package.Counters.BranchesValid} ({package.Counters.BranchRate * 100.0:0.0}%) | {requirement} | {(packageResult.Passed ? "PASS" : "FAIL")}"));
        }

        output.WriteLine(FormattableString.Invariant(
            $"Overall: lines {result.Overall.LinesCovered}/{result.Overall.LinesValid} ({result.Overall.LineRate * 100.0:0.0}%) | branches {result.Overall.BranchesCovered}/{result.Overall.BranchesValid} ({result.Overall.BranchRate * 100.0:0.0}%) | >= {options.MinLineRate:0.0}% line / {options.MinBranchRate:0.0}% branch | {(result.Passed ? "PASS" : "FAIL")}"));
    }

    private static void WriteSummaryFile(CoverageGateResult result, string summaryPath)
    {
        var directory = Path.GetDirectoryName(summaryPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var document = new CoverageSummaryDocument(
            result.Passed,
            ToDocument(result.Overall),
            result.Packages
                .Select(packageResult => new PackageSummaryDocument(
                    packageResult.Package.Name,
                    packageResult.Package.IsCore,
                    packageResult.Package.Counters.LinesCovered,
                    packageResult.Package.Counters.LinesValid,
                    packageResult.Package.Counters.LineRate,
                    packageResult.Package.Counters.BranchesCovered,
                    packageResult.Package.Counters.BranchesValid,
                    packageResult.Package.Counters.BranchRate,
                    packageResult.Passed))
                .ToArray(),
            result.Failures);

        var json = JsonSerializer.Serialize(document, SummaryJsonOptions);
        File.WriteAllText(summaryPath, json);
    }

    private static CoverageCountersDocument ToDocument(CoverageCounters counters) =>
        new(
            counters.LinesCovered,
            counters.LinesValid,
            counters.LineRate,
            counters.BranchesCovered,
            counters.BranchesValid,
            counters.BranchRate);

    private const string Usage = """
        Usage: ImagingFlow.Gateway.CoverageGate [options]

        Options:
          --report <path>          Cobertura XML file or directory to scan (repeatable; default: artifacts/coverage)
          --exclude <pattern>      Filename substring to exclude (repeatable; defaults: Persistence/Migrations/, Persistence/Entities/)
          --core-package <name>    Package name that must meet core thresholds (repeatable)
          --min-line <percent>     Minimum overall/module line coverage percentage (default: 80)
          --min-branch <percent>   Minimum overall branch coverage percentage (default: 80)
          --core-min-line <percent>   Minimum core package line coverage percentage (default: 90)
          --core-min-branch <percent> Minimum core package branch coverage percentage (default: 90)
          --summary <path>         Write a JSON summary to the given path
          --help, -h               Show this help
        """;

    private sealed record ParsedArguments(
        IReadOnlyList<string> ReportPaths,
        CoverageGateOptions Options,
        string? SummaryPath,
        bool ShowHelp);

    private sealed record CoverageSummaryDocument(
        bool Passed,
        CoverageCountersDocument Overall,
        IReadOnlyList<PackageSummaryDocument> Packages,
        IReadOnlyList<string> Failures);

    private sealed record CoverageCountersDocument(
        int LinesCovered,
        int LinesValid,
        double LineRate,
        int BranchesCovered,
        int BranchesValid,
        double BranchRate);

    private sealed record PackageSummaryDocument(
        string Name,
        bool IsCore,
        int LinesCovered,
        int LinesValid,
        double LineRate,
        int BranchesCovered,
        int BranchesValid,
        double BranchRate,
        bool Passed);
}
