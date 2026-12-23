using Microsoft.Extensions.DependencyInjection;

namespace ImagingFlow.Gateway.Diagnostics;

public static class DiagnosticsConfiguration
{
    public static IServiceCollection AddGatewayDiagnostics(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<BundleBuilder>();
        return services;
    }
}
