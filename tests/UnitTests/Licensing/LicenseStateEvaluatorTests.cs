using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Licensing;

namespace ImagingFlow.Gateway.UnitTests.Licensing;

public sealed class LicenseStateEvaluatorTests
{
    private static readonly DateTimeOffset IssuedAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ExpiresAt = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Evaluate_BeforeExpiry_IsValid()
    {
        var payload = CreatePayload(null);

        var evaluation = LicenseStateEvaluator.Evaluate(payload, ExpiresAt.AddSeconds(-1), 30);

        Assert.Equal(LicenseState.Valid, evaluation.State);
        Assert.False(evaluation.InGracePeriod);
        Assert.Equal(LicenseReasonCodes.Valid, evaluation.ReasonCode);
        Assert.Equal(ExpiresAt.AddDays(30), evaluation.GracePeriodEndsAt);
    }

    [Fact]
    public void Evaluate_ExpiredWithinGrace_UsesPayloadOverrideAndMarksGrace()
    {
        var payload = CreatePayload(3);

        var atExpiry = LicenseStateEvaluator.Evaluate(payload, ExpiresAt, 30);
        Assert.Equal(LicenseState.Expired, atExpiry.State);
        Assert.True(atExpiry.InGracePeriod);
        Assert.Equal(ExpiresAt.AddDays(3), atExpiry.GracePeriodEndsAt);
        Assert.Equal(LicenseReasonCodes.ExpiredGracePeriod, atExpiry.ReasonCode);

        var lastGraceMoment = LicenseStateEvaluator.Evaluate(
            payload,
            ExpiresAt.AddDays(3).AddTicks(-1),
            30);
        Assert.Equal(LicenseState.Expired, lastGraceMoment.State);
        Assert.True(lastGraceMoment.InGracePeriod);
    }

    [Fact]
    public void Evaluate_ExpiredAtOrAfterGraceEnd_DisablesCommercialFeatures()
    {
        var payload = CreatePayload(3);

        var atGraceEnd = LicenseStateEvaluator.Evaluate(payload, ExpiresAt.AddDays(3), 30);

        Assert.Equal(LicenseState.Expired, atGraceEnd.State);
        Assert.False(atGraceEnd.InGracePeriod);
        Assert.Equal(LicenseReasonCodes.Expired, atGraceEnd.ReasonCode);
        Assert.Equal(ExpiresAt.AddDays(3), atGraceEnd.GracePeriodEndsAt);
    }

    [Fact]
    public void Evaluate_DefaultGracePeriod_AppliedWhenPayloadDoesNotOverride()
    {
        var payload = CreatePayload(null);

        var evaluation = LicenseStateEvaluator.Evaluate(payload, ExpiresAt.AddDays(29), 30);

        Assert.Equal(LicenseState.Expired, evaluation.State);
        Assert.True(evaluation.InGracePeriod);
        Assert.Equal(ExpiresAt.AddDays(30), evaluation.GracePeriodEndsAt);
    }

    [Fact]
    public void Evaluate_NullPayload_Throws()
    {
        Assert.Throws<ArgumentNullException>(
            () => LicenseStateEvaluator.Evaluate(null!, DateTimeOffset.UtcNow, 30));
    }

    [Fact]
    public void Invalid_CreatesInvalidEvaluationWithReasonCode()
    {
        var evaluation = LicenseStateEvaluator.Invalid(LicenseFailureCodes.SignatureInvalid);

        Assert.Equal(LicenseState.Invalid, evaluation.State);
        Assert.False(evaluation.InGracePeriod);
        Assert.Null(evaluation.Payload);
        Assert.Null(evaluation.GracePeriodEndsAt);
        Assert.Equal(LicenseFailureCodes.SignatureInvalid, evaluation.ReasonCode);
    }

    private static LicensePayload CreatePayload(int? gracePeriodDays) => new(
        "lic-1",
        "ACME",
        IssuedAt,
        ExpiresAt,
        ["ui_branding"],
        10,
        2,
        gracePeriodDays);
}
