using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Licensing;

/// <summary>
/// License 状态判定结果，包含宽限期边界。
/// </summary>
public sealed record LicenseEvaluation(
    LicenseState State,
    bool InGracePeriod,
    LicensePayload? Payload,
    DateTimeOffset? GracePeriodEndsAt,
    string ReasonCode);

public static class LicenseStateEvaluator
{
    /// <summary>
    /// 在 now &lt; expires_at 时为 Valid；到期后宽限期内为 Expired + InGracePeriod；
    /// 宽限期结束后（含宽限期结束时点）为 Expired 且商业功能关闭。
    /// </summary>
    public static LicenseEvaluation Evaluate(
        LicensePayload payload,
        DateTimeOffset now,
        int defaultGracePeriodDays)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var graceDays = payload.GracePeriodDays ?? defaultGracePeriodDays;
        var gracePeriodEndsAt = payload.ExpiresAt.AddDays(graceDays);
        if (now < payload.ExpiresAt)
        {
            return new LicenseEvaluation(
                LicenseState.Valid,
                false,
                payload,
                gracePeriodEndsAt,
                LicenseReasonCodes.Valid);
        }

        if (now < gracePeriodEndsAt)
        {
            return new LicenseEvaluation(
                LicenseState.Expired,
                true,
                payload,
                gracePeriodEndsAt,
                LicenseReasonCodes.ExpiredGracePeriod);
        }

        return new LicenseEvaluation(
            LicenseState.Expired,
            false,
            payload,
            gracePeriodEndsAt,
            LicenseReasonCodes.Expired);
    }

    public static LicenseEvaluation Invalid(string failureCode) => new(
        LicenseState.Invalid,
        false,
        null,
        null,
        failureCode);
}
