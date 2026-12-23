using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Api;

public sealed record LicenseFeatureStatusResponse(
    string Feature,
    bool Enabled,
    string AccessMode,
    string ReasonCode);

public sealed record LicenseStatusResponse(
    string Status,
    bool InGracePeriod,
    DateTimeOffset? IssuedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? GracePeriodEndsAt,
    IReadOnlyList<LicenseFeatureStatusResponse> Features,
    string ReasonCode);

public static class LicenseApiMapper
{
    public static LicenseStatusResponse ToResponse(
        LicenseSnapshot snapshot,
        IFeatureGate featureGate)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(featureGate);

        var features = LicenseCommercialFeatures.All
            .Select(feature =>
            {
                var decision = featureGate.Evaluate(feature);
                return new LicenseFeatureStatusResponse(
                    decision.Feature,
                    decision.Enabled,
                    ToAccessMode(decision.AccessMode),
                    decision.ReasonCode);
            })
            .ToArray();

        return new LicenseStatusResponse(
            ToStatus(snapshot.State),
            snapshot.InGracePeriod,
            snapshot.IssuedAt,
            snapshot.ExpiresAt,
            snapshot.GracePeriodEndsAt,
            features,
            snapshot.ReasonCode);
    }

    private static string ToStatus(LicenseState state) => state switch
    {
        LicenseState.Missing => "missing",
        LicenseState.Valid => "valid",
        LicenseState.Expired => "expired",
        _ => "invalid",
    };

    private static string ToAccessMode(LicenseFeatureAccessMode mode) => mode switch
    {
        LicenseFeatureAccessMode.Full => "full",
        LicenseFeatureAccessMode.ReadOnly => "readOnly",
        _ => "disabled",
    };
}
