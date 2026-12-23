namespace ImagingFlow.Gateway.UnitTests.Architecture;

public sealed class ModuleDependencyRulesTests
{
    private const string CoreProject = "ImagingFlow.Gateway.Core";
    private const string InfrastructureProject = "ImagingFlow.Gateway.Infrastructure";
    private const string ApiHostProject = "ImagingFlow.Gateway.ApiHost";
    private const string WorkerHostProject = "ImagingFlow.Gateway.WorkerHost";

    private static readonly string[] DomainModules =
    [
        "Dicom",
        "Ingestion",
        "Storage",
        "Persistence",
        "Jobs",
        "Routing",
        "Delivery",
        "Nodes",
        "Lifecycle",
        "Research",
        "Api",
        "Observability",
        "Security",
        "Licensing",
        "Diagnostics",
        "Auth",
        "Backup",
    ];

    public static TheoryData<string> DomainModuleNames => new(DomainModules);

    [Fact]
    public void Core_ShouldNotReferenceAnyProductProject()
    {
        var references = RepositoryLayout.ReadProjectReferences(
            RepositoryLayout.ModuleProjectPath("Core"));

        Assert.Empty(references);
    }

    [Fact]
    public void Infrastructure_ShouldReferenceOnlyCore()
    {
        var references = RepositoryLayout.ReadProjectReferences(
            RepositoryLayout.ModuleProjectPath("Infrastructure"));

        Assert.Equal(new[] { CoreProject }, references);
    }

    [Theory]
    [MemberData(nameof(DomainModuleNames))]
    public void DomainModule_ShouldReferenceOnlyCore_AtSkeletonBaseline(string moduleName)
    {
        var projectPath = RepositoryLayout.ModuleProjectPath(moduleName);
        Assert.True(File.Exists(projectPath), $"Missing module project: {projectPath}");

        var references = RepositoryLayout.ReadProjectReferences(projectPath);

        Assert.Equal(new[] { CoreProject }, references);
    }

    [Fact]
    public void Modules_ShouldNotReferenceHostProjects()
    {
        var moduleDirectory = Path.Combine(RepositoryLayout.SrcDirectory, "ImagingFlow.Gateway.Modules");

        foreach (var projectPath in RepositoryLayout.FindProjectFiles(moduleDirectory))
        {
            var references = RepositoryLayout.ReadProjectReferences(projectPath);
            Assert.DoesNotContain(ApiHostProject, references);
            Assert.DoesNotContain(WorkerHostProject, references);
        }
    }

    [Fact]
    public void Hosts_ShouldReferenceCoreInfrastructureAndAllDomainModules()
    {
        var apiReferences = RepositoryLayout.ReadProjectReferences(
            RepositoryLayout.HostProjectPath("ApiHost"));
        var workerReferences = RepositoryLayout.ReadProjectReferences(
            RepositoryLayout.HostProjectPath("WorkerHost"));

        Assert.Contains(CoreProject, apiReferences);
        Assert.Contains(InfrastructureProject, apiReferences);
        Assert.Contains(CoreProject, workerReferences);
        Assert.Contains(InfrastructureProject, workerReferences);

        var hostReferences = apiReferences
            .Concat(workerReferences)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var moduleName in DomainModules)
        {
            var expectedProject = $"ImagingFlow.Gateway.{moduleName}";
            Assert.Contains(expectedProject, hostReferences);
        }
    }

    [Fact]
    public void AllProjectReferences_ShouldPointToExistingProductProjects()
    {
        var existingProjects = RepositoryLayout
            .FindProjectFiles(RepositoryLayout.SrcDirectory)
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var projectPath in RepositoryLayout.FindProjectFiles(RepositoryLayout.SrcDirectory))
        {
            var references = RepositoryLayout.ReadProjectReferences(projectPath);
            foreach (var reference in references)
            {
                Assert.StartsWith("ImagingFlow.Gateway.", reference, StringComparison.Ordinal);
                Assert.Contains(reference, existingProjects);
            }
        }
    }
}
