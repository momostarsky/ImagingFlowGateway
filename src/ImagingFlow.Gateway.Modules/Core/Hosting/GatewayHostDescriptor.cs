using ImagingFlow.Gateway.Core.Configuration;

namespace ImagingFlow.Gateway.Core.Hosting;

public enum GatewayHostRole
{
    Api,
    Worker,
}

public sealed record GatewayHostDescriptor(
    GatewayHostRole Role,
    string ServiceName,
    GatewayOptions Options,
    Uri? ListenUrl);
