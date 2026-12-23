using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Security.Tls;

/// <summary>
/// 证书加载结果，失败时仅包含错误码与安全摘要。
/// </summary>
public sealed record TlsCertificateLoadResult(
    bool Success,
    X509Certificate2? Certificate,
    X509Certificate2Collection? TrustedRoots,
    string? FailureCode,
    string? FailureMessage)
{
    public static TlsCertificateLoadResult Loaded(
        X509Certificate2 certificate,
        X509Certificate2Collection trustedRoots)
        => new(true, certificate, trustedRoots, null, null);

    public static TlsCertificateLoadResult Failed(string failureCode, string failureMessage)
        => new(false, null, null, failureCode, failureMessage);
}

/// <summary>
/// 加载并预校验 TLS 服务端 PFX 证书与受信 CA，切换前通过本地回环 TLS 握手确认可用性。
/// </summary>
public sealed class TlsCertificateLoader
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _timeProvider;
    private readonly Func<X509Certificate2, SslProtocols, bool> _handshakeProbe;

    public TlsCertificateLoader(
        TimeProvider? timeProvider = null,
        Func<X509Certificate2, SslProtocols, bool>? handshakeProbe = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _handshakeProbe = handshakeProbe ?? LoopbackHandshakeProbe;
    }

    public DateTimeOffset UtcNow => _timeProvider.GetUtcNow();

    public TlsCertificateLoadResult Load(TlsOptions options, SslProtocols protocols)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.CertificatePath) || !File.Exists(options.CertificatePath))
        {
            return TlsCertificateLoadResult.Failed(
                TlsFailureCodes.CertificateMissing,
                "TLS certificate file is missing.");
        }

        var certificate = LoadCertificate(options.CertificatePath, options.CertificatePassword);
        if (certificate is null)
        {
            return TlsCertificateLoadResult.Failed(
                TlsFailureCodes.CertificateLoadFailed,
                "TLS certificate could not be loaded.");
        }

        var validationFailure = ValidateCertificate(certificate, protocols);
        if (validationFailure is not null)
        {
            certificate.Dispose();
            return validationFailure;
        }

        var trustedRoots = LoadTrustedRoots(options.TrustedCaPath);
        if (trustedRoots is null)
        {
            certificate.Dispose();
            return TlsCertificateLoadResult.Failed(
                TlsFailureCodes.TrustedCaLoadFailed,
                "Trusted CA certificate could not be loaded.");
        }

        return TlsCertificateLoadResult.Loaded(certificate, trustedRoots);
    }

    private TlsCertificateLoadResult? ValidateCertificate(X509Certificate2 certificate, SslProtocols protocols)
    {
        if (!certificate.HasPrivateKey)
        {
            return TlsCertificateLoadResult.Failed(
                TlsFailureCodes.PrivateKeyMissing,
                "TLS certificate does not contain a private key.");
        }

        if (!PrivateKeyMatchesCertificate(certificate))
        {
            return TlsCertificateLoadResult.Failed(
                TlsFailureCodes.KeyMismatch,
                "TLS certificate private key does not match its public key.");
        }

        var now = UtcNow.UtcDateTime;
        if (now < certificate.NotBefore.ToUniversalTime())
        {
            return TlsCertificateLoadResult.Failed(
                TlsFailureCodes.CertificateNotYetValid,
                "TLS certificate is not yet valid.");
        }

        if (now > certificate.NotAfter.ToUniversalTime())
        {
            return TlsCertificateLoadResult.Failed(
                TlsFailureCodes.CertificateExpired,
                "TLS certificate has expired.");
        }

        if (!_handshakeProbe(certificate, protocols))
        {
            return TlsCertificateLoadResult.Failed(
                TlsFailureCodes.HandshakeProbeFailed,
                "TLS certificate could not establish a test TLS handshake.");
        }

        return null;
    }

    private static X509Certificate2? LoadCertificate(string path, string? password)
    {
        try
        {
            var content = File.ReadAllText(path);
            if (content.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
            {
                return X509Certificate2.CreateFromPem(content, content);
            }

            return X509CertificateLoader.LoadPkcs12FromFile(
                path,
                password,
                X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (Exception exception) when (IsLoadException(exception))
        {
            return null;
        }
    }

    private static X509Certificate2Collection? LoadTrustedRoots(string? path)
    {
        var roots = new X509Certificate2Collection();
        if (string.IsNullOrWhiteSpace(path))
        {
            return roots;
        }

        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var content = File.ReadAllText(path);
            if (content.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
            {
                roots.ImportFromPem(content);
            }
            else
            {
                roots.Add(X509CertificateLoader.LoadCertificateFromFile(path));
            }

            return roots;
        }
        catch (Exception exception) when (IsLoadException(exception))
        {
            return null;
        }
    }

    private static bool IsLoadException(Exception exception)
        => exception is CryptographicException
            or IOException
            or UnauthorizedAccessException
            or ArgumentException;

    private static bool PrivateKeyMatchesCertificate(X509Certificate2 certificate)
    {
        using var publicKey = GetPublicKey(certificate);
        using var privateKey = GetPrivateKey(certificate);
        if (publicKey is null || privateKey is null)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            publicKey.ExportSubjectPublicKeyInfo(),
            privateKey.ExportSubjectPublicKeyInfo());
    }

    private static AsymmetricAlgorithm? GetPublicKey(X509Certificate2 certificate)
        => (AsymmetricAlgorithm?)certificate.GetRSAPublicKey() ?? certificate.GetECDsaPublicKey();

    private static AsymmetricAlgorithm? GetPrivateKey(X509Certificate2 certificate)
        => (AsymmetricAlgorithm?)certificate.GetRSAPrivateKey() ?? certificate.GetECDsaPrivateKey();

    private static bool LoopbackHandshakeProbe(X509Certificate2 certificate, SslProtocols protocols)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var timeout = new CancellationTokenSource(ProbeTimeout);

            var serverTask = Task.Run(
                async () =>
                {
                    using var tcp = await listener.AcceptTcpClientAsync(timeout.Token).ConfigureAwait(false);
                    using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
                    await ssl.AuthenticateAsServerAsync(
                        new SslServerAuthenticationOptions
                        {
                            ServerCertificate = certificate,
                            ClientCertificateRequired = false,
                            EnabledSslProtocols = protocols,
                        },
                        timeout.Token).ConfigureAwait(false);
                },
                timeout.Token);

            using var client = new TcpClient();
            client.ConnectAsync(IPAddress.Loopback, port, timeout.Token).AsTask().GetAwaiter().GetResult();
            var expectedHash = certificate.GetCertHash(HashAlgorithmName.SHA256);
            using var clientSsl = new SslStream(
                client.GetStream(),
                leaveInnerStreamOpen: false,
                (_, remoteCertificate, _, _) => remoteCertificate is not null
                    && CryptographicOperations.FixedTimeEquals(
                        remoteCertificate.GetCertHash(HashAlgorithmName.SHA256),
                        expectedHash));
            clientSsl.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = "localhost",
                    EnabledSslProtocols = protocols,
                },
                timeout.Token).GetAwaiter().GetResult();
            serverTask.GetAwaiter().GetResult();
            return true;
        }
        catch (Exception exception) when (exception is AuthenticationException
            or IOException
            or SocketException
            or OperationCanceledException)
        {
            return false;
        }
    }
}
