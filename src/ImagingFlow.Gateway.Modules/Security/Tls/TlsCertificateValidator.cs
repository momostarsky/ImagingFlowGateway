using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Security.Tls;

/// <summary>
/// 对 TLS 对端证书执行时间、名称、信任链与受控白名单校验。
/// </summary>
public sealed class TlsCertificateValidator : ITlsCertificateValidator
{
    private readonly ITlsCertificateProvider _provider;
    private readonly ITlsEventReporter _reporter;
    private readonly TimeProvider _timeProvider;

    public TlsCertificateValidator(
        ITlsCertificateProvider provider,
        ITlsEventReporter reporter,
        TimeProvider? timeProvider = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _reporter = reporter ?? throw new ArgumentNullException(nameof(reporter));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public TlsValidationResult Validate(TlsValidationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var material = _provider.GetCurrentMaterial();
        if (material is null)
        {
            return TlsValidationResult.Failed(
                TlsFailureCodes.NotConfigured,
                "TLS certificate provider is not configured.");
        }

        if (request.Certificate is null)
        {
            return Reject(
                request,
                TlsFailureCodes.CertificateMissingFromPeer,
                "Peer did not present a certificate.");
        }

        var certificate = request.Certificate;
        var whitelisted = IsWhitelisted(certificate, material.AllowedThumbprints);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (now < certificate.NotBefore.ToUniversalTime())
        {
            return Reject(
                request,
                TlsFailureCodes.CertificateNotYetValid,
                "Peer certificate is not yet valid.");
        }

        if (now > certificate.NotAfter.ToUniversalTime())
        {
            return Reject(
                request,
                TlsFailureCodes.CertificateExpired,
                "Peer certificate has expired.");
        }

        if (whitelisted)
        {
            _reporter.ReportWhitelistMatchedAsync(request.PeerRole, request.TargetName)
                .GetAwaiter()
                .GetResult();
            return TlsValidationResult.Valid(whitelisted: true);
        }

        if (request.PeerRole == TlsPeerRole.Server)
        {
            if (string.IsNullOrWhiteSpace(request.TargetName))
            {
                return Reject(
                    request,
                    TlsFailureCodes.TargetHostMissing,
                    "TLS target host is missing.");
            }

            if (!CertificateNameMatcher.Matches(certificate, request.TargetName))
            {
                return Reject(
                    request,
                    TlsFailureCodes.NameMismatch,
                    "Peer certificate name does not match the target host.");
            }
        }

        return ValidateChain(certificate, material, now, request);
    }

    private TlsValidationResult ValidateChain(
        X509Certificate2 certificate,
        TlsServerMaterial material,
        DateTime now,
        TlsValidationRequest request)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = material.RevocationMode;
        chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        chain.ChainPolicy.VerificationTime = now;
        if (material.TrustedRoots.Count > 0)
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.AddRange(material.TrustedRoots);
        }

        if (chain.Build(certificate))
        {
            return TlsValidationResult.Valid();
        }

        var revoked = chain.ChainStatus.Any(
            status => status.Status.HasFlag(X509ChainStatusFlags.Revoked));
        return revoked
            ? Reject(request, TlsFailureCodes.Revoked, "Peer certificate has been revoked.")
            : Reject(request, TlsFailureCodes.Untrusted, "Peer certificate is not trusted.");
    }

    private TlsValidationResult Reject(TlsValidationRequest request, string failureCode, string failureMessage)
    {
        _reporter.ReportCertificateRejectedAsync(
                request.PeerRole,
                request.TargetName,
                failureCode,
                failureMessage)
            .GetAwaiter()
            .GetResult();
        return TlsValidationResult.Failed(failureCode, failureMessage);
    }

    private static bool IsWhitelisted(X509Certificate2 certificate, IReadOnlySet<string> allowedThumbprints)
    {
        if (allowedThumbprints.Count == 0)
        {
            return false;
        }

        var sha1 = TlsThumbprint.Normalize(certificate.Thumbprint);
        var sha256 = Convert.ToHexString(SHA256.HashData(certificate.RawData));
        return allowedThumbprints.Contains(sha1) || allowedThumbprints.Contains(sha256);
    }
}
