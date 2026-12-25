using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>PS3.15 选项开关；默认全部关闭。</summary>
public sealed class DeidentificationOptionFlags
{
    public bool RetainSafePrivate { get; set; }

    public bool RetainUiDs { get; set; }

    public bool RetainDeviceIdentity { get; set; }

    public bool RetainInstitutionIdentity { get; set; }

    public bool RetainPatientCharacteristics { get; set; }

    public bool RetainLongitudinalTemporalInformation { get; set; }

    public bool CleanDescriptors { get; set; }

    public bool CleanStructuredContent { get; set; }

    public bool AnyEnabled()
        => RetainSafePrivate
            || RetainUiDs
            || RetainDeviceIdentity
            || RetainInstitutionIdentity
            || RetainPatientCharacteristics
            || RetainLongitudinalTemporalInformation
            || CleanDescriptors
            || CleanStructuredContent;
}

public sealed record DeidentificationProfileInput(
    string Name,
    DeidentificationProfileType ProfileType,
    DeidentificationOptionFlags? Options = null,
    int? DateShiftDays = null,
    string? RuleTableVersion = null,
    string? BasicProfile = null);

public sealed record DeidentificationProfileDraft(
    string Name,
    DeidentificationProfileType ProfileType,
    string BasicProfile,
    string OptionFlags,
    int? DateShiftDays,
    string RuleTableVersion,
    string RuleSnapshotHash);

public sealed record DeidentificationProfileDefinition(
    Guid Id,
    string Name,
    DeidentificationProfileType ProfileType,
    string BasicProfile,
    string OptionFlags,
    int? DateShiftDays,
    string RuleTableVersion,
    string RuleSnapshotHash,
    int Version,
    DateTimeOffset CreatedAt);

public sealed record ProfileCreateResult(
    bool Success,
    string? ErrorCode,
    string? ErrorMessage,
    DeidentificationProfileDefinition? Profile)
{
    public static ProfileCreateResult Succeeded(DeidentificationProfileDefinition profile)
        => new(true, null, null, profile);

    public static ProfileCreateResult Failed(string errorCode, string errorMessage)
        => new(false, errorCode, errorMessage, null);
}

public static class ProfileErrorCodes
{
    public const string ValidationFailed = "PROFILE_VALIDATION_FAILED";
    public const string NotFound = "PROFILE_NOT_FOUND";
    public const string UnknownRuleTable = "PROFILE_UNKNOWN_RULE_TABLE";
    public const string InvalidOptions = "PROFILE_INVALID_OPTIONS";
    public const string InvalidDateShift = "PROFILE_INVALID_DATE_SHIFT";
}

public interface IDeidentificationProfileStore
{
    Task<IReadOnlyList<DeidentificationProfileDefinition>> ListAsync(CancellationToken cancellationToken);

    Task<DeidentificationProfileDefinition?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<DeidentificationProfileDefinition?> GetLatestByNameAsync(string name, CancellationToken cancellationToken);

    Task<DeidentificationProfileDefinition> CreateVersionAsync(
        DeidentificationProfileDraft draft,
        CancellationToken cancellationToken);
}

public interface IDeidentificationProfileService
{
    Task<IReadOnlyList<DeidentificationProfileDefinition>> ListAsync(CancellationToken cancellationToken);

    Task<DeidentificationProfileDefinition?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<DeidentificationProfileDefinition> EnsureDefaultProfileAsync(CancellationToken cancellationToken);

    Task<ProfileCreateResult> CreateAsync(
        DeidentificationProfileInput input,
        CancellationToken cancellationToken);
}
