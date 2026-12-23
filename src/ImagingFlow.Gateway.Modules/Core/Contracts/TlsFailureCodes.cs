namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>
/// TLS 校验与轮换使用的稳定错误码。
/// </summary>
public static class TlsFailureCodes
{
    public const string CertificateMissing = "TLS_CERTIFICATE_MISSING";
    public const string CertificateLoadFailed = "TLS_CERTIFICATE_LOAD_FAILED";
    public const string PrivateKeyMissing = "TLS_CERTIFICATE_PRIVATE_KEY_MISSING";
    public const string KeyMismatch = "TLS_CERTIFICATE_KEY_MISMATCH";
    public const string CertificateNotYetValid = "TLS_CERTIFICATE_NOT_YET_VALID";
    public const string CertificateExpired = "TLS_CERTIFICATE_EXPIRED";
    public const string HandshakeProbeFailed = "TLS_HANDSHAKE_PROBE_FAILED";
    public const string HandshakeFailed = "TLS_HANDSHAKE_FAILED";
    public const string TrustedCaLoadFailed = "TLS_TRUSTED_CA_LOAD_FAILED";
    public const string CertificateFileUnavailable = "TLS_CERTIFICATE_FILE_UNAVAILABLE";
    public const string NotConfigured = "TLS_NOT_CONFIGURED";
    public const string CertificateMissingFromPeer = "TLS_CERTIFICATE_MISSING";
    public const string Untrusted = "TLS_CERTIFICATE_UNTRUSTED";
    public const string Revoked = "TLS_CERTIFICATE_REVOKED";
    public const string NameMismatch = "TLS_CERTIFICATE_NAME_MISMATCH";
    public const string TargetHostMissing = "TLS_TARGET_HOST_MISSING";
}
