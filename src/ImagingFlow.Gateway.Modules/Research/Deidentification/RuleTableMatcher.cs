using FellowOakDicom;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Research.Deidentification;

/// <summary>按声明式规则表解析标签动作：先匹配显式规则，未覆盖标签默认移除。</summary>
public static class RuleTableMatcher
{
    private static readonly TagRule DefaultRemove = new()
    {
        Tag = "*",
        Action = "REMOVE",
        Reason = "DefaultRemove",
    };

    public static TagRule Resolve(
        RuleTable table,
        DicomTag tag,
        string vr,
        DeidentificationOptionFlags options,
        string scope)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(options);

        var formattedTag = FormatTag(tag);
        var isPrivate = (tag.Group & 1) == 1;
        if (isPrivate)
        {
            if (!options.RetainSafePrivate)
            {
                return DefaultRemove;
            }

            foreach (var rule in table.Rules)
            {
                if (OptionEnabled(rule.Option, options)
                    && string.Equals(rule.Tag, formattedTag, StringComparison.OrdinalIgnoreCase)
                    && rule.ParsedAction == TagAction.Keep
                    && rule.AppliesToScope(scope))
                {
                    return rule;
                }
            }

            return DefaultRemove;
        }

        foreach (var rule in table.Rules)
        {
            if (!OptionEnabled(rule.Option, options))
            {
                continue;
            }

            if (!TagMatches(rule, formattedTag))
            {
                continue;
            }

            if (!VrMatches(rule, vr))
            {
                continue;
            }

            if (!ScopeMatches(rule, scope))
            {
                continue;
            }

            return rule;
        }

        return DefaultRemove;
    }

    public static string FormatTag(DicomTag tag)
        => $"{tag.Group:X4},{tag.Element:X4}";

    public static bool OptionEnabled(string? option, DeidentificationOptionFlags options)
    {
        if (string.IsNullOrWhiteSpace(option))
        {
            return true;
        }

        return option.Trim() switch
        {
            "RetainSafePrivate" => options.RetainSafePrivate,
            "RetainUIDs" => options.RetainUiDs,
            "RetainDeviceIdentity" => options.RetainDeviceIdentity,
            "RetainInstitutionIdentity" => options.RetainInstitutionIdentity,
            "RetainPatientCharacteristics" => options.RetainPatientCharacteristics,
            "RetainLongitudinalTemporalInformation" => options.RetainLongitudinalTemporalInformation,
            "CleanDescriptors" => options.CleanDescriptors,
            "CleanStructuredContent" => options.CleanStructuredContent,
            _ => false,
        };
    }

    private static bool TagMatches(TagRule rule, string formattedTag)
    {
        var ruleTag = rule.Tag.Trim();
        if (ruleTag == "*")
        {
            return true;
        }

        if (ruleTag == "PRIVATE")
        {
            return (int.Parse(formattedTag[..4], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture) & 1) == 1;
        }

        return string.Equals(ruleTag, formattedTag, StringComparison.OrdinalIgnoreCase);
    }

    private static bool VrMatches(TagRule rule, string vr)
    {
        if (rule.Vr is null || rule.Vr.Count == 0)
        {
            return true;
        }

        foreach (var candidate in rule.Vr)
        {
            if (string.Equals(candidate.Trim(), vr, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ScopeMatches(TagRule rule, string scope)
    {
        if (rule.AppliesTo is null || rule.AppliesTo.Count == 0)
        {
            return true;
        }

        foreach (var candidate in rule.AppliesTo)
        {
            var normalized = candidate.Trim();
            if (string.Equals(normalized, "all", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(normalized, scope, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(scope, "dataset", StringComparison.OrdinalIgnoreCase)
                && string.Equals(normalized, "nested", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
