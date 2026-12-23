using System.IO;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using FellowOakDicom.Network.Tls;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// 基于当前 TLS 材料快照的入站 TLS 升级器，使用严格证书校验与可选 mTLS。
/// </summary>
public sealed class DicomTlsAcceptor : ITlsAcceptor
{
    private readonly ITlsCertificateProvider _provider;
    private readonly ITlsCertificateValidator _validator;
    private readonly ITlsEventReporter _reporter;

    public DicomTlsAcceptor(
        ITlsCertificateProvider provider,
        ITlsCertificateValidator validator,
        ITlsEventReporter reporter)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _reporter = reporter ?? throw new ArgumentNullException(nameof(reporter));
    }

    public Stream AcceptTls(Stream encryptedStream, string remoteAddress, int localPort)
    {
        ArgumentNullException.ThrowIfNull(encryptedStream);

        var material = _provider.GetCurrentMaterial();
        if (material is null)
        {
            ReportHandshakeFailure(
                "accept",
                remoteAddress,
                TlsFailureCodes.NotConfigured,
                "TLS certificate material is not available.");
            throw new AuthenticationException("TLS is not configured.");
        }

        var ssl = new SslStream(
            encryptedStream,
            leaveInnerStreamOpen: false,
            (_, certificate, _, _) => ValidateClientCertificate(material, remoteAddress, certificate));
        try
        {
            ssl.AuthenticateAsServer(
                new SslServerAuthenticationOptions
                {
                    ServerCertificate = material.Certificate,
                    ClientCertificateRequired = material.RequireClientCertificate,
                    EnabledSslProtocols = material.EnabledProtocols,
                    CertificateRevocationCheckMode = material.RevocationMode,
                });
            return ssl;
        }
        catch (Exception exception)
        {
            ssl.Dispose();
            ReportHandshakeFailure(
                "accept",
                remoteAddress,
                TlsFailureCodes.HandshakeFailed,
                exception.Message);
            throw;
        }
    }

    private bool ValidateClientCertificate(
        TlsServerMaterial material,
        string remoteAddress,
        X509Certificate? certificate)
    {
        if (certificate is null)
        {
            if (!material.RequireClientCertificate)
            {
                return true;
            }

            var missing = _validator.Validate(
                new TlsValidationRequest(null, null, TlsPeerRole.Client));
            return missing.Success;
        }

        var validation = _validator.Validate(
            new TlsValidationRequest(certificate as X509Certificate2, null, TlsPeerRole.Client));
        return validation.Success;
    }

    private void ReportHandshakeFailure(
        string stage,
        string remoteAddress,
        string failureCode,
        string failureMessage)
    {
        try
        {
            _reporter.ReportHandshakeFailureAsync(
                    stage,
                    remoteAddress,
                    failureCode,
                    failureMessage,
                    CancellationToken.None)
                .ConfigureAwait(false)
                .GetAwaiter()
                .GetResult();
        }
        catch (Exception)
        {
            // 上报失败不得掩盖握手失败。
        }
    }
}
