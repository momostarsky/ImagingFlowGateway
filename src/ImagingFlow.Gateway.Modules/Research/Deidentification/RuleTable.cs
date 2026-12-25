using System.Text.Json.Serialization;

namespace ImagingFlow.Gateway.Research.Deidentification;

public enum TagAction
{
    Remove,
    Dummy,
    DateZero,
    DateShift,
    AgeGeneralize,
    CleanText,
    UidRemap,
    Keep,
}

public sealed class RuleTable
{
    public string Version { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public bool SafeHarborDeclared { get; set; }

    public List<TagRule> Rules { get; set; } = [];
}

public sealed class TagRule
{
    public string Tag { get; set; } = string.Empty;

    public List<string>? Vr { get; set; }

    public string Action { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;

    public string? Option { get; set; }

    public List<string>? AppliesTo { get; set; }

    [JsonIgnore]
    public TagAction ParsedAction => ParseAction(Action);

    public static TagAction ParseAction(string action)
    {
        var normalized = (action ?? string.Empty).Replace("_", string.Empty, StringComparison.Ordinal).Trim();
        if (Enum.TryParse<TagAction>(normalized, ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        throw new RuleTableValidationException($"Unknown action '{action}'.");
    }

    public bool AppliesToScope(string scope)
        => AppliesTo is null || AppliesTo.Count == 0
            || AppliesTo.Contains(scope, StringComparer.OrdinalIgnoreCase)
            || AppliesTo.Contains("all", StringComparer.OrdinalIgnoreCase);
}

public sealed class RuleTableValidationException : Exception
{
    public RuleTableValidationException(string message)
        : base(message)
    {
    }
}

public static class RuleTableVersions
{
    public const string Ps315AnnexE = "ps315-annex-e.v1";
    public const string HipaaSafeHarbor18 = "hipaa-safe-harbor-18.v1";
    public const string Default = Ps315AnnexE;

    public static IReadOnlyList<string> All { get; } = [Ps315AnnexE, HipaaSafeHarbor18];
}
