using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Security.Tls;

/// <summary>
/// 证书轮换结果。
/// </summary>
public sealed record TlsRotationResult(
    bool Success,
    bool Changed,
    string? FailureCode,
    string? FailureMessage)
{
    public static TlsRotationResult Rotated()
        => new(true, true, null, null);

    public static TlsRotationResult Unchanged()
        => new(true, false, null, null);

    public static TlsRotationResult Failed(string failureCode, string failureMessage)
        => new(false, false, failureCode, failureMessage);
}

/// <summary>
/// 持有当前 TLS 服务端材料并在新证书预校验通过后原子切换；失败时保留旧证书并产生告警。
/// </summary>
public sealed partial class TlsCertificateProvider : ITlsCertificateProvider, IDisposable
{
    private readonly TlsOptions _options;
    private readonly ITlsEventReporter _reporter;
    private readonly ILogger<TlsCertificateProvider> _logger;
    private readonly TlsCertificateLoader _loader;
    private readonly object _swapGate = new();
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private readonly List<TlsServerMaterial> _retired = [];

    private TlsServerMaterial? _current;
    private string? _loadedFingerprint;
    private bool _disposed;

    public TlsCertificateProvider(
        TlsOptions options,
        ITlsEventReporter reporter,
        ILogger<TlsCertificateProvider> logger,
        TlsCertificateLoader? loader = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _reporter = reporter ?? throw new ArgumentNullException(nameof(reporter));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _loader = loader ?? new TlsCertificateLoader();

        if (!_options.Enabled)
        {
            return;
        }

        var loaded = _loader.Load(_options, Protocols);
        if (!loaded.Success || loaded.Certificate is null || loaded.TrustedRoots is null)
        {
            throw new InvalidOperationException(
                $"Invalid TLS configuration: {loaded.FailureCode}. {loaded.FailureMessage}");
        }

        _current = BuildMaterial(loaded.Certificate, loaded.TrustedRoots);
        _loadedFingerprint = ComputeSourceFingerprint();
    }

    public bool IsEnabled => _options.Enabled;

    private SslProtocols Protocols => TlsProtocolParser.Combine(_options.Protocols);

    public TlsServerMaterial? GetCurrentMaterial() => Volatile.Read(ref _current);

    public async Task<TlsRotationResult> ReloadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_options.Enabled)
        {
            return TlsRotationResult.Failed("TLS_DISABLED", "TLS is disabled.");
        }

        await _reloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string fingerprint;
            try
            {
                fingerprint = ComputeSourceFingerprint();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return await FailAsync(
                    TlsFailureCodes.CertificateFileUnavailable,
                    "TLS certificate files could not be read.",
                    cancellationToken).ConfigureAwait(false);
            }

            if (string.Equals(fingerprint, _loadedFingerprint, StringComparison.Ordinal))
            {
                var current = Volatile.Read(ref _current);
                if (current is not null && IsOutsideValidity(current.Certificate))
                {
                    return await FailAsync(
                        TlsFailureCodes.CertificateExpired,
                        "Active TLS certificate is outside its validity period.",
                        cancellationToken).ConfigureAwait(false);
                }

                return TlsRotationResult.Unchanged();
            }

            var loaded = _loader.Load(_options, Protocols);
            if (!loaded.Success || loaded.Certificate is null || loaded.TrustedRoots is null)
            {
                return await FailAsync(
                    loaded.FailureCode ?? TlsFailureCodes.CertificateLoadFailed,
                    loaded.FailureMessage ?? "TLS certificate validation failed.",
                    cancellationToken).ConfigureAwait(false);
            }

            var material = BuildMaterial(loaded.Certificate, loaded.TrustedRoots);
            lock (_swapGate)
            {
                var previous = _current;
                _current = material;
                if (previous is not null)
                {
                    _retired.Add(previous);
                }

                _loadedFingerprint = fingerprint;
            }

            var subject = material.Certificate.Subject;
            var notAfter = material.Certificate.NotAfter.ToUniversalTime();
            await _reporter.ReportRotationSucceededAsync(
                    subject,
                    notAfter,
                    cancellationToken)
                .ConfigureAwait(false);
            LogRotationApplied(_logger, subject, notAfter);
            return TlsRotationResult.Rotated();
        }
        finally
        {
            _reloadGate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _reloadGate.Dispose();
        lock (_swapGate)
        {
            if (_current is not null)
            {
                ReleaseMaterial(_current);
                _current = null;
            }

            foreach (var retired in _retired)
            {
                ReleaseMaterial(retired);
            }

            _retired.Clear();
        }
    }

    private bool IsOutsideValidity(X509Certificate2 certificate)
    {
        var now = _loader.UtcNow.UtcDateTime;
        return now < certificate.NotBefore.ToUniversalTime()
            || now > certificate.NotAfter.ToUniversalTime();
    }

    private async Task<TlsRotationResult> FailAsync(
        string failureCode,
        string failureMessage,
        CancellationToken cancellationToken)
    {
        await _reporter.ReportRotationFailedAsync(failureCode, failureMessage, cancellationToken)
            .ConfigureAwait(false);
        LogRotationFailed(_logger, failureCode);
        return TlsRotationResult.Failed(failureCode, failureMessage);
    }

    private TlsServerMaterial BuildMaterial(
        X509Certificate2 certificate,
        X509Certificate2Collection trustedRoots)
    {
        var allowedThumbprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var thumbprint in _options.AllowedThumbprints)
        {
            allowedThumbprints.Add(TlsThumbprint.Normalize(thumbprint));
        }

        return new TlsServerMaterial(
            certificate,
            trustedRoots,
            _options.RequireClientCertificate,
            Protocols,
            _options.CheckCertificateRevocation ? X509RevocationMode.Online : X509RevocationMode.NoCheck,
            allowedThumbprints);
    }

    private string ComputeSourceFingerprint()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendFile(hash, _options.CertificatePath!);
        if (!string.IsNullOrWhiteSpace(_options.TrustedCaPath))
        {
            AppendFile(hash, _options.TrustedCaPath);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AppendFile(IncrementalHash hash, string path)
    {
        var fullPath = Path.GetFullPath(path.Trim());
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("TLS certificate material was not found.", fullPath);
        }

        var bytes = File.ReadAllBytes(fullPath);
        hash.AppendData(BitConverter.GetBytes(bytes.Length));
        hash.AppendData(bytes);
    }

    private static void ReleaseMaterial(TlsServerMaterial material)
    {
        material.Certificate.Dispose();
        foreach (var root in material.TrustedRoots)
        {
            root.Dispose();
        }
    }

    [LoggerMessage(
        EventId = 5411,
        Level = LogLevel.Information,
        Message = "TLS certificate rotation applied for subject {Subject} valid until {NotAfter}.")]
    private static partial void LogRotationApplied(
        ILogger logger,
        string subject,
        DateTimeOffset notAfter);

    [LoggerMessage(
        EventId = 5412,
        Level = LogLevel.Warning,
        Message = "TLS certificate rotation did not apply. FailureCode={FailureCode}.")]
    private static partial void LogRotationFailed(ILogger logger, string failureCode);
}
