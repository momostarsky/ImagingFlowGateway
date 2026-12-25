using System.Text.Json;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Research.Deidentification;

/// <summary>版本化匿名化 Profile 服务：模式校验、选项校验、规则快照哈希。</summary>
public sealed class DeidentificationProfileService : IDeidentificationProfileService
{
    public const string DefaultProfileName = "default-strict-safe-harbor";

    private readonly IDeidentificationProfileStore _store;
    private readonly RuleTableRegistry _ruleTables;

    public DeidentificationProfileService(
        IDeidentificationProfileStore store,
        RuleTableRegistry ruleTables)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _ruleTables = ruleTables ?? throw new ArgumentNullException(nameof(ruleTables));
    }

    public Task<IReadOnlyList<DeidentificationProfileDefinition>> ListAsync(CancellationToken cancellationToken)
        => _store.ListAsync(cancellationToken);

    public Task<DeidentificationProfileDefinition?> GetAsync(Guid id, CancellationToken cancellationToken)
        => _store.GetAsync(id, cancellationToken);

    public async Task<DeidentificationProfileDefinition> EnsureDefaultProfileAsync(CancellationToken cancellationToken)
    {
        var latest = await _store.GetLatestByNameAsync(DefaultProfileName, cancellationToken).ConfigureAwait(false);
        if (latest is not null)
        {
            return latest;
        }

        return await _store.CreateVersionAsync(new DeidentificationProfileDraft(
            DefaultProfileName,
            DeidentificationProfileType.StrictSafeHarbor,
            "BasicApplicationLevelConfidentialityProfile",
            SerializeOptions(new DeidentificationOptionFlags()),
            null,
            RuleTableVersions.Default,
            _ruleTables.GetSnapshotHash(RuleTableVersions.Default)), cancellationToken).ConfigureAwait(false);
    }

    public async Task<ProfileCreateResult> CreateAsync(
        DeidentificationProfileInput input,
        CancellationToken cancellationToken)
    {
        if (input is null || string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 32)
        {
            return ProfileCreateResult.Failed(
                ProfileErrorCodes.ValidationFailed,
                "Profile name is required and must not exceed 100 characters.");
        }

        var name = input.Name.Trim();
        var ruleTableVersion = string.IsNullOrWhiteSpace(input.RuleTableVersion)
            ? RuleTableVersions.Default
            : input.RuleTableVersion.Trim();
        if (!_ruleTables.Versions.Contains(ruleTableVersion, StringComparer.Ordinal))
        {
            return ProfileCreateResult.Failed(
                ProfileErrorCodes.UnknownRuleTable,
                $"未知规则表版本：{ruleTableVersion}。");
        }

        var options = input.Options ?? new DeidentificationOptionFlags();
        var profileType = input.ProfileType;
        if (profileType is DeidentificationProfileType.StrictSafeHarbor or DeidentificationProfileType.LongitudinalShift)
        {
            if (options.AnyEnabled())
            {
                return ProfileCreateResult.Failed(
                    ProfileErrorCodes.InvalidOptions,
                    "标准模式（strict_safe_harbor/longitudinal_shift）不允许启用附加选项，请使用 custom 模式。");
            }
        }

        if (profileType == DeidentificationProfileType.StrictSafeHarbor && input.DateShiftDays is not null)
        {
            return ProfileCreateResult.Failed(
                ProfileErrorCodes.InvalidDateShift,
                "strict_safe_harbor 模式不支持固定日期偏移。");
        }

        if (input.DateShiftDays is < -36500 or > 36500)
        {
            return ProfileCreateResult.Failed(
                ProfileErrorCodes.InvalidDateShift,
                "日期偏移天数超出允许范围（-36500..36500）。");
        }

        if (profileType == DeidentificationProfileType.LongitudinalShift
            && input.DateShiftDays is 0)
        {
            return ProfileCreateResult.Failed(
                ProfileErrorCodes.InvalidDateShift,
                "纵向模式固定偏移天数不能为 0。");
        }

        var basicProfile = string.IsNullOrWhiteSpace(input.BasicProfile)
            ? profileType switch
            {
                DeidentificationProfileType.StrictSafeHarbor => "BasicApplicationLevelConfidentialityProfile",
                DeidentificationProfileType.LongitudinalShift => "LongitudinalTemporalInformationModified",
                _ => "CustomProfile",
            }
            : input.BasicProfile.Trim();

        var draft = new DeidentificationProfileDraft(
            name,
            profileType,
            basicProfile,
            SerializeOptions(options),
            input.DateShiftDays,
            ruleTableVersion,
            _ruleTables.GetSnapshotHash(ruleTableVersion));
        var created = await _store.CreateVersionAsync(draft, cancellationToken).ConfigureAwait(false);
        return ProfileCreateResult.Succeeded(created);
    }

    public static DeidentificationOptionFlags DeserializeOptions(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new DeidentificationOptionFlags();
        }

        try
        {
            return JsonSerializer.Deserialize<DeidentificationOptionFlags>(json, ResearchFilterJsonOptions)
                ?? new DeidentificationOptionFlags();
        }
        catch (JsonException)
        {
            return new DeidentificationOptionFlags();
        }
    }

    public static string SerializeOptions(DeidentificationOptionFlags options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return JsonSerializer.Serialize(options, ResearchFilterJsonOptions);
    }

    private static readonly JsonSerializerOptions ResearchFilterJsonOptions = new(JsonSerializerDefaults.Web);
}
