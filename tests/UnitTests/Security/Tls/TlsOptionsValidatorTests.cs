using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ImagingFlow.Gateway.Security.Tls;

namespace ImagingFlow.Gateway.UnitTests.Security.Tls;

public sealed class TlsOptionsValidatorTests
{
    [Fact]
    public void Validate_NullOptions_ReturnsError()
    {
        var errors = TlsOptionsValidator.Validate(null);

        Assert.Single(errors);
    }

    [Fact]
    public void Validate_DisabledOptions_ReturnsNoErrors()
    {
        var errors = TlsOptionsValidator.Validate(new TlsOptions { Enabled = false });

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_MissingCertificatePath_ReturnsError()
    {
        var options = new TlsOptions { Enabled = true, CertificatePath = null };

        var errors = TlsOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("CertificatePath is required", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_NonExistingCertificateAndTrustedCa_ReturnsErrors()
    {
        using var directory = new TemporaryDirectory();
        var options = new TlsOptions
        {
            Enabled = true,
            CertificatePath = directory.File("missing.pfx"),
            TrustedCaPath = directory.File("missing-ca.pem"),
        };

        var errors = TlsOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("CertificatePath file does not exist", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("TrustedCaPath file does not exist", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_InvalidPathCharacters_ReturnsInvalidPathError()
    {
        using var directory = new TemporaryDirectory();
        var options = new TlsOptions
        {
            Enabled = true,
            CertificatePath = directory.File("bad\0.pfx"),
        };

        var errors = TlsOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("not a valid file path", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_RequireClientCertificateWithoutTrustOrWhitelist_ReturnsError()
    {
        using var directory = new TemporaryDirectory();
        var certificatePath = directory.File("server.pfx");
        File.WriteAllBytes(certificatePath, [1]);
        var options = new TlsOptions
        {
            Enabled = true,
            CertificatePath = certificatePath,
            RequireClientCertificate = true,
            AllowedThumbprints = [],
        };

        var errors = TlsOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("TrustedCaPath or AllowedThumbprints", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_EmptyAndInvalidProtocols_ReturnsErrors()
    {
        using var directory = new TemporaryDirectory();
        var certificatePath = directory.File("server.pfx");
        File.WriteAllBytes(certificatePath, [1]);

        var emptyErrors = TlsOptionsValidator.Validate(new TlsOptions
        {
            Enabled = true,
            CertificatePath = certificatePath,
            Protocols = [],
        });
        var invalidErrors = TlsOptionsValidator.Validate(new TlsOptions
        {
            Enabled = true,
            CertificatePath = certificatePath,
            Protocols = ["Tls11", null!],
        });

        Assert.Contains(emptyErrors, error => error.Contains("Protocols must include", StringComparison.Ordinal));
        Assert.Contains(invalidErrors, error => error.Contains("Protocols only allows", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_InvalidThumbprintIntervalsAndCooldown_ReturnsErrors()
    {
        using var directory = new TemporaryDirectory();
        var certificatePath = directory.File("server.pfx");
        var trustedCaPath = directory.File("ca.pem");
        File.WriteAllBytes(certificatePath, [1]);
        File.WriteAllBytes(trustedCaPath, [1]);
        var options = new TlsOptions
        {
            Enabled = true,
            CertificatePath = certificatePath,
            TrustedCaPath = trustedCaPath,
            AllowedThumbprints = ["not-a-thumbprint"],
            CertificateRotationCheckIntervalSeconds = 0,
            AlertCooldownSeconds = -1,
        };

        var errors = TlsOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("AllowedThumbprints", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("CertificateRotationCheckIntervalSeconds", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("AlertCooldownSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_MaximumExceededIntervals_ReturnsErrors()
    {
        using var directory = new TemporaryDirectory();
        var certificatePath = directory.File("server.pfx");
        File.WriteAllBytes(certificatePath, [1]);
        var options = new TlsOptions
        {
            Enabled = true,
            CertificatePath = certificatePath,
            Protocols = ["TLS1.2", "Tls13"],
            AllowedThumbprints = [new string('A', 40), new string('b', 64)],
            RequireClientCertificate = true,
            CertificateRotationCheckIntervalSeconds = 86401,
            AlertCooldownSeconds = 86401,
        };

        var errors = TlsOptionsValidator.Validate(options);

        Assert.Contains(errors, error => error.Contains("CertificateRotationCheckIntervalSeconds", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("AlertCooldownSeconds", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, error => error.Contains("AllowedThumbprints", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ValidOptions_ReturnsNoErrors()
    {
        using var directory = new TemporaryDirectory();
        var certificatePath = directory.File("server.pfx");
        var trustedCaPath = directory.File("ca.pem");
        File.WriteAllBytes(certificatePath, [1]);
        File.WriteAllBytes(trustedCaPath, [1]);
        var options = new TlsOptions
        {
            Enabled = true,
            CertificatePath = certificatePath,
            TrustedCaPath = trustedCaPath,
            RequireClientCertificate = true,
            Protocols = ["Tls12", "TLS1.3"],
            AllowedThumbprints = [new string('a', 40)],
            CertificateRotationCheckIntervalSeconds = 1,
            AlertCooldownSeconds = 0,
        };

        var errors = TlsOptionsValidator.Validate(options);

        Assert.Empty(errors);
    }
}

public sealed class TlsProtocolParserTests
{
    [Theory]
    [InlineData("Tls12", SslProtocols.Tls12)]
    [InlineData("tls1.2", SslProtocols.Tls12)]
    [InlineData("Tls13", SslProtocols.Tls13)]
    [InlineData("TLS1.3", SslProtocols.Tls13)]
    public void TryParse_AllowedTokens_ReturnsProtocol(string token, SslProtocols expected)
    {
        var success = TlsProtocolParser.TryParse(token, out var protocol);

        Assert.True(success);
        Assert.Equal(expected, protocol);
        Assert.True(TlsProtocolParser.IsAllowed(token));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Tls11")]
    [InlineData("Ssl3")]
    public void TryParse_DisallowedTokens_ReturnsFalse(string? token)
    {
        var success = TlsProtocolParser.TryParse(token, out var protocol);

        Assert.False(success);
        Assert.Equal(SslProtocols.None, protocol);
        Assert.False(TlsProtocolParser.IsAllowed(token));
    }

    [Fact]
    public void Combine_NullOrMixedValues_ReturnsOnlyAllowedProtocols()
    {
        Assert.Equal(SslProtocols.None, TlsProtocolParser.Combine(null));
        Assert.Equal(
            SslProtocols.Tls12 | SslProtocols.Tls13,
            TlsProtocolParser.Combine(["Tls12", "Tls11", "TLS1.3", ""]));
    }
}

public sealed class TlsThumbprintTests
{
    [Fact]
    public void Normalize_NullOrFormattedValue_ReturnsUpperHex()
    {
        Assert.Equal(string.Empty, TlsThumbprint.Normalize(null));
        Assert.Equal("AB12CD", TlsThumbprint.Normalize(" ab:12-cd "));
    }

    [Theory]
    [InlineData("0123456789ABCDEF0123456789ABCDEF01234567", true)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789ABCDEF", false)]
    [InlineData("GG3456789ABCDEF0123456789ABCDEF01234567", false)]
    [InlineData(null, false)]
    public void IsValid_ValidatesLengthAndHex(string? value, bool expected)
    {
        Assert.Equal(expected, TlsThumbprint.IsValid(value));
    }
}

public sealed class CertificateNameMatcherTests
{
    [Fact]
    public void Matches_InvalidArguments_ReturnsFalse()
    {
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            Assert.False(CertificateNameMatcher.Matches(null!, "localhost"));
            Assert.False(CertificateNameMatcher.Matches(certificate, null));
            Assert.False(CertificateNameMatcher.Matches(certificate, "   "));
        }
    }

    [Fact]
    public void Matches_SanDnsExactAndWildcardSingleLabel_ReturnsTrue()
    {
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            Assert.True(CertificateNameMatcher.Matches(certificate, "localhost"));
            Assert.True(CertificateNameMatcher.Matches(certificate, "localhost."));
            Assert.True(CertificateNameMatcher.Matches(certificate, "node.example.test"));
            Assert.False(CertificateNameMatcher.Matches(certificate, "a.b.example.test"));
            Assert.False(CertificateNameMatcher.Matches(certificate, "example.test"));
            Assert.False(CertificateNameMatcher.Matches(certificate, "other.test"));
        }
    }

    [Fact]
    public void Matches_SanIpAddress_OnlyMatchesExactIp()
    {
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using (root)
        {
            Assert.True(CertificateNameMatcher.Matches(certificate, "127.0.0.1"));
            Assert.False(CertificateNameMatcher.Matches(certificate, "127.0.0.2"));
        }
    }

    [Fact]
    public void Matches_WithoutSan_UsesCommonNameForDnsAndRejectsIp()
    {
        using var root = TlsTestCertificates.CreateRoot();
        using var certificate = TlsTestCertificates.CreateLeaf(root);

        Assert.True(CertificateNameMatcher.Matches(certificate, "localhost"));
        Assert.False(CertificateNameMatcher.Matches(certificate, "127.0.0.1"));
        Assert.False(CertificateNameMatcher.Matches(certificate, "remote.test"));
    }

    [Fact]
    public void Matches_WildcardEdgeCases_ReturnExpected()
    {
        using var root = TlsTestCertificates.CreateRoot();
        using var certificate = TlsTestCertificates.CreateLeaf(
            root,
            request =>
            {
                var builder = new SubjectAlternativeNameBuilder();
                builder.AddDnsName("*.example.test");
                request.CertificateExtensions.Add(builder.Build());
            });

        Assert.False(CertificateNameMatcher.Matches(certificate, ".example.test"));
        Assert.False(CertificateNameMatcher.Matches(certificate, "example.test"));
        Assert.True(CertificateNameMatcher.Matches(certificate, "a.example.test"));
    }

    [Fact]
    public void Matches_SanWithEmptyDnsEntry_StillMatchesOtherEntry()
    {
        using var root = TlsTestCertificates.CreateRoot();
        using var certificate = TlsTestCertificates.CreateLeaf(
            root,
            request =>
            {
                var builder = new SubjectAlternativeNameBuilder();
                builder.AddDnsName(" ");
                builder.AddDnsName("valid.test");
                request.CertificateExtensions.Add(builder.Build());
            });

        Assert.True(CertificateNameMatcher.Matches(certificate, "valid.test"));
    }
}
