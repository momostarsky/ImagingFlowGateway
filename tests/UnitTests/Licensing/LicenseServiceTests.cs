using System.Text.Json;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Licensing;
using ImagingFlow.Gateway.TestSupport;

namespace ImagingFlow.Gateway.UnitTests.Licensing;

public sealed class LicenseServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        $"imagingflow-license-tests-{Guid.NewGuid():N}");
    private readonly Ed25519TestKey _key = Ed25519TestSigner.CreateKey(21);
    private readonly DateTimeOffset _issuedAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly DateTimeOffset _expiresAt = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    public LicenseServiceTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void GetSnapshot_WithoutPathOrExistingFile_ReturnsMissing()
    {
        var withoutPath = new LicenseService(new LicensingOptions());
        var missingSnapshot = withoutPath.GetSnapshot();
        Assert.Equal(LicenseState.Missing, missingSnapshot.State);
        Assert.False(missingSnapshot.InGracePeriod);
        Assert.Empty(missingSnapshot.Features);
        Assert.Equal(LicenseReasonCodes.Missing, missingSnapshot.ReasonCode);
        Assert.Null(missingSnapshot.IssuedAt);
        Assert.Null(missingSnapshot.ExpiresAt);
        Assert.Null(missingSnapshot.GracePeriodEndsAt);

        var missingFile = new LicenseService(new LicensingOptions
        {
            LicenseFilePath = Path.Combine(_directory, "absent.json"),
            PublicKey = _key.PublicKeyBase64,
        });
        var missingFileSnapshot = missingFile.GetSnapshot();
        Assert.Equal(LicenseState.Missing, missingFileSnapshot.State);
        Assert.Equal(LicenseReasonCodes.Missing, missingFileSnapshot.ReasonCode);
    }

    [Fact]
    public void GetSnapshot_DirectoryPath_ReturnsMissing()
    {
        var service = new LicenseService(new LicensingOptions
        {
            LicenseFilePath = _directory,
            PublicKey = _key.PublicKeyBase64,
        });

        var snapshot = service.GetSnapshot();

        Assert.Equal(LicenseState.Missing, snapshot.State);
    }

    [Fact]
    public void GetSnapshot_ValidLicense_ReturnsSafeSnapshotFields()
    {
        var clock = new MutableClock(_issuedAt.AddDays(10));
        var path = WriteNewFile(
            "valid.json",
            Ed25519TestSigner.CreateLicense(
                _key,
                "lic-123",
                "SENSITIVE-CUSTOMER",
                _issuedAt,
                _expiresAt,
                ["ui_branding", "batch_export_concurrency"],
                gracePeriodDays: 7));
        var service = new LicenseService(
            new LicensingOptions
            {
                LicenseFilePath = path,
                PublicKey = _key.PublicKeyBase64,
                GracePeriodDays = 30,
            },
            clock);

        var snapshot = service.GetSnapshot();

        Assert.Equal(LicenseState.Valid, snapshot.State);
        Assert.False(snapshot.InGracePeriod);
        Assert.Equal(_issuedAt, snapshot.IssuedAt);
        Assert.Equal(_expiresAt, snapshot.ExpiresAt);
        Assert.Equal(_expiresAt.AddDays(7), snapshot.GracePeriodEndsAt);
        Assert.Equal(["ui_branding", "batch_export_concurrency"], snapshot.Features);
        Assert.Equal(LicenseReasonCodes.Valid, snapshot.ReasonCode);

        var serialized = JsonSerializer.Serialize(snapshot);
        Assert.DoesNotContain("SENSITIVE-CUSTOMER", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("lic-123", serialized, StringComparison.Ordinal);
    }

    [Fact]
    public void GetSnapshot_ClockAdvancesWithoutFileChange_ReevaluatesExpiryAndGrace()
    {
        var clock = new MutableClock(_expiresAt.AddSeconds(-1));
        var path = WriteNewFile(
            "clock.json",
            Ed25519TestSigner.CreateLicense(
                _key,
                "lic-clock",
                "ACME",
                _issuedAt,
                _expiresAt,
                gracePeriodDays: 2));
        var service = new LicenseService(
            new LicensingOptions
            {
                LicenseFilePath = path,
                PublicKey = _key.PublicKeyBase64,
            },
            clock);

        Assert.Equal(LicenseState.Valid, service.GetSnapshot().State);

        clock.Now = _expiresAt;
        var grace = service.GetSnapshot();
        Assert.Equal(LicenseState.Expired, grace.State);
        Assert.True(grace.InGracePeriod);
        Assert.Equal(LicenseReasonCodes.ExpiredGracePeriod, grace.ReasonCode);

        clock.Now = _expiresAt.AddDays(2);
        var expired = service.GetSnapshot();
        Assert.Equal(LicenseState.Expired, expired.State);
        Assert.False(expired.InGracePeriod);
        Assert.Equal(LicenseReasonCodes.Expired, expired.ReasonCode);
    }

    [Fact]
    public void GetSnapshot_FileMetadataChanges_ReloadsAndRevalidates()
    {
        var clock = new MutableClock(_issuedAt.AddDays(10));
        var path = Path.Combine(_directory, "reload.json");
        var validDocument = Ed25519TestSigner.CreateLicense(
            _key,
            "lic-reload",
            "ACME",
            _issuedAt,
            _expiresAt);
        File.WriteAllText(path, validDocument.Json);
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        var service = new LicenseService(
            new LicensingOptions
            {
                LicenseFilePath = path,
                PublicKey = _key.PublicKeyBase64,
            },
            clock);

        Assert.Equal(LicenseState.Valid, service.GetSnapshot().State);
        Assert.Equal(LicenseState.Valid, service.GetSnapshot().State);

        var corruptDocument = Ed25519TestSigner.CreateLicense(
            _key,
            "lic-reload",
            "ACME",
            _issuedAt,
            _expiresAt,
            corruptSignature: true);
        File.WriteAllText(path, corruptDocument.Json);
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 2, 0, 1, 0, DateTimeKind.Utc));

        var invalid = service.GetSnapshot();
        Assert.Equal(LicenseState.Invalid, invalid.State);
        Assert.Equal(LicenseFailureCodes.SignatureInvalid, invalid.ReasonCode);

        File.WriteAllText(path, validDocument.Json);
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 2, 0, 2, 0, DateTimeKind.Utc));
        Assert.Equal(LicenseState.Valid, service.GetSnapshot().State);

        File.Delete(path);
        Assert.Equal(LicenseState.Missing, service.GetSnapshot().State);
    }

    [Fact]
    public void GetSnapshot_MalformedFile_ReturnsFormatInvalid()
    {
        var path = Path.Combine(_directory, "malformed.json");
        File.WriteAllText(path, "{\"payload\":{},");
        var service = new LicenseService(new LicensingOptions
        {
            LicenseFilePath = path,
            PublicKey = _key.PublicKeyBase64,
        });

        var snapshot = service.GetSnapshot();

        Assert.Equal(LicenseState.Invalid, snapshot.State);
        Assert.Equal(LicenseFailureCodes.FormatInvalid, snapshot.ReasonCode);
    }

    [Fact]
    public void GetSnapshot_InvalidPublicKeyOverride_ReturnsPublicKeyInvalidWhenLicenseExists()
    {
        var path = WriteNewFile(
            "invalid-key.json",
            Ed25519TestSigner.CreateLicense(
                _key,
                "lic-1",
                "ACME",
                _issuedAt,
                _expiresAt));
        var service = new LicenseService(new LicensingOptions
        {
            LicenseFilePath = path,
            PublicKey = Convert.ToBase64String(new byte[32]),
        });

        var snapshot = service.GetSnapshot();

        Assert.Equal(LicenseState.Invalid, snapshot.State);
        Assert.Equal(LicenseFailureCodes.PublicKeyInvalid, snapshot.ReasonCode);

        var missingPathService = new LicenseService(new LicensingOptions
        {
            LicenseFilePath = Path.Combine(_directory, "does-not-exist.json"),
            PublicKey = Convert.ToBase64String(new byte[32]),
        });
        Assert.Equal(LicenseState.Missing, missingPathService.GetSnapshot().State);
    }

    [Fact]
    public void GetSnapshot_WhitespacePublicKey_UsesEmbeddedKeyAndRejectsTestSignature()
    {
        var path = WriteNewFile(
            "embedded-key.json",
            Ed25519TestSigner.CreateLicense(
                _key,
                "lic-1",
                "ACME",
                _issuedAt,
                _expiresAt));
        var service = new LicenseService(new LicensingOptions
        {
            LicenseFilePath = path,
            PublicKey = "   ",
        });

        var snapshot = service.GetSnapshot();

        Assert.Equal(LicenseState.Invalid, snapshot.State);
        Assert.Equal(LicenseFailureCodes.SignatureInvalid, snapshot.ReasonCode);
    }

    [Fact]
    public void GetSnapshot_InvalidPathCharacters_ReturnsFileReadFailed()
    {
        var service = new LicenseService(new LicensingOptions
        {
            LicenseFilePath = Path.Combine(_directory, "bad\0name.json"),
            PublicKey = _key.PublicKeyBase64,
        });

        var snapshot = service.GetSnapshot();

        Assert.Equal(LicenseState.Invalid, snapshot.State);
        Assert.Equal(LicenseFailureCodes.FileReadFailed, snapshot.ReasonCode);
    }

    [Fact]
    public void Constructor_NullOptions_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new LicenseService(null!));
    }

    private string WriteNewFile(string name, LicenseTestDocument document)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, document.Json);
        return path;
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
