using System.Reflection;
using ImagingFlow.Gateway.Core.Modules;

namespace ImagingFlow.Gateway.Infrastructure.Modules;

public static class GatewayModuleCatalog
{
    public static IReadOnlyList<IGatewayModule> Discover(IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);

        return assemblies
            .Distinct()
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false }
                && typeof(IGatewayModule).IsAssignableFrom(type))
            .Select(type => (IGatewayModule)Activator.CreateInstance(type)!)
            .OrderBy(module => module.Name, StringComparer.Ordinal)
            .ToArray();
    }
}
