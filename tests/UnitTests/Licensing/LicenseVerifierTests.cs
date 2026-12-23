using System.Security.Cryptography;
using System.Text;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Licensing;
using ImagingFlow.Gateway.TestSupport;

namespace ImagingFlow.Gateway.UnitTests.Licensing;

public sealed class LicenseVerifierTests
{
    private static readonly LicensePayload DummyPayload = new(
        "dummy-license",
        "dummy-customer",
        DateTimeOffset.UnixEpoch,
        DateTimeOffset.UnixEpoch.AddDays(1),
        [],
        1,
        1,
        null);

    [Fact]
    public void ValidateSignature_Rfc8032Test1_MatchesVectorAndVerifies()
    {
        var seed = Convert.FromHexString(
            "9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60");
        var expectedPublicKey = Convert.FromHexString(
            "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
        var expectedSignature = Convert.FromHexString(
            "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e06522490155"
            + "5fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b");

        var key = Ed25519TestSigner.CreateKey(seed);
        Assert.Equal(expectedPublicKey, key.PublicKey);
        var signature = new Ed25519TestSigner(key).Sign([]);
        Assert.Equal(expectedSignature, signature);

        var document = new LicenseDocument(DummyPayload, [], signature);
        Assert.True(LicenseVerifier.ValidateSignature(document, expectedPublicKey));
    }

    [Fact]
    public void ValidateSignature_Rfc8032Test2_MatchesVectorAndVerifies()
    {
        var seed = Convert.FromHexString(
            "4ccd089b28ff96da9db6c346ec114e0f5b8a319f35aba624da8cf6ed4fb8a6fb");
        var expectedPublicKey = Convert.FromHexString(
            "3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c");
        var expectedSignature = Convert.FromHexString(
            "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da"
            + "085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00");
        var message = new byte[] { 0x72 };

        var key = Ed25519TestSigner.CreateKey(seed);
        Assert.Equal(expectedPublicKey, key.PublicKey);
        var signature = new Ed25519TestSigner(key).Sign(message);
        Assert.Equal(expectedSignature, signature);

        var document = new LicenseDocument(DummyPayload, message, signature);
        Assert.True(LicenseVerifier.ValidateSignature(document, expectedPublicKey));
    }

    [Fact]
    public void ValidateSignature_TamperedMessageOrSignatureOrWrongKey_ReturnsFalse()
    {
        var key = Ed25519TestSigner.CreateKey(7);
        var signer = new Ed25519TestSigner(key);
        var message = Encoding.UTF8.GetBytes("payload");
        var signature = signer.Sign(message);

        Assert.True(LicenseVerifier.ValidateSignature(
            new LicenseDocument(DummyPayload, message, signature),
            key.PublicKey));

        Assert.False(LicenseVerifier.ValidateSignature(
            new LicenseDocument(DummyPayload, Encoding.UTF8.GetBytes("payloaD"), signature),
            key.PublicKey));

        var tamperedSignature = signature.ToArray();
        tamperedSignature[0] ^= 0x01;
        Assert.False(LicenseVerifier.ValidateSignature(
            new LicenseDocument(DummyPayload, message, tamperedSignature),
            key.PublicKey));

        var otherKey = Ed25519TestSigner.CreateKey(8);
        Assert.False(LicenseVerifier.ValidateSignature(
            new LicenseDocument(DummyPayload, message, signature),
            otherKey.PublicKey));
    }

    [Fact]
    public void ValidateSignature_NonCanonicalSAndWrongLengths_ReturnsFalse()
    {
        var key = Ed25519TestSigner.CreateKey(9);
        var message = Encoding.UTF8.GetBytes("payload");
        var signature = new Ed25519TestSigner(key).Sign(message);

        var nonCanonical = signature.ToArray();
        nonCanonical.AsSpan(32, 32).Fill(0xFF);
        Assert.False(LicenseVerifier.ValidateSignature(
            new LicenseDocument(DummyPayload, message, nonCanonical),
            key.PublicKey));

        Assert.False(LicenseVerifier.ValidateSignature(
            new LicenseDocument(DummyPayload, message, signature.AsSpan(0, 63).ToArray()),
            key.PublicKey));
        Assert.False(LicenseVerifier.ValidateSignature(
            new LicenseDocument(DummyPayload, message, signature),
            key.PublicKey.AsSpan(0, 31)));

        Assert.Throws<ArgumentNullException>(() =>
            LicenseVerifier.ValidateSignature(null!, key.PublicKey));
    }

    [Fact]
    public void ValidateSignature_PointEncodingVariants_AllRejectedForWrongSignature()
    {
        var key = Ed25519TestSigner.CreateKey(10);
        var message = Encoding.UTF8.GetBytes("payload");

        for (byte y = 0; y < 48; y++)
        {
            var signature = new byte[64];
            signature[0] = y;
            signature[31] = (byte)(y % 2 == 0 ? 0x80 : 0x00);
            Assert.False(LicenseVerifier.ValidateSignature(
                new LicenseDocument(DummyPayload, message, signature),
                key.PublicKey));
        }

        var boundarySignature = new byte[64];
        boundarySignature[0] = 0xFF;
        boundarySignature[1] = 0xFF;
        boundarySignature.AsSpan(0, 32).Fill(0xFF);
        Assert.False(LicenseVerifier.ValidateSignature(
            new LicenseDocument(DummyPayload, message, boundarySignature),
            key.PublicKey));
    }

    [Fact]
    public void IsValidPublicKey_RejectsInvalidPointsAndLengths()
    {
        var validKey = Ed25519TestSigner.CreateKey(11);

        Assert.True(LicenseVerifier.IsValidPublicKey(validKey.PublicKey));
        Assert.False(LicenseVerifier.IsValidPublicKey(validKey.PublicKey.AsSpan(0, 31)));
        Assert.False(LicenseVerifier.IsValidPublicKey(new byte[32]));
        Assert.False(LicenseVerifier.IsValidPublicKey(Enumerable.Repeat((byte)0xFF, 32).ToArray()));

        var identity = new byte[32];
        identity[0] = 1;
        Assert.False(LicenseVerifier.IsValidPublicKey(identity));

        var zeroWithSignBit = new byte[32];
        zeroWithSignBit[31] = 0x80;
        Assert.False(LicenseVerifier.IsValidPublicKey(zeroWithSignBit));
    }

    [Fact]
    public void Verify_ValidLicense_ReturnsValidSnapshotFields()
    {
        var key = Ed25519TestSigner.CreateKey(12);
        var issuedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var expiresAt = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var document = Ed25519TestSigner.CreateLicense(
            key,
            "lic-123",
            "ACME",
            issuedAt,
            expiresAt,
            ["ui_branding", "batch_export_concurrency"],
            gracePeriodDays: 10);

        var evaluation = LicenseVerifier.Verify(
            document.Json,
            key.PublicKeyBase64,
            issuedAt.AddMonths(1),
            30);

        Assert.Equal(LicenseState.Valid, evaluation.State);
        Assert.False(evaluation.InGracePeriod);
        Assert.Equal(LicenseReasonCodes.Valid, evaluation.ReasonCode);
        Assert.NotNull(evaluation.Payload);
        Assert.Equal("lic-123", evaluation.Payload!.LicenseId);
        Assert.Equal("ACME", evaluation.Payload.Customer);
        Assert.Equal(issuedAt, evaluation.Payload.IssuedAt);
        Assert.Equal(expiresAt, evaluation.Payload.ExpiresAt);
        Assert.Equal(["ui_branding", "batch_export_concurrency"], evaluation.Payload.Features);
        Assert.Equal(10, evaluation.Payload.MaxNodes);
        Assert.Equal(2, evaluation.Payload.MaxInstances);
        Assert.Equal(10, evaluation.Payload.GracePeriodDays);
        Assert.Equal(expiresAt.AddDays(10), evaluation.GracePeriodEndsAt);
    }

    [Fact]
    public void Verify_ExpiryAndGracePeriodBoundaries_UsePayloadAndDefaultGrace()
    {
        var key = Ed25519TestSigner.CreateKey(13);
        var issuedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var expiresAt = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var document = Ed25519TestSigner.CreateLicense(
            key,
            "lic-grace",
            "ACME",
            issuedAt,
            expiresAt,
            ["ui_branding"],
            gracePeriodDays: 5);

        var beforeExpiry = LicenseVerifier.Verify(document.Json, key.PublicKeyBase64, expiresAt.AddSeconds(-1), 30);
        Assert.Equal(LicenseState.Valid, beforeExpiry.State);
        Assert.False(beforeExpiry.InGracePeriod);
        Assert.Equal(expiresAt.AddDays(5), beforeExpiry.GracePeriodEndsAt);

        var atExpiry = LicenseVerifier.Verify(document.Json, key.PublicKeyBase64, expiresAt, 30);
        Assert.Equal(LicenseState.Expired, atExpiry.State);
        Assert.True(atExpiry.InGracePeriod);
        Assert.Equal(LicenseReasonCodes.ExpiredGracePeriod, atExpiry.ReasonCode);

        var beforeGraceEnd = LicenseVerifier.Verify(
            document.Json,
            key.PublicKeyBase64,
            expiresAt.AddDays(5).AddSeconds(-1),
            30);
        Assert.Equal(LicenseState.Expired, beforeGraceEnd.State);
        Assert.True(beforeGraceEnd.InGracePeriod);

        var atGraceEnd = LicenseVerifier.Verify(document.Json, key.PublicKeyBase64, expiresAt.AddDays(5), 30);
        Assert.Equal(LicenseState.Expired, atGraceEnd.State);
        Assert.False(atGraceEnd.InGracePeriod);
        Assert.Equal(LicenseReasonCodes.Expired, atGraceEnd.ReasonCode);

        var defaultGraceDocument = Ed25519TestSigner.CreateLicense(
            key,
            "lic-default-grace",
            "ACME",
            issuedAt,
            expiresAt,
            ["ui_branding"]);
        var defaultGrace = LicenseVerifier.Verify(
            defaultGraceDocument.Json,
            key.PublicKeyBase64,
            expiresAt.AddDays(29),
            30);
        Assert.Equal(LicenseState.Expired, defaultGrace.State);
        Assert.True(defaultGrace.InGracePeriod);
        Assert.Equal(expiresAt.AddDays(30), defaultGrace.GracePeriodEndsAt);

        var zeroGraceDocument = Ed25519TestSigner.CreateLicense(
            key,
            "lic-zero-grace",
            "ACME",
            issuedAt,
            expiresAt,
            ["ui_branding"],
            gracePeriodDays: 0);
        var zeroGrace = LicenseVerifier.Verify(
            zeroGraceDocument.Json,
            key.PublicKeyBase64,
            expiresAt,
            30);
        Assert.Equal(LicenseState.Expired, zeroGrace.State);
        Assert.False(zeroGrace.InGracePeriod);
    }

    [Fact]
    public void Verify_TamperedPayloadOrSignature_ReturnsInvalidSignature()
    {
        var key = Ed25519TestSigner.CreateKey(14);
        var issuedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var expiresAt = issuedAt.AddYears(1);
        var document = Ed25519TestSigner.CreateLicense(
            key,
            "lic-tamper",
            "ACME",
            issuedAt,
            expiresAt);

        var tamperedPayload = document.Json.Replace("\"customer\":\"ACME\"", "\"customer\":\"ATTACKER\"");
        var payloadTampered = LicenseVerifier.Verify(
            tamperedPayload,
            key.PublicKeyBase64,
            issuedAt.AddDays(1),
            30);
        Assert.Equal(LicenseState.Invalid, payloadTampered.State);
        Assert.Equal(LicenseFailureCodes.SignatureInvalid, payloadTampered.ReasonCode);

        var corruptDocument = Ed25519TestSigner.CreateLicense(
            key,
            "lic-corrupt",
            "ACME",
            issuedAt,
            expiresAt,
            corruptSignature: true);
        var signatureInvalid = LicenseVerifier.Verify(
            corruptDocument.Json,
            key.PublicKeyBase64,
            issuedAt.AddDays(1),
            30);
        Assert.Equal(LicenseState.Invalid, signatureInvalid.State);
        Assert.Equal(LicenseFailureCodes.SignatureInvalid, signatureInvalid.ReasonCode);

        var wrongKey = Ed25519TestSigner.CreateKey(15);
        var wrongKeyEvaluation = LicenseVerifier.Verify(
            document.Json,
            wrongKey.PublicKeyBase64,
            issuedAt.AddDays(1),
            30);
        Assert.Equal(LicenseState.Invalid, wrongKeyEvaluation.State);
        Assert.Equal(LicenseFailureCodes.SignatureInvalid, wrongKeyEvaluation.ReasonCode);
    }

    [Theory]
    [InlineData("not-base64")]
    [InlineData("")]
    [InlineData("AAAA")]
    public void Verify_InvalidPublicKey_ReturnsPublicKeyInvalid(string publicKey)
    {
        var evaluation = LicenseVerifier.Verify("{}", publicKey, DateTimeOffset.UtcNow, 30);

        Assert.Equal(LicenseState.Invalid, evaluation.State);
        Assert.Equal(LicenseFailureCodes.PublicKeyInvalid, evaluation.ReasonCode);
    }

    [Fact]
    public void Verify_PublicKeyBytesInvalidPoint_ReturnsPublicKeyInvalid()
    {
        var invalidKey = new byte[32];
        var invalidKeyBase64 = Convert.ToBase64String(invalidKey);
        var evaluation = LicenseVerifier.Verify("{}", invalidKeyBase64, DateTimeOffset.UtcNow, 30);
        Assert.Equal(LicenseFailureCodes.PublicKeyInvalid, evaluation.ReasonCode);

        var evaluationBytes = LicenseVerifier.Verify("{}", invalidKey, DateTimeOffset.UtcNow, 30);
        Assert.Equal(LicenseFailureCodes.PublicKeyInvalid, evaluationBytes.ReasonCode);
    }

    [Fact]
    public void Verify_MalformedJson_ReturnsFormatInvalid()
    {
        var key = Ed25519TestSigner.CreateKey(16);

        var evaluation = LicenseVerifier.Verify("{", key.PublicKeyBase64, DateTimeOffset.UtcNow, 30);

        Assert.Equal(LicenseState.Invalid, evaluation.State);
        Assert.Equal(LicenseFailureCodes.FormatInvalid, evaluation.ReasonCode);
    }

    [Fact]
    public void TryDecodePublicKey_HandlesNullAndMalformedValues()
    {
        Assert.False(LicenseVerifier.TryDecodePublicKey(null, out _));
        Assert.False(LicenseVerifier.TryDecodePublicKey(" ", out _));
        Assert.False(LicenseVerifier.TryDecodePublicKey("not-base64", out _));
        Assert.False(LicenseVerifier.TryDecodePublicKey(Convert.ToBase64String(new byte[31]), out _));

        var key = Ed25519TestSigner.CreateKey(17);
        Assert.True(LicenseVerifier.TryDecodePublicKey(key.PublicKeyBase64, out var decoded));
        Assert.Equal(key.PublicKey, decoded);
        Assert.Equal(32, SHA256.HashData(decoded).Length);
    }
}
