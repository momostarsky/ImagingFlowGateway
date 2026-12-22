namespace ImagingFlow.Gateway.CoverageGate;

public readonly record struct CoverageCounters(
    int LinesCovered,
    int LinesValid,
    int BranchesCovered,
    int BranchesValid)
{
    public static CoverageCounters Empty => new(0, 0, 0, 0);

    public double LineRate => LinesValid == 0 ? 1.0 : (double)LinesCovered / LinesValid;

    public double BranchRate => BranchesValid == 0 ? 1.0 : (double)BranchesCovered / BranchesValid;

    public CoverageCounters Add(CoverageCounters other) =>
        new(
            LinesCovered + other.LinesCovered,
            LinesValid + other.LinesValid,
            BranchesCovered + other.BranchesCovered,
            BranchesValid + other.BranchesValid);
}

public sealed record PackageCoverage(string Name, CoverageCounters Counters, bool IsCore);

public sealed record PackageGateResult(PackageCoverage Package, bool Passed, IReadOnlyList<string> Failures);

public sealed record CoverageGateResult(
    bool Passed,
    CoverageCounters Overall,
    IReadOnlyList<PackageGateResult> Packages,
    IReadOnlyList<string> Failures);

public sealed class CoverageGateOptions
{
    public static IReadOnlyList<string> DefaultExcludePatterns { get; } =
    [
        "Persistence/Migrations/",
        "Persistence/Entities/",
        "/obj/",
        "ImagingFlow.Gateway.ApiHost/",
    ];

    public static IReadOnlyList<string> DefaultCorePackages { get; } =
    [
        "ImagingFlow.Gateway.Core",
        "ImagingFlow.Gateway.Infrastructure",
        "ImagingFlow.Gateway.Dicom",
        "ImagingFlow.Gateway.Storage",
        "ImagingFlow.Gateway.Research",
        "ImagingFlow.Gateway.Routing",
        "ImagingFlow.Gateway.Jobs",
        "ImagingFlow.Gateway.Security",
        "ImagingFlow.Gateway.Licensing",
        "ImagingFlow.Gateway.Lifecycle",
        "ImagingFlow.Gateway.Auth",
        "ImagingFlow.Gateway.Persistence",
    ];

    public double MinLineRate { get; init; } = 80.0;

    public double MinBranchRate { get; init; } = 80.0;

    public double CoreMinLineRate { get; init; } = 90.0;

    public double CoreMinBranchRate { get; init; } = 90.0;

    public IReadOnlyList<string> ExcludePatterns { get; init; } = DefaultExcludePatterns;

    public IReadOnlyList<string> CorePackages { get; init; } = DefaultCorePackages;
}
