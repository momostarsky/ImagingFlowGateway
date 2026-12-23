namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>
/// License 文件与验签状态。
/// </summary>
public enum LicenseState
{
    Missing,
    Valid,
    Expired,
    Invalid,
}

public static class LicenseReasonCodes
{
    public const string Valid = "LICENSE_VALID";
    public const string Missing = "LICENSE_MISSING";
    public const string Expired = "LICENSE_EXPIRED";
    public const string ExpiredGracePeriod = "LICENSE_EXPIRED_GRACE_PERIOD";
    public const string Invalid = "LICENSE_INVALID";
}

public static class LicenseFailureCodes
{
    public const string Missing = "LICENSE_MISSING";
    public const string FileReadFailed = "LICENSE_FILE_READ_FAILED";
    public const string FormatInvalid = "LICENSE_FORMAT_INVALID";
    public const string SignatureInvalid = "LICENSE_SIGNATURE_INVALID";
    public const string PublicKeyInvalid = "LICENSE_PUBLIC_KEY_INVALID";
}

/// <summary>
/// 不受 License 门控的核心安全/临床能力（始终开启）。
/// </summary>
public static class LicenseCoreCapabilities
{
    public const string CapacityProtection = "capacity_protection";
    public const string PersistenceSuccessSemantics = "persistence_success_semantics";
    public const string VerifiedBeforeCleanup = "verified_before_cleanup";
    public const string DeidentificationFailClosed = "deidentification_fail_closed";
    public const string AuditLogging = "audit_logging";
    public const string DicomCEcho = "dicom_c_echo";
    public const string DicomCStore = "dicom_c_store";
    public const string TaskRecovery = "task_recovery";
    public const string RetentionDryRun = "retention_dry_run";

    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(
    [
        CapacityProtection,
        PersistenceSuccessSemantics,
        VerifiedBeforeCleanup,
        DeidentificationFailClosed,
        AuditLogging,
        DicomCEcho,
        DicomCStore,
        TaskRecovery,
        RetentionDryRun,
    ]);
}

/// <summary>
/// 受 License 控制的商业功能。
/// </summary>
public static class LicenseCommercialFeatures
{
    public const string BatchExportConcurrency = "batch_export_concurrency";
    public const string UiBranding = "ui_branding";
    public const string SlaSupport = "sla_support";

    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(
    [
        BatchExportConcurrency,
        UiBranding,
        SlaSupport,
    ]);
}

public static class LicenseFeatureCatalog
{
    public static bool IsCore(string feature)
        => !string.IsNullOrWhiteSpace(feature) && LicenseCoreCapabilities.All.Contains(feature, StringComparer.Ordinal);

    public static bool IsCommercial(string feature)
        => !string.IsNullOrWhiteSpace(feature) && LicenseCommercialFeatures.All.Contains(feature, StringComparer.Ordinal);
}

/// <summary>
/// 已加载并验签的 License 安全视图；不包含客户名、客户编号、原始载荷或签名。
/// </summary>
public sealed record LicenseSnapshot(
    LicenseState State,
    bool InGracePeriod,
    DateTimeOffset? IssuedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? GracePeriodEndsAt,
    IReadOnlyList<string> Features,
    string ReasonCode)
{
    public static LicenseSnapshot Missing() => new(
        LicenseState.Missing,
        false,
        null,
        null,
        null,
        [],
        LicenseReasonCodes.Missing);
}

public interface ILicenseService
{
    LicenseSnapshot GetSnapshot();
}

public enum LicenseFeatureAccessMode
{
    Full,
    ReadOnly,
    Disabled,
}

public sealed record LicenseFeatureDecision(
    string Feature,
    bool Enabled,
    LicenseFeatureAccessMode AccessMode,
    string ReasonCode);

public static class LicenseFeatureReasonCodes
{
    public const string CoreCapabilityProtected = "CORE_CAPABILITY_PROTECTED";
    public const string FeatureEnabled = "LICENSE_FEATURE_ENABLED";
    public const string FeatureNotGranted = "LICENSE_FEATURE_NOT_GRANTED";
    public const string ExpiredGracePeriod = "LICENSE_EXPIRED_GRACE_PERIOD";
    public const string Expired = "LICENSE_EXPIRED";
    public const string Missing = "LICENSE_MISSING";
    public const string UnknownFeature = "LICENSE_UNKNOWN_FEATURE";
}

public interface IFeatureGate
{
    LicenseFeatureDecision Evaluate(string feature);

    bool IsEnabled(string feature);
}
