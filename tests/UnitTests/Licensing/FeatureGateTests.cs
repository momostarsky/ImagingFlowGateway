using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Licensing;

namespace ImagingFlow.Gateway.UnitTests.Licensing;

public sealed class FeatureGateTests
{
    private static readonly LicenseSnapshot MissingSnapshot = new(
        LicenseState.Missing,
        false,
        null,
        null,
        null,
        [],
        LicenseReasonCodes.Missing);

    [Fact]
    public void Evaluate_CoreCapabilities_AlwaysFullAndDoNotQueryLicense()
    {
        var service = new StubLicenseService(MissingSnapshot);
        var gate = new FeatureGate(service);

        foreach (var feature in LicenseCoreCapabilities.All)
        {
            var decision = gate.Evaluate(feature);

            Assert.Equal(feature, decision.Feature);
            Assert.True(decision.Enabled);
            Assert.Equal(LicenseFeatureAccessMode.Full, decision.AccessMode);
            Assert.Equal(LicenseFeatureReasonCodes.CoreCapabilityProtected, decision.ReasonCode);
            Assert.True(gate.IsEnabled(feature));
        }

        Assert.Contains(LicenseCoreCapabilities.CapacityProtection, LicenseCoreCapabilities.All);
        Assert.Contains(LicenseCoreCapabilities.PersistenceSuccessSemantics, LicenseCoreCapabilities.All);
        Assert.Contains(LicenseCoreCapabilities.VerifiedBeforeCleanup, LicenseCoreCapabilities.All);
        Assert.Contains(LicenseCoreCapabilities.DeidentificationFailClosed, LicenseCoreCapabilities.All);
        Assert.Contains(LicenseCoreCapabilities.AuditLogging, LicenseCoreCapabilities.All);
        Assert.Contains(LicenseCoreCapabilities.DicomCEcho, LicenseCoreCapabilities.All);
        Assert.Contains(LicenseCoreCapabilities.DicomCStore, LicenseCoreCapabilities.All);
        Assert.Contains(LicenseCoreCapabilities.TaskRecovery, LicenseCoreCapabilities.All);
        Assert.Contains(LicenseCoreCapabilities.RetentionDryRun, LicenseCoreCapabilities.All);
        Assert.Equal(0, service.Calls);
    }

    [Fact]
    public void Evaluate_ValidLicense_GrantsListedCommercialFeaturesOnly()
    {
        var snapshot = CreateSnapshot(
            LicenseState.Valid,
            false,
            [LicenseCommercialFeatures.BatchExportConcurrency],
            LicenseReasonCodes.Valid);
        var service = new StubLicenseService(snapshot);
        var gate = new FeatureGate(service);

        var granted = gate.Evaluate(LicenseCommercialFeatures.BatchExportConcurrency);
        Assert.True(granted.Enabled);
        Assert.True(gate.IsEnabled(LicenseCommercialFeatures.BatchExportConcurrency));
        Assert.Equal(LicenseFeatureAccessMode.Full, granted.AccessMode);
        Assert.Equal(LicenseFeatureReasonCodes.FeatureEnabled, granted.ReasonCode);

        var notGranted = gate.Evaluate(LicenseCommercialFeatures.UiBranding);
        Assert.False(notGranted.Enabled);
        Assert.False(gate.IsEnabled(LicenseCommercialFeatures.UiBranding));
        Assert.Equal(LicenseFeatureAccessMode.Disabled, notGranted.AccessMode);
        Assert.Equal(LicenseFeatureReasonCodes.FeatureNotGranted, notGranted.ReasonCode);
        Assert.Equal(4, service.Calls);
    }

    [Fact]
    public void Evaluate_ExpiredInGracePeriod_GrantedCommercialFeaturesAreReadOnly()
    {
        var snapshot = CreateSnapshot(
            LicenseState.Expired,
            true,
            [LicenseCommercialFeatures.UiBranding],
            LicenseReasonCodes.ExpiredGracePeriod);
        var gate = new FeatureGate(new StubLicenseService(snapshot));

        var granted = gate.Evaluate(LicenseCommercialFeatures.UiBranding);
        Assert.True(granted.Enabled);
        Assert.Equal(LicenseFeatureAccessMode.ReadOnly, granted.AccessMode);
        Assert.Equal(LicenseFeatureReasonCodes.ExpiredGracePeriod, granted.ReasonCode);

        var notGranted = gate.Evaluate(LicenseCommercialFeatures.SlaSupport);
        Assert.False(notGranted.Enabled);
        Assert.Equal(LicenseFeatureAccessMode.Disabled, notGranted.AccessMode);
        Assert.Equal(LicenseFeatureReasonCodes.FeatureNotGranted, notGranted.ReasonCode);
    }

    [Fact]
    public void Evaluate_ExpiredBeyondGracePeriod_DisablesCommercialFeatures()
    {
        var snapshot = CreateSnapshot(
            LicenseState.Expired,
            false,
            [LicenseCommercialFeatures.UiBranding, LicenseCommercialFeatures.SlaSupport],
            LicenseReasonCodes.Expired);
        var gate = new FeatureGate(new StubLicenseService(snapshot));

        foreach (var feature in LicenseCommercialFeatures.All)
        {
            var decision = gate.Evaluate(feature);
            Assert.False(decision.Enabled);
            Assert.False(gate.IsEnabled(feature));
            Assert.Equal(LicenseFeatureAccessMode.Disabled, decision.AccessMode);
            Assert.Equal(LicenseFeatureReasonCodes.Expired, decision.ReasonCode);
        }

        Assert.Equal(3, LicenseCommercialFeatures.All.Count);
        Assert.Contains(LicenseCommercialFeatures.BatchExportConcurrency, LicenseCommercialFeatures.All);
        Assert.Contains(LicenseCommercialFeatures.UiBranding, LicenseCommercialFeatures.All);
        Assert.Contains(LicenseCommercialFeatures.SlaSupport, LicenseCommercialFeatures.All);
    }

    [Fact]
    public void Evaluate_MissingOrInvalidLicense_DisablesCommercialFeaturesWithSnapshotReason()
    {
        var missingGate = new FeatureGate(new StubLicenseService(MissingSnapshot));
        var missing = missingGate.Evaluate(LicenseCommercialFeatures.BatchExportConcurrency);
        Assert.False(missing.Enabled);
        Assert.Equal(LicenseFeatureAccessMode.Disabled, missing.AccessMode);
        Assert.Equal(LicenseReasonCodes.Missing, missing.ReasonCode);

        var invalidSnapshot = CreateSnapshot(
            LicenseState.Invalid,
            false,
            [],
            LicenseFailureCodes.SignatureInvalid);
        var invalidGate = new FeatureGate(new StubLicenseService(invalidSnapshot));
        var invalid = invalidGate.Evaluate(LicenseCommercialFeatures.BatchExportConcurrency);
        Assert.False(invalid.Enabled);
        Assert.Equal(LicenseFailureCodes.SignatureInvalid, invalid.ReasonCode);
    }

    [Fact]
    public void Evaluate_UnknownFeature_IsDisabledAsUnknown()
    {
        var gate = new FeatureGate(new StubLicenseService(MissingSnapshot));

        var decision = gate.Evaluate("ui_branding_typo");

        Assert.False(decision.Enabled);
        Assert.Equal(LicenseFeatureAccessMode.Disabled, decision.AccessMode);
        Assert.Equal(LicenseFeatureReasonCodes.UnknownFeature, decision.ReasonCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Evaluate_BlankFeature_ThrowsArgumentException(string feature)
    {
        var gate = new FeatureGate(new StubLicenseService(MissingSnapshot));

        Assert.ThrowsAny<ArgumentException>(() => gate.Evaluate(feature));
    }

    [Fact]
    public void Evaluate_NullFeature_ThrowsArgumentException()
    {
        var gate = new FeatureGate(new StubLicenseService(MissingSnapshot));

        Assert.ThrowsAny<ArgumentException>(() => gate.Evaluate(null!));
    }

    [Fact]
    public void Constructor_NullLicenseService_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new FeatureGate(null!));
    }

    [Fact]
    public void Catalog_Helpers_ClassifyCoreAndCommercialFeatures()
    {
        Assert.True(LicenseFeatureCatalog.IsCore(LicenseCoreCapabilities.CapacityProtection));
        Assert.False(LicenseFeatureCatalog.IsCore(LicenseCommercialFeatures.UiBranding));
        Assert.False(LicenseFeatureCatalog.IsCore(" "));
        Assert.True(LicenseFeatureCatalog.IsCommercial(LicenseCommercialFeatures.SlaSupport));
        Assert.False(LicenseFeatureCatalog.IsCommercial(LicenseCoreCapabilities.AuditLogging));
        Assert.False(LicenseFeatureCatalog.IsCommercial(string.Empty));
    }

    private static LicenseSnapshot CreateSnapshot(
        LicenseState state,
        bool inGracePeriod,
        IReadOnlyList<string> features,
        string reasonCode) => new(
            state,
            inGracePeriod,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddDays(30),
            DateTimeOffset.UnixEpoch.AddDays(60),
            features,
            reasonCode);

    private sealed class StubLicenseService(LicenseSnapshot snapshot) : ILicenseService
    {
        public int Calls { get; private set; }

        public LicenseSnapshot GetSnapshot()
        {
            Calls++;
            return snapshot;
        }
    }
}
