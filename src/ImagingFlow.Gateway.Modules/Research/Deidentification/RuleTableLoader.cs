using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ImagingFlow.Gateway.Research.Deidentification;

/// <summary>加载内嵌规则表并执行完整性校验（非法规则导致启动/加载失败）。</summary>
public static partial class RuleTableLoader
{
    public static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    private static readonly HashSet<string> ValidActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "REMOVE", "DUMMY", "DATE_ZERO", "DATE_SHIFT", "AGE_GENERALIZE", "CLEAN_TEXT", "UID_REMAP", "KEEP",
    };

    private static readonly HashSet<string> ValidVrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "AE", "AS", "AT", "CS", "DA", "DS", "DT", "FD", "FL", "IS", "LO", "LT", "OB", "OD", "OF", "OL",
        "OV", "OW", "PN", "SH", "SL", "SQ", "SS", "ST", "SV", "TM", "UC", "UI", "UL", "UN", "UR", "US", "UT", "UV",
    };

    private static readonly HashSet<string> ValidScopes = new(StringComparer.OrdinalIgnoreCase)
    {
        "dataset", "nested", "filemeta", "all",
    };

    private static readonly HashSet<string> SafeUidTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "0008,0016", "0008,1150", "0002,0002", "0002,0010", "0002,0012",
    };

    private static readonly Dictionary<string, string> EmbeddedResources = new(StringComparer.Ordinal)
    {
        [RuleTableVersions.Ps315AnnexE] = "ImagingFlow.Gateway.Research.Deidentification.RuleTables.ps315-annex-e.v1.json",
        [RuleTableVersions.HipaaSafeHarbor18] = "ImagingFlow.Gateway.Research.Deidentification.RuleTables.hipaa-safe-harbor-18.v1.json",
    };

    [GeneratedRegex("^[0-9A-Fa-f]{4},[0-9A-Fa-f]{4}$", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();

    public static RuleTable Load(string version)
    {
        if (!EmbeddedResources.TryGetValue(version, out var resourceName))
        {
            throw new RuleTableValidationException($"Unknown rule table version '{version}'.");
        }

        var assembly = typeof(RuleTableLoader).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new RuleTableValidationException($"Rule table resource '{resourceName}' is missing.");
        using var reader = new StreamReader(stream);
        var json = reader.ReadToEnd();
        return ParseAndValidate(json, version);
    }

    public static RuleTable ParseAndValidate(string json, string? expectedVersion = null)
    {
        RuleTable? table;
        try
        {
            table = JsonSerializer.Deserialize<RuleTable>(json, SerializerOptions);
        }
        catch (JsonException exception)
        {
            throw new RuleTableValidationException($"Rule table JSON is invalid: {exception.Message}");
        }

        if (table is null)
        {
            throw new RuleTableValidationException("Rule table is empty.");
        }

        Validate(table, expectedVersion);
        return table;
    }

    public static void Validate(RuleTable table, string? expectedVersion = null)
    {
        if (string.IsNullOrWhiteSpace(table.Version))
        {
            throw new RuleTableValidationException("Rule table version is required.");
        }

        if (expectedVersion is not null && !string.Equals(expectedVersion, table.Version, StringComparison.Ordinal))
        {
            throw new RuleTableValidationException(
                $"Rule table version mismatch: expected '{expectedVersion}' but found '{table.Version}'.");
        }

        if (string.IsNullOrWhiteSpace(table.Name))
        {
            throw new RuleTableValidationException("Rule table name is required.");
        }

        if (table.Rules.Count == 0)
        {
            throw new RuleTableValidationException("Rule table must contain at least one rule.");
        }

        for (var index = 0; index < table.Rules.Count; index++)
        {
            var rule = table.Rules[index];
            if (rule is null)
            {
                throw new RuleTableValidationException($"Rule #{index} is null.");
            }

            ValidateTag(rule, index);
            ValidateVr(rule, index);
            ValidateAction(rule, index);
            ValidateScope(rule, index);
            ValidateSafeUidExclusion(rule, index);
        }
    }

    private static void ValidateTag(TagRule rule, int index)
    {
        if (string.IsNullOrWhiteSpace(rule.Tag))
        {
            throw new RuleTableValidationException($"Rule #{index} tag is required.");
        }

        var tag = rule.Tag.Trim();
        if (tag is "*" or "PRIVATE")
        {
            return;
        }

        if (!TagPattern().IsMatch(tag))
        {
            throw new RuleTableValidationException($"Rule #{index} has invalid tag '{rule.Tag}'.");
        }
    }

    private static void ValidateVr(TagRule rule, int index)
    {
        if (rule.Vr is null)
        {
            return;
        }

        foreach (var vr in rule.Vr)
        {
            if (string.IsNullOrWhiteSpace(vr) || !ValidVrs.Contains(vr.Trim()))
            {
                throw new RuleTableValidationException($"Rule #{index} has invalid VR '{vr}'.");
            }
        }
    }

    private static void ValidateAction(TagRule rule, int index)
    {
        if (string.IsNullOrWhiteSpace(rule.Action) || !ValidActions.Contains(rule.Action.Trim()))
        {
            throw new RuleTableValidationException($"Rule #{index} has unknown action '{rule.Action}'.");
        }

        if (rule.ParsedAction is TagAction.DateShift or TagAction.DateZero)
        {
            return;
        }
    }

    private static void ValidateScope(TagRule rule, int index)
    {
        if (rule.AppliesTo is null)
        {
            return;
        }

        foreach (var scope in rule.AppliesTo)
        {
            if (string.IsNullOrWhiteSpace(scope) || !ValidScopes.Contains(scope.Trim()))
            {
                throw new RuleTableValidationException($"Rule #{index} has invalid appliesTo '{scope}'.");
            }
        }
    }

    private static void ValidateSafeUidExclusion(TagRule rule, int index)
    {
        if (rule.ParsedAction != TagAction.UidRemap)
        {
            return;
        }

        var tag = rule.Tag.Trim();
        if (SafeUidTags.Contains(tag))
        {
            throw new RuleTableValidationException(
                $"Rule #{index} must not remap safe UID tag '{tag}'.");
        }
    }
}

/// <summary>规则表注册表：启动时加载全部内嵌规则表并缓存哈希。</summary>
public sealed class RuleTableRegistry
{
    private readonly Dictionary<string, RuleTable> _tables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _hashes = new(StringComparer.Ordinal);

    public RuleTableRegistry()
    {
        foreach (var version in RuleTableVersions.All)
        {
            var table = RuleTableLoader.Load(version);
            _tables[version] = table;
            _hashes[version] = RuleSnapshotHasher.ComputeCanonicalHash(table);
        }
    }

    public IReadOnlyList<string> Versions => _tables.Keys.ToArray();

    public RuleTable GetTable(string version)
    {
        if (!_tables.TryGetValue(version, out var table))
        {
            throw new RuleTableValidationException($"Unknown rule table version '{version}'.");
        }

        return table;
    }

    public string GetSnapshotHash(string version)
    {
        if (!_hashes.TryGetValue(version, out var hash))
        {
            throw new RuleTableValidationException($"Unknown rule table version '{version}'.");
        }

        return hash;
    }
}
