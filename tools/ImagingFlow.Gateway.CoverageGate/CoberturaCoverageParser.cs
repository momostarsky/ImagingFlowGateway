using System.Globalization;
using System.Xml.Linq;

namespace ImagingFlow.Gateway.CoverageGate;

public static class CoberturaCoverageParser
{
    public static IReadOnlyList<PackageCoverage> ParseFiles(
        IEnumerable<string> reportPaths,
        IReadOnlyList<string> excludePatterns,
        IReadOnlyList<string> corePackages)
    {
        ArgumentNullException.ThrowIfNull(reportPaths);
        ArgumentNullException.ThrowIfNull(excludePatterns);
        ArgumentNullException.ThrowIfNull(corePackages);

        var paths = reportPaths.ToArray();
        if (paths.Length == 0)
        {
            throw new ArgumentException("At least one coverage report path is required.", nameof(reportPaths));
        }

        var reportFiles = new List<string>();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Coverage report path must not be empty.", nameof(reportPaths));
            }

            if (File.Exists(path))
            {
                reportFiles.Add(path);
                continue;
            }

            if (Directory.Exists(path))
            {
                var discovered = Directory
                    .EnumerateFiles(path, "coverage.cobertura.xml", SearchOption.AllDirectories)
                    .OrderBy(file => file, StringComparer.Ordinal)
                    .ToArray();

                if (discovered.Length == 0)
                {
                    throw new FileNotFoundException(
                        $"No coverage.cobertura.xml files were found under '{path}'.",
                        path);
                }

                reportFiles.AddRange(discovered);
                continue;
            }

            throw new FileNotFoundException($"Coverage report not found: '{path}'.", path);
        }

        var accumulator = new CoverageAccumulator(excludePatterns);
        foreach (var reportFile in reportFiles)
        {
            accumulator.AddReport(reportFile);
        }

        return accumulator.BuildPackages(corePackages);
    }

    public static IReadOnlyList<PackageCoverage> ParseFile(
        string reportPath,
        IReadOnlyList<string> excludePatterns,
        IReadOnlyList<string> corePackages)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        ArgumentNullException.ThrowIfNull(excludePatterns);
        ArgumentNullException.ThrowIfNull(corePackages);

        return ParseFiles([reportPath], excludePatterns, corePackages);
    }

    private sealed class CoverageAccumulator
    {
        private readonly IReadOnlyList<string> _excludePatterns;
        private readonly Dictionary<string, ClassAccumulator> _classes = new(StringComparer.Ordinal);

        public CoverageAccumulator(IReadOnlyList<string> excludePatterns)
        {
            _excludePatterns = excludePatterns;
        }

        public void AddReport(string reportPath)
        {
            var document = XDocument.Load(reportPath);

            foreach (var packageElement in document.Descendants().Where(element => element.Name.LocalName == "package"))
            {
                var packageName = packageElement.Attribute("name")?.Value ?? "Unknown";

                foreach (var classElement in packageElement.Descendants().Where(element => element.Name.LocalName == "class"))
                {
                    var className = classElement.Attribute("name")?.Value ?? "Unknown";
                    var filename = classElement.Attribute("filename")?.Value ?? string.Empty;

                    if (IsExcluded(filename))
                    {
                        continue;
                    }

                    var classKey = string.Concat(packageName, "|", className, "|", filename);
                    if (!_classes.TryGetValue(classKey, out var classAccumulator))
                    {
                        classAccumulator = new ClassAccumulator(packageName);
                        _classes.Add(classKey, classAccumulator);
                    }

                    foreach (var lineElement in classElement.Descendants().Where(element => element.Name.LocalName == "line"))
                    {
                        var lineNumber = ParseInt(lineElement.Attribute("number")?.Value);
                        var hits = ParseInt(lineElement.Attribute("hits")?.Value);
                        var isBranch = string.Equals(
                            lineElement.Attribute("branch")?.Value,
                            "true",
                            StringComparison.OrdinalIgnoreCase);
                        var (branchCovered, branchValid) = isBranch
                            ? ParseConditionCoverage(lineElement.Attribute("condition-coverage")?.Value)
                            : (0, 0);

                        classAccumulator.AddLine(lineNumber, hits, branchCovered, branchValid);
                    }
                }
            }
        }

        public PackageCoverage[] BuildPackages(IReadOnlyList<string> corePackages)
        {
            var coreSet = new HashSet<string>(corePackages, StringComparer.Ordinal);
            var packageCounters = new Dictionary<string, CoverageCounters>(StringComparer.Ordinal);

            foreach (var classAccumulator in _classes.Values)
            {
                var counters = classAccumulator.ToCounters();
                if (packageCounters.TryGetValue(classAccumulator.PackageName, out var existing))
                {
                    packageCounters[classAccumulator.PackageName] = existing.Add(counters);
                }
                else
                {
                    packageCounters.Add(classAccumulator.PackageName, counters);
                }
            }

            return packageCounters
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new PackageCoverage(pair.Key, pair.Value, coreSet.Contains(pair.Key)))
                .ToArray();
        }

        private bool IsExcluded(string filename)
        {
            var normalized = filename.Replace('\\', '/');
            foreach (var pattern in _excludePatterns)
            {
                if (!string.IsNullOrEmpty(pattern)
                    && normalized.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private sealed class ClassAccumulator
    {
        private readonly Dictionary<int, LineAccumulator> _lines = new();

        public ClassAccumulator(string packageName)
        {
            PackageName = packageName;
        }

        public string PackageName { get; }

        public void AddLine(int lineNumber, int hits, int branchCovered, int branchValid)
        {
            if (_lines.TryGetValue(lineNumber, out var existing))
            {
                existing.Merge(hits, branchCovered, branchValid);
                return;
            }

            _lines.Add(lineNumber, new LineAccumulator(hits, branchCovered, branchValid));
        }

        public CoverageCounters ToCounters()
        {
            var linesCovered = 0;
            var linesValid = 0;
            var branchesCovered = 0;
            var branchesValid = 0;

            foreach (var line in _lines.Values)
            {
                linesValid++;
                if (line.Hits > 0)
                {
                    linesCovered++;
                }

                branchesCovered += line.BranchCovered;
                branchesValid += line.BranchValid;
            }

            return new CoverageCounters(linesCovered, linesValid, branchesCovered, branchesValid);
        }
    }

    private sealed class LineAccumulator
    {
        public LineAccumulator(int hits, int branchCovered, int branchValid)
        {
            Hits = hits;
            BranchCovered = branchCovered;
            BranchValid = branchValid;
        }

        public int Hits { get; private set; }

        public int BranchCovered { get; private set; }

        public int BranchValid { get; private set; }

        public void Merge(int hits, int branchCovered, int branchValid)
        {
            Hits = Math.Max(Hits, hits);
            BranchCovered = Math.Max(BranchCovered, branchCovered);
            BranchValid = Math.Max(BranchValid, branchValid);
        }
    }

    private static int ParseInt(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;

    private static (int Covered, int Valid) ParseConditionCoverage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return (0, 0);
        }

        var open = value.IndexOf('(', StringComparison.Ordinal);
        var slash = value.IndexOf('/', StringComparison.Ordinal);
        var close = value.IndexOf(')', StringComparison.Ordinal);
        if (open < 0 || slash < 0 || close < 0 || slash <= open || close <= slash)
        {
            return (0, 0);
        }

        var coveredText = value.AsSpan(open + 1, slash - open - 1).Trim();
        var validText = value.AsSpan(slash + 1, close - slash - 1).Trim();
        if (int.TryParse(coveredText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var covered)
            && int.TryParse(validText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var valid))
        {
            return (covered, valid);
        }

        return (0, 0);
    }
}
