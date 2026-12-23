using System.Reflection;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Infrastructure.Hosting;
using ImagingFlow.Gateway.Infrastructure.Modules;

namespace ImagingFlow.Gateway.UnitTests.Architecture;

public sealed class GatewayModuleCatalogTests
{
    private static readonly string[] ExpectedModuleNames =
    [
        "Api",
        "Auth",
        "Backup",
        "Delivery",
        "Diagnostics",
        "Dicom",
        "Ingestion",
        "Jobs",
        "Licensing",
        "Lifecycle",
        "Nodes",
        "Observability",
        "Persistence",
        "Research",
        "Routing",
        "Security",
        "Storage",
    ];

    [Fact]
    public void Discover_ShouldFindAllDomainModules()
    {
        var assemblies = ExpectedModuleNames
            .Select(name => Assembly.Load($"ImagingFlow.Gateway.{name}"))
            .ToArray();

        var modules = GatewayModuleCatalog.Discover(assemblies);

        Assert.Equal(ExpectedModuleNames, modules.Select(module => module.Name));
    }

    [Fact]
    public void Discover_ShouldIgnoreSharedProjects()
    {
        Assembly[] assemblies =
        [
            typeof(GatewayOptions).Assembly,
            typeof(GatewayHostConfiguration).Assembly,
        ];

        var modules = GatewayModuleCatalog.Discover(assemblies);

        Assert.Empty(modules);
    }

    [Fact]
    public void Discover_ShouldDeduplicateAssemblies()
    {
        var assembly = Assembly.Load("ImagingFlow.Gateway.Dicom");

        var modules = GatewayModuleCatalog.Discover([assembly, assembly]);

        var module = Assert.Single(modules);
        Assert.Equal("Dicom", module.Name);
    }

    [Fact]
    public void Discover_ShouldReturnEmpty_WhenNoAssembliesProvided()
    {
        var modules = GatewayModuleCatalog.Discover([]);

        Assert.Empty(modules);
    }

    [Fact]
    public void Discover_ThrowsForNullAssemblies()
    {
        Assert.Throws<ArgumentNullException>(() => GatewayModuleCatalog.Discover(null!));
    }
}
