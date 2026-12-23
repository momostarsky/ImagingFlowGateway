using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Licensing;

/// <summary>
/// 白名单式功能开关：核心安全/临床能力始终 Full；仅商业功能受 License 状态影响。
/// </summary>
public sealed class FeatureGate : IFeatureGate
{
    private readonly ILicenseService _licenseService;

    public FeatureGate(ILicenseService licenseService)
    {
        _licenseService = licenseService ?? throw new ArgumentNullException(nameof(licenseService));
    }

    public LicenseFeatureDecision Evaluate(string feature)
    {
        if (string.IsNullOrWhiteSpace(feature))
        {
            throw new ArgumentException("Feature name must be non-empty.", nameof(feature));
        }

        if (LicenseCoreCapabilities.All.Contains(feature, StringComparer.Ordinal))
        {
            return new LicenseFeatureDecision(
                feature,
                true,
                LicenseFeatureAccessMode.Full,
                LicenseFeatureReasonCodes.CoreCapabilityProtected);
        }

        if (!LicenseCommercialFeatures.All.Contains(feature, StringComparer.Ordinal))
        {
            return new LicenseFeatureDecision(
                feature,
                false,
                LicenseFeatureAccessMode.Disabled,
                LicenseFeatureReasonCodes.UnknownFeature);
        }

        var snapshot = _licenseService.GetSnapshot();
        return snapshot.State switch
        {
            LicenseState.Valid when IsGranted(snapshot, feature) => new LicenseFeatureDecision(
                feature,
                true,
                LicenseFeatureAccessMode.Full,
                LicenseFeatureReasonCodes.FeatureEnabled),
            LicenseState.Valid => NotGranted(feature),
            LicenseState.Expired when snapshot.InGracePeriod && IsGranted(snapshot, feature) =>
                new LicenseFeatureDecision(
                    feature,
                    true,
                    LicenseFeatureAccessMode.ReadOnly,
                    LicenseFeatureReasonCodes.ExpiredGracePeriod),
            LicenseState.Expired when snapshot.InGracePeriod => NotGranted(feature),
            LicenseState.Expired => new LicenseFeatureDecision(
                feature,
                false,
                LicenseFeatureAccessMode.Disabled,
                LicenseFeatureReasonCodes.Expired),
            _ => new LicenseFeatureDecision(
                feature,
                false,
                LicenseFeatureAccessMode.Disabled,
                snapshot.ReasonCode),
        };
    }

    public bool IsEnabled(string feature) => Evaluate(feature).Enabled;

    private static bool IsGranted(LicenseSnapshot snapshot, string feature)
        => snapshot.Features.Contains(feature, StringComparer.Ordinal);

    private static LicenseFeatureDecision NotGranted(string feature) => new(
        feature,
        false,
        LicenseFeatureAccessMode.Disabled,
        LicenseFeatureReasonCodes.FeatureNotGranted);
}
