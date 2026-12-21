using System.Globalization;

namespace ImagingFlow.Gateway.CoverageGate;

public static class CoverageGateEvaluator
{
    public static CoverageGateResult Evaluate(
        IReadOnlyList<PackageCoverage> packages,
        CoverageGateOptions options)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(options);

        var overall = CoverageCounters.Empty;
        foreach (var package in packages)
        {
            overall = overall.Add(package.Counters);
        }

        var failures = new List<string>();
        var packageResults = new List<PackageGateResult>();

        if (overall.LinesValid == 0)
        {
            failures.Add("No coverage data found after applying exclusions.");
            return new CoverageGateResult(false, overall, packageResults, failures);
        }

        CheckRate("Overall line coverage", overall.LineRate, options.MinLineRate, failures);
        CheckRate("Overall branch coverage", overall.BranchRate, options.MinBranchRate, failures);

        foreach (var package in packages.OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            var packageFailures = new List<string>();
            if (package.Counters.LinesValid > 0)
            {
                var lineThreshold = package.IsCore ? options.CoreMinLineRate : options.MinLineRate;
                CheckRate(
                    $"{package.Name} line coverage",
                    package.Counters.LineRate,
                    lineThreshold,
                    packageFailures);

                if (package.IsCore)
                {
                    CheckRate(
                        $"{package.Name} branch coverage",
                        package.Counters.BranchRate,
                        options.CoreMinBranchRate,
                        packageFailures);
                }
            }

            failures.AddRange(packageFailures);
            packageResults.Add(new PackageGateResult(package, packageFailures.Count == 0, packageFailures));
        }

        return new CoverageGateResult(failures.Count == 0, overall, packageResults, failures);
    }

    private static void CheckRate(string label, double rate, double threshold, List<string> failures)
    {
        if ((rate * 100.0) + 1e-9 < threshold)
        {
            failures.Add(FormattableString.Invariant(
                $"{label} {rate * 100.0:0.0}% is below required {threshold:0.0}%."));
        }
    }
}
