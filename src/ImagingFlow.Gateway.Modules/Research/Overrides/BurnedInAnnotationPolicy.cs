using FellowOakDicom;

namespace ImagingFlow.Gateway.Research.OverridePolicy;

public sealed record BurnedInPolicyDecision(
    bool IsHighRisk,
    bool BlockedByDefault,
    string? RiskCode,
    string? Reason)
{
    public static BurnedInPolicyDecision None { get; } = new(false, false, null, null);
}

/// <summary>烧录信息风险纯规则：BurnedInAnnotation=YES 或 US/SC/ES 默认阻断，需显式放行。</summary>
public static class BurnedInAnnotationPolicy
{
    public const string HighRiskCode = "HIGH_BURNED_IN_PHI_RISK";

    private static readonly HashSet<string> HighRiskModalities = new(StringComparer.OrdinalIgnoreCase)
    {
        "US", "SC", "ES",
    };

    public static BurnedInPolicyDecision Evaluate(DicomDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var modality = dataset.GetSingleValueOrDefault(DicomTag.Modality, string.Empty);
        var burnedIn = dataset.GetSingleValueOrDefault(DicomTag.BurnedInAnnotation, string.Empty);
        return Evaluate(modality, burnedIn);
    }

    public static BurnedInPolicyDecision Evaluate(string? modality, string? burnedInAnnotation)
    {
        var normalizedBurned = (burnedInAnnotation ?? string.Empty).Trim();
        if (string.Equals(normalizedBurned, "YES", StringComparison.OrdinalIgnoreCase))
        {
            return new BurnedInPolicyDecision(
                true,
                true,
                HighRiskCode,
                "BurnedInAnnotation=YES");
        }

        var normalizedModality = (modality ?? string.Empty).Trim();
        if (normalizedModality.Length > 0 && HighRiskModalities.Contains(normalizedModality))
        {
            return new BurnedInPolicyDecision(
                true,
                true,
                HighRiskCode,
                $"modality={normalizedModality.ToUpperInvariant()}");
        }

        return BurnedInPolicyDecision.None;
    }
}
