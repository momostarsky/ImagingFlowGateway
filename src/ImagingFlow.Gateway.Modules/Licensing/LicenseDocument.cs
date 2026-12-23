using System.Globalization;
using System.Text;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Licensing;

public sealed record LicensePayload(
    string LicenseId,
    string Customer,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<string> Features,
    int MaxNodes,
    int MaxInstances,
    int? GracePeriodDays);

public sealed record LicenseDocument(
    LicensePayload Payload,
    byte[] PayloadBytes,
    byte[] Signature);

public sealed record LicenseParseResult(bool Success, LicenseDocument? Document, string? FailureCode)
{
    public static LicenseParseResult Ok(LicenseDocument document) => new(true, document, null);

    public static LicenseParseResult Fail(string failureCode) => new(false, null, failureCode);
}

/// <summary>
/// 解析离线 License 文件（payload 签名载荷 + Ed25519 签名）。
/// 签名消息为 License JSON 中 payload 值的原始 UTF-8 字节。
/// </summary>
public static class LicenseDocumentParser
{
    public const int MaxFeatures = 64;
    public const int MaxFeatureNameLength = 64;
    public const int MaxNodesLimit = 1_000_000;
    public const int MaxInstancesLimit = 1_000_000;

    public static LicenseParseResult Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return LicenseParseResult.Fail(LicenseFailureCodes.FormatInvalid);
        }

        try
        {
            using var document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 16,
                });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return LicenseParseResult.Fail(LicenseFailureCodes.FormatInvalid);
            }

            JsonElement? payloadElement = null;
            JsonElement? signatureElement = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    return LicenseParseResult.Fail(LicenseFailureCodes.FormatInvalid);
                }

                switch (property.Name)
                {
                    case "payload":
                        payloadElement = property.Value;
                        break;
                    case "signature":
                        signatureElement = property.Value;
                        break;
                    default:
                        return LicenseParseResult.Fail(LicenseFailureCodes.FormatInvalid);
                }
            }

            if (payloadElement is null
                || signatureElement is null
                || payloadElement.Value.ValueKind != JsonValueKind.Object
                || signatureElement.Value.ValueKind != JsonValueKind.String)
            {
                return LicenseParseResult.Fail(LicenseFailureCodes.FormatInvalid);
            }

            if (!TryParsePayload(payloadElement.Value, out var payload))
            {
                return LicenseParseResult.Fail(LicenseFailureCodes.FormatInvalid);
            }

            if (!TryDecodeSignature(signatureElement.Value.GetString(), out var signature))
            {
                return LicenseParseResult.Fail(LicenseFailureCodes.FormatInvalid);
            }

            var payloadBytes = Encoding.UTF8.GetBytes(payloadElement.Value.GetRawText());
            return LicenseParseResult.Ok(new LicenseDocument(payload!, payloadBytes, signature));
        }
        catch (JsonException)
        {
            return LicenseParseResult.Fail(LicenseFailureCodes.FormatInvalid);
        }
    }

    private static bool TryParsePayload(JsonElement element, out LicensePayload? payload)
    {
        payload = null;
        string? licenseId = null;
        string? customer = null;
        string? issuedAtText = null;
        string? expiresAtText = null;
        IReadOnlyList<string>? features = null;
        int? maxNodes = null;
        int? maxInstances = null;
        int? gracePeriodDays = null;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                return false;
            }

            switch (property.Name)
            {
                case "license_id":
                    if (!TryReadNonEmptyString(property.Value, 128, out licenseId))
                    {
                        return false;
                    }

                    break;
                case "customer":
                    if (!TryReadNonEmptyString(property.Value, 256, out customer))
                    {
                        return false;
                    }

                    break;
                case "issued_at":
                    if (!TryReadNonEmptyString(property.Value, 64, out issuedAtText))
                    {
                        return false;
                    }

                    break;
                case "expires_at":
                    if (!TryReadNonEmptyString(property.Value, 64, out expiresAtText))
                    {
                        return false;
                    }

                    break;
                case "features":
                    if (!TryReadFeatures(property.Value, out features))
                    {
                        return false;
                    }

                    break;
                case "max_nodes":
                    if (!TryReadInteger(property.Value, 1, MaxNodesLimit, out var parsedMaxNodes))
                    {
                        return false;
                    }

                    maxNodes = parsedMaxNodes;
                    break;
                case "max_instances":
                    if (!TryReadInteger(property.Value, 1, MaxInstancesLimit, out var parsedMaxInstances))
                    {
                        return false;
                    }

                    maxInstances = parsedMaxInstances;
                    break;
                case "grace_period_days":
                    if (!TryReadInteger(property.Value, 0, 365, out var parsedGracePeriodDays))
                    {
                        return false;
                    }

                    gracePeriodDays = parsedGracePeriodDays;
                    break;
                default:
                    return false;
            }
        }

        if (licenseId is null
            || customer is null
            || issuedAtText is null
            || expiresAtText is null
            || features is null
            || maxNodes is null
            || maxInstances is null)
        {
            return false;
        }

        if (!TryParseUtcTimestamp(issuedAtText, out var issuedAt)
            || !TryParseUtcTimestamp(expiresAtText, out var expiresAt)
            || expiresAt <= issuedAt)
        {
            return false;
        }

        payload = new LicensePayload(
            licenseId,
            customer,
            issuedAt,
            expiresAt,
            features,
            maxNodes.Value,
            maxInstances.Value,
            gracePeriodDays);
        return true;
    }

    private static bool TryReadNonEmptyString(JsonElement element, int maxLength, out string? value)
    {
        value = null;
        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var text = element.GetString();
        if (string.IsNullOrWhiteSpace(text) || text.Length > maxLength)
        {
            return false;
        }

        value = text;
        return true;
    }

    private static bool TryReadFeatures(JsonElement element, out IReadOnlyList<string>? features)
    {
        features = null;
        if (element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var items = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in element.EnumerateArray())
        {
            if (items.Count >= MaxFeatures
                || item.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var name = item.GetString();
            if (string.IsNullOrWhiteSpace(name) || name.Length > MaxFeatureNameLength)
            {
                return false;
            }

            if (seen.Add(name))
            {
                items.Add(name);
            }
        }

        features = items;
        return true;
    }

    private static bool TryReadInteger(JsonElement element, int min, int max, out int value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out value)
            && value >= min
            && value <= max;
    }

    private static bool TryParseUtcTimestamp(string text, out DateTimeOffset value)
        => DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out value);

    private static bool TryDecodeSignature(string? text, out byte[] signature)
    {
        signature = [];
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            var decoded = Convert.FromBase64String(text);
            if (decoded.Length != 64)
            {
                return false;
            }

            signature = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
