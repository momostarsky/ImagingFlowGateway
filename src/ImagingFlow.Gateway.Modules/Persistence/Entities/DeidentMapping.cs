using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class DeidentMapping
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ExportJobId { get; set; }

    public DeidentEntityType EntityType { get; set; } = DeidentEntityType.OtherUid;

    public string SourceKey { get; set; } = string.Empty;

    public string SourceKeyHash { get; set; } = string.Empty;

    public string TargetValue { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
