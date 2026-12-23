using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

internal sealed class TlsIntegrationCertificates : IDisposable
{
    private const string RootCommonName = "CN=ImagingFlow Integration Root CA";
    private const string BadRootCommonName = "CN=ImagingFlow Untrusted Root CA";

    private readonly List<X509Certificate2> _certificates = [];

    private TlsIntegrationCertificates(string rootDirectory)
    {
        RootDirectory = rootDirectory;
        Root = CreateRoot(RootCommonName);
        BadRoot = CreateRoot(BadRootCommonName);
        Server = CreateLeaf(Root, "CN=localhost", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        ServerNext = CreateLeaf(Root, "CN=localhost", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(60));
        DestinationServer = CreateLeaf(
            Root,
            "CN=127.0.0.1",
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(30),
            san: builder => builder.AddIpAddress(IPAddress.Loopback));
        Client = CreateLeaf(Root, "CN=storescu-client", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        UntrustedClient = CreateLeaf(
            BadRoot,
            "CN=untrusted-client",
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(30));
        ExpiredClient = CreateLeaf(
            Root,
            "CN=expired-client",
            Root.NotBefore.AddMinutes(1),
            DateTimeOffset.UtcNow.AddHours(-1));

        CaCertPath = Path.Combine(rootDirectory, "ca.crt");
        BadCaCertPath = Path.Combine(rootDirectory, "bad-ca.crt");
        ServerPfxPath = Path.Combine(rootDirectory, "server.pfx");
        ServerNextPfxPath = Path.Combine(rootDirectory, "server-next.pfx");
        ExpiredServerPfxPath = Path.Combine(rootDirectory, "server-expired.pfx");
        ClientKeyPath = Path.Combine(rootDirectory, "client.key");
        ClientCertPath = Path.Combine(rootDirectory, "client.crt");
        UntrustedClientKeyPath = Path.Combine(rootDirectory, "untrusted-client.key");
        UntrustedClientCertPath = Path.Combine(rootDirectory, "untrusted-client.crt");
        ExpiredClientKeyPath = Path.Combine(rootDirectory, "expired-client.key");
        ExpiredClientCertPath = Path.Combine(rootDirectory, "expired-client.crt");
        DestinationKeyPath = Path.Combine(rootDirectory, "destination.key");
        DestinationCertPath = Path.Combine(rootDirectory, "destination.crt");
        DcmtkSeedPath = Path.Combine(rootDirectory, "dcmtk-seed.bin");

        File.WriteAllText(CaCertPath, Root.ExportCertificatePem());
        File.WriteAllText(BadCaCertPath, BadRoot.ExportCertificatePem());
        File.WriteAllBytes(ServerPfxPath, Server.Export(X509ContentType.Pfx, PfxPassword));
        File.WriteAllBytes(ServerNextPfxPath, ServerNext.Export(X509ContentType.Pfx, PfxPassword));
        File.WriteAllBytes(ExpiredServerPfxPath, CreateLeaf(
            Root,
            "CN=localhost",
            Root.NotBefore.AddMinutes(1),
            DateTimeOffset.UtcNow.AddHours(-1)).Export(X509ContentType.Pfx, PfxPassword));
        WritePem(Client, ClientKeyPath, ClientCertPath);
        WritePem(UntrustedClient, UntrustedClientKeyPath, UntrustedClientCertPath);
        WritePem(ExpiredClient, ExpiredClientKeyPath, ExpiredClientCertPath);
        WritePem(DestinationServer, DestinationKeyPath, DestinationCertPath);
        File.WriteAllBytes(DcmtkSeedPath, RandomNumberGenerator.GetBytes(512));
    }

    public const string PfxPassword = "integration-password";

    public string RootDirectory { get; }

    public X509Certificate2 Root { get; }

    public X509Certificate2 BadRoot { get; }

    public X509Certificate2 Server { get; }

    public X509Certificate2 ServerNext { get; }

    public X509Certificate2 DestinationServer { get; }

    public X509Certificate2 Client { get; }

    public X509Certificate2 UntrustedClient { get; }

    public X509Certificate2 ExpiredClient { get; }

    public string CaCertPath { get; }

    public string BadCaCertPath { get; }

    public string ServerPfxPath { get; }

    public string ServerNextPfxPath { get; }

    public string ExpiredServerPfxPath { get; }

    public string ClientKeyPath { get; }

    public string ClientCertPath { get; }

    public string UntrustedClientKeyPath { get; }

    public string UntrustedClientCertPath { get; }

    public string ExpiredClientKeyPath { get; }

    public string ExpiredClientCertPath { get; }

    public string DestinationKeyPath { get; }

    public string DestinationCertPath { get; }

    public string DcmtkSeedPath { get; }

    public static TlsIntegrationCertificates Create(string rootDirectory)
    {
        Directory.CreateDirectory(rootDirectory);
        return new TlsIntegrationCertificates(rootDirectory);
    }

    public void Dispose()
    {
        foreach (var certificate in _certificates)
        {
            certificate.Dispose();
        }
    }

    private X509Certificate2 CreateRoot(string subject)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            subject,
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature,
                true));
        request.CertificateExtensions.Add(
            new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-2),
            DateTimeOffset.UtcNow.AddDays(365));
        _certificates.Add(certificate);
        return certificate;
    }

    private X509Certificate2 CreateLeaf(
        X509Certificate2 issuer,
        string subject,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter,
        Action<SubjectAlternativeNameBuilder>? san = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            subject,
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
        var alternativeNames = new SubjectAlternativeNameBuilder();
        if (san is null)
        {
            alternativeNames.AddDnsName("localhost");
            alternativeNames.AddIpAddress(IPAddress.Loopback);
        }
        else
        {
            san(alternativeNames);
        }

        request.CertificateExtensions.Add(alternativeNames.Build());
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        if (serial[0] == 0)
        {
            serial[0] = 1;
        }

        using var publicOnly = request.Create(issuer, notBefore, notAfter, serial);
        var certificate = publicOnly.CopyWithPrivateKey(key);
        _certificates.Add(certificate);
        return certificate;
    }

    private static void WritePem(X509Certificate2 certificate, string keyPath, string certificatePath)
    {
        var privateKey = certificate.GetRSAPrivateKey();
        if (privateKey is null)
        {
            throw new InvalidOperationException("Test certificate does not contain an RSA private key.");
        }

        File.WriteAllText(keyPath, privateKey.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(certificatePath, certificate.ExportCertificatePem());
    }
}
