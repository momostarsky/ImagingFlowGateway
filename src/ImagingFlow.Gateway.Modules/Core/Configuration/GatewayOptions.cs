namespace ImagingFlow.Gateway.Core.Configuration;

public sealed class GatewayOptions
{
    public const string SectionName = "Gateway";

    public string InstanceName { get; set; } = "ImagingFlow Gateway";

    public string EnvironmentName { get; set; } = "Production";

    public string DataRootPath { get; set; } = "./data";
}
