using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class DeidentificationProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public DeidentificationProfileType ProfileType { get; set; } = DeidentificationProfileType.StrictSafeHarbor;

    public string BasicProfile { get; set; } = string.Empty;

    public string OptionFlags { get; set; } = "{}";

    public int? DateShiftDays { get; set; }

    public string RuleTableVersion { get; set; } = string.Empty;

    public string RuleSnapshotHash { get; set; } = string.Empty;

    public int Version { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
