using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Research.Deidentification;

public sealed record ResolvedDeidentificationProfile(
    Guid Id,
    string Name,
    DeidentificationProfileType ProfileType,
    string BasicProfile,
    int Version,
    string RuleTableVersion,
    string RuleSnapshotHash,
    DeidentificationOptionFlags Options,
    int? DateShiftDays,
    RuleTable Table)
{
    public bool IsLongitudinal
        => ProfileType == DeidentificationProfileType.LongitudinalShift
            || Options.RetainLongitudinalTemporalInformation;

    public string MethodDescription
        => $"{Name} v{Version} ({ProfileType})";
}

public static class DeidentificationProfileResolver
{
    public static ResolvedDeidentificationProfile Resolve(
        DeidentificationProfileDefinition definition,
        RuleTableRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(registry);
        var table = registry.GetTable(definition.RuleTableVersion);
        var currentHash = registry.GetSnapshotHash(definition.RuleTableVersion);
        if (!string.Equals(currentHash, definition.RuleSnapshotHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new RuleTableValidationException(
                $"Profile '{definition.Name}' v{definition.Version} rule snapshot hash mismatch.");
        }

        return new ResolvedDeidentificationProfile(
            definition.Id,
            definition.Name,
            definition.ProfileType,
            definition.BasicProfile,
            definition.Version,
            definition.RuleTableVersion,
            definition.RuleSnapshotHash,
            DeidentificationProfileService.DeserializeOptions(definition.OptionFlags),
            definition.DateShiftDays,
            table);
    }
}
