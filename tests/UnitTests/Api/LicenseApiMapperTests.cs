using System.Text.Json;
using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Licensing;

namespace ImagingFlow.Gateway.UnitTests.Api;

public sealed class LicenseApiMapperTests
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly LicenseSnapshot MissingSnapshot = new(
        LicenseState.Missing,
        false,
        null,
        null,
        null,
        [],
        LicenseReasonCodes.Missing);

    [Fact]
    public void ToResponse_MissingLicense_ReportsMissingAndAllCommercialDisabled()
    {
        var response = LicenseApiMapper.ToResponse(MissingSnapshot, CreateGate(MissingSnapshot));

        Assert.Equal("missing", response.Status);
        Assert.False(response.InGracePeriod);
        Assert.Null(response.IssuedAt);
        Assert.Null(response.ExpiresAt);
        Assert.Null(response.GracePeriodEndsAt);
        Assert.Equal(LicenseReasonCodes.Missing, response.ReasonCode);
        Assert.Equal(3, response.Features.Count);
        Assert.All(response.Features, feature =>
        {
            Assert.False(feature.Enabled);
            Assert.Equal("disabled", feature.AccessMode);
            Assert.Equal(LicenseReasonCodes.Missing, feature.ReasonCode);
        });
    }

    [Fact]
    public void ToResponse_ValidLicense_MapsFeaturesAndOmitsSensitivePayload()
    {
        var issuedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var expiresAt = issuedAt.AddYears(1);
        var snapshot = new LicenseSnapshot(
            LicenseState.Valid,
            false,
            issuedAt,
            expiresAt,
            expiresAt.AddDays(30),
            [LicenseCommercialFeatures.BatchExportConcurrency, LicenseCommercialFeatures.SlaSupport],
            LicenseReasonCodes.Valid);

        var response = LicenseApiMapper.ToResponse(snapshot, CreateGate(snapshot));

        Assert.Equal("valid", response.Status);
        Assert.False(response.InGracePeriod);
        Assert.Equal(issuedAt, response.IssuedAt);
        Assert.Equal(expiresAt, response.ExpiresAt);
        Assert.Equal(expiresAt.AddDays(30), response.GracePeriodEndsAt);
        Assert.Equal(LicenseReasonCodes.Valid, response.ReasonCode);

        var batchExport = Assert.Single(
            response.Features,
            feature => feature.Feature == LicenseCommercialFeatures.BatchExportConcurrency);
        Assert.True(batchExport.Enabled);
        Assert.Equal("full", batchExport.AccessMode);
        Assert.Equal(LicenseFeatureReasonCodes.FeatureEnabled, batchExport.ReasonCode);

        var branding = Assert.Single(
            response.Features,
            feature => feature.Feature == LicenseCommercialFeatures.UiBranding);
        Assert.False(branding.Enabled);
        Assert.Equal("disabled", branding.AccessMode);
        Assert.Equal(LicenseFeatureReasonCodes.FeatureNotGranted, branding.ReasonCode);

        var serialized = JsonSerializer.Serialize(response, WebJsonOptions);
        Assert.Contains("\"status\":\"valid\"", serialized, StringComparison.Ordinal);
        Assert.Contains("\"accessMode\":\"full\"", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("customer", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("license_id", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("licenseId", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("payload", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("signature", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SENSITIVE", serialized, StringComparison.Ordinal);
    }

    [Fact]
    public void ToResponse_ExpiredInGracePeriod_MapsReadOnlyFeatures()
    {
        var snapshot = new LicenseSnapshot(
            LicenseState.Expired,
            true,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddDays(30),
            DateTimeOffset.UnixEpoch.AddDays(60),
            [LicenseCommercialFeatures.UiBranding],
            LicenseReasonCodes.ExpiredGracePeriod);

        var response = LicenseApiMapper.ToResponse(snapshot, CreateGate(snapshot));

        Assert.Equal("expired", response.Status);
        Assert.True(response.InGracePeriod);
        var branding = Assert.Single(response.Features, feature => feature.Feature == LicenseCommercialFeatures.UiBranding);
        Assert.True(branding.Enabled);
        Assert.Equal("readOnly", branding.AccessMode);
        Assert.Equal(LicenseFeatureReasonCodes.ExpiredGracePeriod, branding.ReasonCode);
        Assert.All(
            response.Features.Where(feature => feature.Feature != LicenseCommercialFeatures.UiBranding),
            feature => Assert.Equal("disabled", feature.AccessMode));
    }

    [Fact]
    public void ToResponse_ExpiredBeyondGrace_DisablesAllFeatures()
    {
        var snapshot = new LicenseSnapshot(
            LicenseState.Expired,
            false,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddDays(30),
            DateTimeOffset.UnixEpoch.AddDays(60),
            [LicenseCommercialFeatures.UiBranding],
            LicenseReasonCodes.Expired);

        var response = LicenseApiMapper.ToResponse(snapshot, CreateGate(snapshot));

        Assert.Equal("expired", response.Status);
        Assert.False(response.InGracePeriod);
        Assert.All(response.Features, feature =>
        {
            Assert.False(feature.Enabled);
            Assert.Equal("disabled", feature.AccessMode);
            Assert.Equal(LicenseFeatureReasonCodes.Expired, feature.ReasonCode);
        });
    }

    [Fact]
    public void ToResponse_InvalidLicense_ReportsInvalidAndDisabledFeatures()
    {
        var snapshot = new LicenseSnapshot(
            LicenseState.Invalid,
            false,
            null,
            null,
            null,
            [],
            LicenseFailureCodes.SignatureInvalid);

        var response = LicenseApiMapper.ToResponse(snapshot, CreateGate(snapshot));

        Assert.Equal("invalid", response.Status);
        Assert.False(response.InGracePeriod);
        Assert.Equal(LicenseFailureCodes.SignatureInvalid, response.ReasonCode);
        Assert.All(response.Features, feature =>
        {
            Assert.False(feature.Enabled);
            Assert.Equal("disabled", feature.AccessMode);
            Assert.Equal(LicenseFailureCodes.SignatureInvalid, feature.ReasonCode);
        });
    }

    [Fact]
    public void ToResponse_NullArguments_Throw()
    {
        var gate = CreateGate(MissingSnapshot);

        Assert.Throws<ArgumentNullException>(() => LicenseApiMapper.ToResponse(null!, gate));
        Assert.Throws<ArgumentNullException>(() => LicenseApiMapper.ToResponse(MissingSnapshot, null!));
    }

    private static FeatureGate CreateGate(LicenseSnapshot snapshot)
        => new(new StubLicenseService(snapshot));

    private sealed class StubLicenseService(LicenseSnapshot snapshot) : ILicenseService
    {
        public LicenseSnapshot GetSnapshot() => snapshot;
    }
}
