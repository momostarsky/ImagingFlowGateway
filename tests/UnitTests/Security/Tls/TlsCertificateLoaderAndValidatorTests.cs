using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Security.Tls;

namespace ImagingFlow.Gateway.UnitTests.Security.Tls;

public sealed class TlsCertificateLoaderTests
{
    [Fact]
    public void Load_MissingPathOrFile_ReturnsCertificateMissing()
    {
        using var directory = new TemporaryDirectory();
        var loader = new TlsCertificateLoader();

        var nullResult = loader.Load(new TlsOptions { CertificatePath = null }, SslProtocols.Tls12);
        var missingResult = loader.Load(
            new TlsOptions { CertificatePath = directory.File("missing.pfx") },
            SslProtocols.Tls12);

        Assert.False(nullResult.Success);
        Assert.Equal("TLS_CERTIFICATE_MISSING", nullResult.FailureCode);
        Assert.Equal("TLS_CERTIFICATE_MISSING", missingResult.FailureCode);
    }

    [Fact]
    public void Load_InvalidPfx_ReturnsCertificateLoadFailed()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.File("invalid.pfx");
        File.WriteAllText(path, "not a pfx");
        var loader = new TlsCertificateLoader();

        var result = loader.Load(
            CreateOptions(path),
            SslProtocols.Tls12);

        Assert.False(result.Success);
        Assert.Equal("TLS_CERTIFICATE_LOAD_FAILED", result.FailureCode);
    }

    [Fact]
    public void Load_CertificateWithoutPrivateKey_ReturnsPrivateKeyMissing()
    {
        using var directory = new TemporaryDirectory();
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var path = directory.File("public-only.pfx");
            using var publicOnly = X509CertificateLoader.LoadCertificate(certificate.RawData);
            File.WriteAllBytes(path, publicOnly.Export(X509ContentType.Pfx, TlsTestCertificates.Password));
            var loader = new TlsCertificateLoader();

            var result = loader.Load(
            CreateOptions(path),
            SslProtocols.Tls12);

            Assert.False(result.Success);
            Assert.Equal("TLS_CERTIFICATE_PRIVATE_KEY_MISSING", result.FailureCode);
        }
    }

    [Fact]
    public void Load_NotYetValidCertificate_ReturnsNotYetValid()
    {
        using var directory = new TemporaryDirectory();
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var path = directory.File("server.pfx");
            TlsTestCertificates.WritePfx(certificate, path);
            var loader = new TlsCertificateLoader(
                new UnitTestTimeProvider(DateTimeOffset.UtcNow.AddDays(-30)));

            var result = loader.Load(
            CreateOptions(path),
            SslProtocols.Tls12);

            Assert.False(result.Success);
            Assert.Equal("TLS_CERTIFICATE_NOT_YET_VALID", result.FailureCode);
        }
    }

    [Fact]
    public void Load_ExpiredCertificate_ReturnsExpired()
    {
        using var directory = new TemporaryDirectory();
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var path = directory.File("server.pfx");
            TlsTestCertificates.WritePfx(certificate, path);
            var loader = new TlsCertificateLoader(
                new UnitTestTimeProvider(DateTimeOffset.UtcNow.AddDays(90)));

            var result = loader.Load(
            CreateOptions(path),
            SslProtocols.Tls12);

            Assert.False(result.Success);
            Assert.Equal("TLS_CERTIFICATE_EXPIRED", result.FailureCode);
        }
    }

    [Fact]
    public void Load_CustomProbeFailure_ReturnsHandshakeProbeFailed()
    {
        using var directory = new TemporaryDirectory();
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var path = directory.File("server.pfx");
            TlsTestCertificates.WritePfx(certificate, path);
            var loader = new TlsCertificateLoader(handshakeProbe: (_, _) => false);

            var result = loader.Load(
            CreateOptions(path),
            SslProtocols.Tls12);

            Assert.False(result.Success);
            Assert.Equal("TLS_HANDSHAKE_PROBE_FAILED", result.FailureCode);
        }
    }

    [Fact]
    public void Load_DefaultLoopbackProbeFailure_ReturnsHandshakeProbeFailed()
    {
        using var directory = new TemporaryDirectory();
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var path = directory.File("server.pfx");
            TlsTestCertificates.WritePfx(certificate, path);
            var loader = new TlsCertificateLoader();

#pragma warning disable CA5397 // 使用已被禁用的协议以覆盖回环探测失败分支。
            const SslProtocols unsupportedProtocols = (SslProtocols)48;
#pragma warning restore CA5397
            var result = loader.Load(new TlsOptions
            {
                CertificatePath = path,
                CertificatePassword = TlsTestCertificates.Password,
            }, unsupportedProtocols);

            Assert.False(result.Success);
            Assert.Equal("TLS_HANDSHAKE_PROBE_FAILED", result.FailureCode);
        }
    }

    [Fact]
    public void Load_ValidPfxWithPemTrustedCa_Succeeds()
    {
        using var directory = new TemporaryDirectory();
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var path = directory.File("server.pfx");
            var caPath = directory.File("ca.pem");
            TlsTestCertificates.WritePfx(certificate, path);
            TlsTestCertificates.WriteCertificatePem(root, caPath);
            var timeProvider = new UnitTestTimeProvider(DateTimeOffset.UtcNow);
            var loader = new TlsCertificateLoader(timeProvider, (_, _) => true);

            var result = loader.Load(
                new TlsOptions
                {
                    CertificatePath = path,
                    CertificatePassword = TlsTestCertificates.Password,
                    TrustedCaPath = caPath,
                },
                SslProtocols.Tls12 | SslProtocols.Tls13);

            Assert.True(result.Success, result.FailureMessage);
            Assert.NotNull(result.Certificate);
            Assert.Single(result.TrustedRoots!);
            Assert.Equal(timeProvider.GetUtcNow(), loader.UtcNow);
            result.Certificate!.Dispose();
            foreach (var trustedRoot in result.TrustedRoots!)
            {
                trustedRoot.Dispose();
            }
        }
    }

    [Fact]
    public void Load_ValidPemCertificateWithPrivateKeyAndDerTrustedCa_Succeeds()
    {
        using var directory = new TemporaryDirectory();
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var path = directory.File("server.pem");
            var caPath = directory.File("ca.cer");
            TlsTestCertificates.WritePemWithPrivateKey(certificate, path);
            TlsTestCertificates.WriteCertificateDer(root, caPath);
            var loader = new TlsCertificateLoader(handshakeProbe: (_, _) => true);

            var result = loader.Load(
                new TlsOptions
                {
                    CertificatePath = path,
                    CertificatePassword = TlsTestCertificates.Password,
                    TrustedCaPath = caPath,
                },
                SslProtocols.Tls12);

            Assert.True(result.Success, result.FailureMessage);
            Assert.Single(result.TrustedRoots!);
            result.Certificate!.Dispose();
            foreach (var trustedRoot in result.TrustedRoots!)
            {
                trustedRoot.Dispose();
            }
        }
    }

    [Fact]
    public void Load_WithoutTrustedCa_ReturnsEmptyRoots()
    {
        using var directory = new TemporaryDirectory();
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var path = directory.File("server.pfx");
            TlsTestCertificates.WritePfx(certificate, path);
            var loader = new TlsCertificateLoader(handshakeProbe: (_, _) => true);

            var result = loader.Load(new TlsOptions
            {
                CertificatePath = path,
                CertificatePassword = TlsTestCertificates.Password,
                TrustedCaPath = " ",
            }, SslProtocols.Tls12);

            Assert.True(result.Success);
            Assert.Empty(result.TrustedRoots!);
            result.Certificate!.Dispose();
        }
    }

    [Fact]
    public void Load_MissingOrInvalidTrustedCa_ReturnsTrustedCaLoadFailed()
    {
        using var directory = new TemporaryDirectory();
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var path = directory.File("server.pfx");
            TlsTestCertificates.WritePfx(certificate, path);
            var invalidCa = directory.File("bad-ca.pem");
            File.WriteAllText(invalidCa, "not a certificate");
            var loader = new TlsCertificateLoader(handshakeProbe: (_, _) => true);

            var missing = loader.Load(
                new TlsOptions
                {
                    CertificatePath = path,
                    CertificatePassword = TlsTestCertificates.Password,
                    TrustedCaPath = directory.File("missing-ca.pem"),
                },
                SslProtocols.Tls12);
            var invalid = loader.Load(
                new TlsOptions
                {
                    CertificatePath = path,
                    CertificatePassword = TlsTestCertificates.Password,
                    TrustedCaPath = invalidCa,
                },
                SslProtocols.Tls12);

            Assert.Equal("TLS_TRUSTED_CA_LOAD_FAILED", missing.FailureCode);
            Assert.Equal("TLS_TRUSTED_CA_LOAD_FAILED", invalid.FailureCode);
        }
    }

    private static TlsOptions CreateOptions(string path)
        => new()
        {
            CertificatePath = path,
            CertificatePassword = TlsTestCertificates.Password,
        };
}

public sealed class TlsCertificateValidatorTests
{
    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        var reporter = new RecordingTlsEventReporter();

        Assert.Throws<ArgumentNullException>(() => new TlsCertificateValidator(null!, reporter));
        Assert.Throws<ArgumentNullException>(() => new TlsCertificateValidator(new StaticTlsCertificateProvider(null), null!));
    }

    [Fact]
    public void Validate_NullRequest_Throws()
    {
        var validator = CreateValidator(new StaticTlsCertificateProvider(null));

        Assert.Throws<ArgumentNullException>(() => validator.Validate(null!));
    }

    [Fact]
    public void Validate_ProviderWithoutMaterial_ReturnsNotConfigured()
    {
        var validator = CreateValidator(new StaticTlsCertificateProvider(null));

        var result = validator.Validate(new TlsValidationRequest(null, "localhost", TlsPeerRole.Client));

        Assert.False(result.Success);
        Assert.Equal("TLS_NOT_CONFIGURED", result.FailureCode);
    }

    [Fact]
    public void Validate_MissingPeerCertificate_Rejects()
    {
        using var serverCert = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var material = TlsTestCertificates.CreateMaterial(serverCert);
            var reporter = new RecordingTlsEventReporter();
            var validator = CreateValidator(new StaticTlsCertificateProvider(material), reporter);

            var result = validator.Validate(new TlsValidationRequest(null, "peer", TlsPeerRole.Client));

            Assert.False(result.Success);
            Assert.Equal("TLS_CERTIFICATE_MISSING", result.FailureCode);
            Assert.Single(reporter.CertificateRejections);
        }
    }

    [Fact]
    public void Validate_NotYetValidAndExpired_Reject()
    {
        using var serverCert = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var material = TlsTestCertificates.CreateMaterial(serverCert);
            var reporter = new RecordingTlsEventReporter();
            var earlyValidator = CreateValidator(
                new StaticTlsCertificateProvider(material),
                reporter,
                new UnitTestTimeProvider(DateTimeOffset.UtcNow.AddDays(-30)));
            var lateValidator = CreateValidator(
                new StaticTlsCertificateProvider(material),
                reporter,
                new UnitTestTimeProvider(DateTimeOffset.UtcNow.AddDays(90)));

            var early = earlyValidator.Validate(new TlsValidationRequest(serverCert, "localhost", TlsPeerRole.Server));
            var late = lateValidator.Validate(new TlsValidationRequest(serverCert, "localhost", TlsPeerRole.Server));

            Assert.Equal("TLS_CERTIFICATE_NOT_YET_VALID", early.FailureCode);
            Assert.Equal("TLS_CERTIFICATE_EXPIRED", late.FailureCode);
            Assert.Equal(2, reporter.CertificateRejections.Count);
        }
    }

    [Fact]
    public void Validate_WhitelistedBySha1AndSha256_SkipsTrustAndNameChecksButStillChecksTime()
    {
        using var serverCert = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var sha1 = serverCert.Thumbprint;
            var sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(serverCert.RawData));
            var reporter = new RecordingTlsEventReporter();
            var validator = CreateValidator(
                new StaticTlsCertificateProvider(
                    TlsTestCertificates.CreateMaterial(serverCert, allowedThumbprints: [sha1, sha256])),
                reporter);

            var bySha1 = validator.Validate(new TlsValidationRequest(serverCert, null, TlsPeerRole.Server));
            var bySha256 = validator.Validate(new TlsValidationRequest(serverCert, "wrong-host", TlsPeerRole.Client));
            var expiredValidator = CreateValidator(
                new StaticTlsCertificateProvider(
                    TlsTestCertificates.CreateMaterial(serverCert, allowedThumbprints: [sha1])),
                reporter,
                new UnitTestTimeProvider(DateTimeOffset.UtcNow.AddDays(90)));
            var expired = expiredValidator.Validate(
                new TlsValidationRequest(serverCert, "localhost", TlsPeerRole.Server));

            Assert.True(bySha1.Success);
            Assert.True(bySha1.Whitelisted);
            Assert.True(bySha256.Success);
            Assert.Equal(2, reporter.WhitelistMatches.Count);
            Assert.Equal("TLS_CERTIFICATE_EXPIRED", expired.FailureCode);
        }
    }

    [Fact]
    public void Validate_ServerTargetMissingAndNameMismatch_Reject()
    {
        using var serverCert = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var material = TlsTestCertificates.CreateMaterial(serverCert, [root]);
            var reporter = new RecordingTlsEventReporter();
            var validator = CreateValidator(new StaticTlsCertificateProvider(material), reporter);

            var missingTarget = validator.Validate(new TlsValidationRequest(serverCert, " ", TlsPeerRole.Server));
            var mismatch = validator.Validate(new TlsValidationRequest(serverCert, "wrong.test", TlsPeerRole.Server));

            Assert.Equal("TLS_TARGET_HOST_MISSING", missingTarget.FailureCode);
            Assert.Equal("TLS_CERTIFICATE_NAME_MISMATCH", mismatch.FailureCode);
            Assert.Equal(2, reporter.CertificateRejections.Count);
        }
    }

    [Fact]
    public void Validate_TrustedChainAndClientRole_Succeed()
    {
        using var serverCert = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            var material = TlsTestCertificates.CreateMaterial(serverCert, [root]);
            var reporter = new RecordingTlsEventReporter();
            var validator = CreateValidator(new StaticTlsCertificateProvider(material), reporter);

            var serverResult = validator.Validate(new TlsValidationRequest(serverCert, "localhost", TlsPeerRole.Server));
            var clientResult = validator.Validate(new TlsValidationRequest(serverCert, null, TlsPeerRole.Client));

            Assert.True(serverResult.Success);
            Assert.False(serverResult.Whitelisted);
            Assert.True(clientResult.Success);
            Assert.Empty(reporter.CertificateRejections);
        }
    }

    [Fact]
    public void Validate_UntrustedCertificate_RejectsAsUntrusted()
    {
        using var serverCert = TlsTestCertificates.CreateServerCertificate(out var root);
        using var otherRoot = TlsTestCertificates.CreateRoot();
        using (root)
        {
            var withOtherRoot = CreateValidator(
                new StaticTlsCertificateProvider(
                    TlsTestCertificates.CreateMaterial(serverCert, [otherRoot])));
            var withoutRoots = CreateValidator(
                new StaticTlsCertificateProvider(TlsTestCertificates.CreateMaterial(serverCert)));

            var otherResult = withOtherRoot.Validate(
                new TlsValidationRequest(serverCert, "localhost", TlsPeerRole.Server));
            var noRootsResult = withoutRoots.Validate(
                new TlsValidationRequest(serverCert, "localhost", TlsPeerRole.Server));

            Assert.Equal("TLS_CERTIFICATE_UNTRUSTED", otherResult.FailureCode);
            Assert.Equal("TLS_CERTIFICATE_UNTRUSTED", noRootsResult.FailureCode);
        }
    }

    private static TlsCertificateValidator CreateValidator(
        ITlsCertificateProvider provider,
        ITlsEventReporter? reporter = null,
        TimeProvider? timeProvider = null)
        => new(provider, reporter ?? new RecordingTlsEventReporter(), timeProvider);
}
