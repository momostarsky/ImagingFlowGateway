using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>
/// 对端证书在校验链路中承担的角色。
/// </summary>
public enum TlsPeerRole
{
    Server,
    Client,
}

/// <summary>
/// TLS 对端证书校验请求。
/// </summary>
public sealed record TlsValidationRequest(
    X509Certificate2? Certificate,
    string? TargetName,
    TlsPeerRole PeerRole);

/// <summary>
/// TLS 对端证书校验结果。
/// </summary>
public sealed record TlsValidationResult(
    bool Success,
    bool Whitelisted,
    string? FailureCode,
    string? FailureMessage)
{
    public static TlsValidationResult Valid(bool whitelisted = false)
        => new(true, whitelisted, null, null);

    public static TlsValidationResult Failed(string failureCode, string failureMessage)
        => new(false, false, failureCode, failureMessage);
}

/// <summary>
/// 当前生效的 TLS 服务端材料与校验参数，供 fo-dicom 适配层使用。
/// </summary>
public sealed record TlsServerMaterial(
    X509Certificate2 Certificate,
    X509Certificate2Collection TrustedRoots,
    bool RequireClientCertificate,
    SslProtocols EnabledProtocols,
    X509RevocationMode RevocationMode,
    IReadOnlySet<string> AllowedThumbprints);

/// <summary>
/// 提供当前已校验的 TLS 证书材料。
/// </summary>
public interface ITlsCertificateProvider
{
    bool IsEnabled { get; }

    TlsServerMaterial? GetCurrentMaterial();
}

/// <summary>
/// 对 TLS 对端证书执行时间、信任链、名称与受控白名单校验。
/// </summary>
public interface ITlsCertificateValidator
{
    TlsValidationResult Validate(TlsValidationRequest request);
}

/// <summary>
/// TLS 握手、证书拒绝、白名单命中与证书轮换事件的上报入口。
/// </summary>
public interface ITlsEventReporter
{
    Task ReportHandshakeFailureAsync(
        string stage,
        string? remoteAddress,
        string failureCode,
        string failureMessage,
        CancellationToken cancellationToken = default);

    Task ReportCertificateRejectedAsync(
        TlsPeerRole peerRole,
        string? remoteAddress,
        string failureCode,
        string failureMessage,
        CancellationToken cancellationToken = default);

    Task ReportWhitelistMatchedAsync(
        TlsPeerRole peerRole,
        string? remoteAddress,
        CancellationToken cancellationToken = default);

    Task ReportRotationSucceededAsync(
        string subject,
        DateTimeOffset notAfter,
        CancellationToken cancellationToken = default);

    Task ReportRotationFailedAsync(
        string failureCode,
        string failureMessage,
        CancellationToken cancellationToken = default);
}
