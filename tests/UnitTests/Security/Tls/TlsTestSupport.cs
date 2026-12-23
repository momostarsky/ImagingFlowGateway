using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.UnitTests.Security.Tls;

internal static class TlsTestCertificates
{
    public const string Password = "tls-test-password";

    public static X509Certificate2 CreateRoot(
        DateTimeOffset? notBefore = null,
        DateTimeOffset? notAfter = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=ImagingFlow Test Root",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var generated = request.CreateSelfSigned(
            notBefore ?? DateTimeOffset.UtcNow.AddDays(-2),
            notAfter ?? DateTimeOffset.UtcNow.AddDays(60));
        return ReloadWithPrivateKey(generated);
    }

    public static X509Certificate2 CreateLeaf(
        X509Certificate2 issuer,
        Action<CertificateRequest>? configure = null,
        DateTimeOffset? notBefore = null,
        DateTimeOffset? notAfter = null)
    {
        ArgumentNullException.ThrowIfNull(issuer);
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=localhost",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                true));
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(
                new OidCollection
                {
                    new("1.3.6.1.5.5.7.3.1"),
                    new("1.3.6.1.5.5.7.3.2"),
                },
                false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        configure?.Invoke(request);

        var serial = new byte[16];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7F;
        serial[0] |= 0x01;
        using var publicOnly = request.Create(
            issuer,
            notBefore ?? DateTimeOffset.UtcNow.AddDays(-1),
            notAfter ?? DateTimeOffset.UtcNow.AddDays(30),
            serial);
        return ReloadWithPrivateKey(publicOnly.CopyWithPrivateKey(key));
    }

    public static X509Certificate2 CreateServerCertificate(
        out X509Certificate2 root,
        Action<CertificateRequest>? configure = null)
    {
        root = CreateRoot();
        return CreateLeaf(
            root,
            request =>
            {
                AddDefaultSan(request);
                configure?.Invoke(request);
            });
    }

    public static void AddDefaultSan(CertificateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var builder = new SubjectAlternativeNameBuilder();
        builder.AddDnsName("localhost");
        builder.AddDnsName("*.example.test");
        builder.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(builder.Build());
    }

    public static X509Certificate2 ReloadWithPrivateKey(X509Certificate2 certificate)
    {
        var bytes = certificate.Export(X509ContentType.Pkcs12, Password);
        return X509CertificateLoader.LoadPkcs12(bytes, Password, X509KeyStorageFlags.EphemeralKeySet);
    }

    public static void WritePfx(X509Certificate2 certificate, string path, string? password = Password)
        => File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12, password));

    public static void WritePemWithPrivateKey(X509Certificate2 certificate, string path)
    {
        using var key = certificate.GetRSAPrivateKey()
            ?? throw new InvalidOperationException("Certificate has no RSA private key.");
        var content = $"{certificate.ExportCertificatePem()}\n{key.ExportPkcs8PrivateKeyPem()}\n";
        File.WriteAllText(path, content);
    }

    public static void WriteCertificatePem(X509Certificate2 certificate, string path)
        => File.WriteAllText(path, certificate.ExportCertificatePem());

    public static void WriteCertificateDer(X509Certificate2 certificate, string path)
        => File.WriteAllBytes(path, certificate.Export(X509ContentType.Cert));

    public static X509Certificate2 CloneMaterial(TlsServerMaterial material)
        => ReloadWithPrivateKey(material.Certificate);

    public static TlsServerMaterial CreateMaterial(
        X509Certificate2 certificate,
        X509Certificate2[]? trustedRoots = null,
        bool requireClientCertificate = false,
        SslProtocols protocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        X509RevocationMode revocationMode = X509RevocationMode.NoCheck,
        IEnumerable<string>? allowedThumbprints = null)
        => new(
            certificate,
            trustedRoots is null ? new X509Certificate2Collection() : [.. trustedRoots],
            requireClientCertificate,
            protocols,
            revocationMode,
            new HashSet<string>(allowedThumbprints ?? [], StringComparer.OrdinalIgnoreCase));
}

internal sealed class UnitTestTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    public UnitTestTimeProvider(DateTimeOffset now)
    {
        _now = now;
    }

    public void Advance(TimeSpan delta)
    {
        _now = _now.Add(delta);
    }

    public void Set(DateTimeOffset now)
    {
        _now = now;
    }

    public override DateTimeOffset GetUtcNow() => _now;
}

internal sealed class StaticTlsCertificateProvider : ITlsCertificateProvider
{
    private TlsServerMaterial? _material;

    public StaticTlsCertificateProvider(TlsServerMaterial? material, bool isEnabled = true)
    {
        _material = material;
        IsEnabled = isEnabled;
    }

    public bool IsEnabled { get; }

    public void SetMaterial(TlsServerMaterial? material)
    {
        _material = material;
    }

    public TlsServerMaterial? GetCurrentMaterial() => _material;
}

internal sealed class RecordingTlsEventReporter : ITlsEventReporter
{
    public List<(string Stage, string? RemoteAddress, string FailureCode, string FailureMessage)> HandshakeFailures { get; } = [];

    public List<(TlsPeerRole PeerRole, string? RemoteAddress, string FailureCode, string FailureMessage)> CertificateRejections { get; } = [];

    public List<(TlsPeerRole PeerRole, string? RemoteAddress)> WhitelistMatches { get; } = [];

    public List<(string Subject, DateTimeOffset NotAfter)> RotationSuccesses { get; } = [];

    public List<(string FailureCode, string FailureMessage)> RotationFailures { get; } = [];

    public Task ReportHandshakeFailureAsync(
        string stage,
        string? remoteAddress,
        string failureCode,
        string failureMessage,
        CancellationToken cancellationToken = default)
    {
        HandshakeFailures.Add((stage, remoteAddress, failureCode, failureMessage));
        return Task.CompletedTask;
    }

    public Task ReportCertificateRejectedAsync(
        TlsPeerRole peerRole,
        string? remoteAddress,
        string failureCode,
        string failureMessage,
        CancellationToken cancellationToken = default)
    {
        CertificateRejections.Add((peerRole, remoteAddress, failureCode, failureMessage));
        return Task.CompletedTask;
    }

    public Task ReportWhitelistMatchedAsync(
        TlsPeerRole peerRole,
        string? remoteAddress,
        CancellationToken cancellationToken = default)
    {
        WhitelistMatches.Add((peerRole, remoteAddress));
        return Task.CompletedTask;
    }

    public Task ReportRotationSucceededAsync(
        string subject,
        DateTimeOffset notAfter,
        CancellationToken cancellationToken = default)
    {
        RotationSuccesses.Add((subject, notAfter));
        return Task.CompletedTask;
    }

    public Task ReportRotationFailedAsync(
        string failureCode,
        string failureMessage,
        CancellationToken cancellationToken = default)
    {
        RotationFailures.Add((failureCode, failureMessage));
        return Task.CompletedTask;
    }
}

internal sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"ifgw-tls-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // 测试清理失败不影响断言结果。
        }
    }
}
