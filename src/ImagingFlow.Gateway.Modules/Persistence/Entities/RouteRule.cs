namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class RouteRule
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public int Priority { get; set; }

    public string Conditions { get; set; } = "{}";

    public Guid[] DestinationIds { get; set; } = [];

    public bool Enabled { get; set; } = true;
}
