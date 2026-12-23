using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Licensing;

/// <summary>
/// License 状态缓存服务：文件缺失为 Missing；解析/验签失败为 Invalid；
/// 签名有效但已过期为 Expired（含宽限期判定）。文件元数据变化时重新加载。
/// </summary>
public sealed class LicenseService : ILicenseService
{
    private readonly LicensingOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly byte[]? _publicKey;
    private readonly object _gate = new();
    private CacheEntry? _cache;

    public LicenseService(
        LicensingOptions options,
        TimeProvider? timeProvider = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? TimeProvider.System;

        var publicKeyValue = string.IsNullOrWhiteSpace(options.PublicKey)
            ? EmbeddedPublicKey.Base64
            : options.PublicKey;
        if (LicenseVerifier.TryDecodePublicKey(publicKeyValue, out var publicKey)
            && LicenseVerifier.IsValidPublicKey(publicKey))
        {
            _publicKey = publicKey;
        }
    }

    public LicenseSnapshot GetSnapshot()
    {
        var path = _options.LicenseFilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return LicenseSnapshot.Missing();
        }

        FileInfo file;
        try
        {
            file = new FileInfo(path);
            if (!file.Exists)
            {
                return LicenseSnapshot.Missing();
            }
        }
        catch (Exception exception) when (IsPathOrAccessException(exception))
        {
            return InvalidSnapshot(LicenseFailureCodes.FileReadFailed);
        }

        if (_publicKey is null)
        {
            return InvalidSnapshot(LicenseFailureCodes.PublicKeyInvalid);
        }

        var lastWriteTimeUtc = file.LastWriteTimeUtc;
        var length = file.Length;
        CacheEntry? cached;
        lock (_gate)
        {
            cached = _cache;
        }

        if (cached is not null
            && cached.FullPath == file.FullName
            && cached.Length == length
            && cached.LastWriteTimeUtc == lastWriteTimeUtc)
        {
            return Evaluate(cached.Payload, cached.FailureCode);
        }

        LicensePayload? payload = null;
        string? failureCode = null;
        try
        {
            var json = File.ReadAllText(file.FullName);
            var parseResult = LicenseDocumentParser.Parse(json);
            if (!parseResult.Success)
            {
                failureCode = parseResult.FailureCode ?? LicenseFailureCodes.FormatInvalid;
            }
            else if (!LicenseVerifier.ValidateSignature(parseResult.Document!, _publicKey))
            {
                failureCode = LicenseFailureCodes.SignatureInvalid;
            }
            else
            {
                payload = parseResult.Document!.Payload;
            }
        }
        catch (Exception exception) when (IsPathOrAccessException(exception))
        {
            failureCode = LicenseFailureCodes.FileReadFailed;
        }

        var entry = new CacheEntry(file.FullName, length, lastWriteTimeUtc, payload, failureCode);
        lock (_gate)
        {
            _cache = entry;
        }

        return Evaluate(payload, failureCode);
    }

    private LicenseSnapshot Evaluate(LicensePayload? payload, string? failureCode)
    {
        if (failureCode is not null || payload is null)
        {
            return InvalidSnapshot(failureCode ?? LicenseFailureCodes.FormatInvalid);
        }

        var evaluation = LicenseStateEvaluator.Evaluate(
            payload,
            _timeProvider.GetUtcNow(),
            _options.GracePeriodDays);
        return new LicenseSnapshot(
            evaluation.State,
            evaluation.InGracePeriod,
            payload.IssuedAt,
            payload.ExpiresAt,
            evaluation.GracePeriodEndsAt,
            payload.Features,
            evaluation.ReasonCode);
    }

    private static LicenseSnapshot InvalidSnapshot(string reasonCode) => new(
        LicenseState.Invalid,
        false,
        null,
        null,
        null,
        [],
        reasonCode);

    private static bool IsPathOrAccessException(Exception exception)
        => exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException;

    private sealed record CacheEntry(
        string FullPath,
        long Length,
        DateTime LastWriteTimeUtc,
        LicensePayload? Payload,
        string? FailureCode);
}
