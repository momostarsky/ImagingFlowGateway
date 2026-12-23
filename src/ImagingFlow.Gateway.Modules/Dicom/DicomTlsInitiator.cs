using System.IO;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using FellowOakDicom.Network.Tls;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// 基于当前 TLS 材料快照的出站 TLS 升级器，严格校验远端证书链、有效期与主机名。
/// </summary>
public sealed class DicomTlsInitiator : ITlsInitiator
{
    private readonly ITlsCertificateProvider _provider;
    private readonly ITlsCertificateValidator _validator;
    private readonly ITlsEventReporter _reporter;

    public DicomTlsInitiator(
        ITlsCertificateProvider provider,
        ITlsCertificateValidator validator,
        ITlsEventReporter reporter)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _reporter = reporter ?? throw new ArgumentNullException(nameof(reporter));
    }

    public Stream InitiateTls(Stream plainStream, string remoteAddress, int remotePort)
    {
        ArgumentNullException.ThrowIfNull(plainStream);

        var material = _provider.GetCurrentMaterial();
        if (material is null)
        {
            ReportHandshakeFailure(
                "initiate",
                remoteAddress,
                TlsFailureCodes.NotConfigured,
                "TLS certificate material is not available.");
            throw new AuthenticationException("TLS is not configured.");
        }

        var ssl = new SslStream(
            plainStream,
            leaveInnerStreamOpen: false,
            (_, certificate, _, _) => ValidateServerCertificate(material, remoteAddress, certificate));
        try
        {
            ssl.AuthenticateAsClient(
                new SslClientAuthenticationOptions
                {
                    TargetHost = remoteAddress,
                    EnabledSslProtocols = material.EnabledProtocols,
                    CertificateRevocationCheckMode = material.RevocationMode,
                });
            return ssl;
        }
        catch (Exception exception)
        {
            ssl.Dispose();
            ReportHandshakeFailure(
                "initiate",
                remoteAddress,
                TlsFailureCodes.HandshakeFailed,
                exception.Message);
            throw;
        }
    }

    private bool ValidateServerCertificate(
        TlsServerMaterial material,
        string remoteAddress,
        X509Certificate? certificate)
    {
        if (certificate is null)
        {
            var missing = _validator.Validate(
                new TlsValidationRequest(null, remoteAddress, TlsPeerRole.Server));
            return missing.Success;
        }

        var validation = _validator.Validate(
            new TlsValidationRequest(certificate as X509Certificate2, remoteAddress, TlsPeerRole.Server));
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
