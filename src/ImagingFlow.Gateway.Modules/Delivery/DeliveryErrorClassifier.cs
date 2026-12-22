using System.Globalization;

namespace ImagingFlow.Gateway.Delivery;

/// <summary>
/// 投递错误分类。
/// </summary>
public enum DeliveryErrorCategory
{
    /// <summary>
    /// 永久错误：重试无意义，任务直接置为 Failed。
    /// </summary>
    Permanent,

    /// <summary>
    /// 可重试错误：进入 RetryWait，达到最大尝试次数后进入 DeadLetter。
    /// </summary>
    Retryable,

    /// <summary>
    /// 结果未知：无法确认目标是否已接收，按至少一次语义进入 RetryWait。
    /// </summary>
    Unknown,
}

/// <summary>
/// 将投递错误码与 DICOM 失败状态码映射为永久错误、可重试错误或未知结果。
/// </summary>
public static class DeliveryErrorClassifier
{
    /// <summary>
    /// Association 在收到 C-STORE 响应前被中断的错误码。
    /// </summary>
    public const string AssociationAbortedErrorCode = "ASSOCIATION_ABORTED";

    private const string CStorePrefix = "C_STORE_";
    private const ushort OutOfResourcesStatusCodeGroupMask = 0xFF00;
    private const ushort OutOfResourcesStatusCodeGroup = 0xA700;

    private static readonly HashSet<string> PermanentErrorCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "DESTINATION_UNAVAILABLE",
        "OBJECT_NOT_FOUND",
        "INVALID_OBJECT_PATH",
        "OBJECT_FILE_MISSING",
        "INVALID_REQUEST",
        "INVALID_DICOM_FILE",
        "UNSUPPORTED_SOP_CLASS",
        "UNSUPPORTED_TRANSFER_SYNTAX",
        "ASSOCIATION_REJECTED",
    };

    private static readonly HashSet<string> RetryableErrorCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "DELIVERY_TIMEOUT",
        "DELIVERY_ERROR",
        "NO_RESPONSE",
    };

    private static readonly HashSet<string> UnknownErrorCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        AssociationAbortedErrorCode,
        "DELIVERY_UNKNOWN",
    };

    /// <summary>
    /// 按错误码分类；未识别、空或空白错误码返回 Unknown。
    /// </summary>
    public static DeliveryErrorCategory Classify(string? errorCode)
    {
        if (string.IsNullOrWhiteSpace(errorCode))
        {
            return DeliveryErrorCategory.Unknown;
        }

        var normalized = errorCode.Trim();
        if (PermanentErrorCodes.Contains(normalized))
        {
            return DeliveryErrorCategory.Permanent;
        }

        if (RetryableErrorCodes.Contains(normalized))
        {
            return DeliveryErrorCategory.Retryable;
        }

        if (UnknownErrorCodes.Contains(normalized))
        {
            return DeliveryErrorCategory.Unknown;
        }

        if (normalized.StartsWith(CStorePrefix, StringComparison.OrdinalIgnoreCase)
            && ushort.TryParse(
                normalized.AsSpan(CStorePrefix.Length),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out var statusCode))
        {
            return ClassifyStatusCode(statusCode);
        }

        return DeliveryErrorCategory.Unknown;
    }

    /// <summary>
    /// 按 DICOM 失败状态码分类：可重试状态码返回 Retryable，其他失败状态码返回 Permanent。
    /// </summary>
    public static DeliveryErrorCategory ClassifyStatusCode(ushort statusCode) =>
        IsRetryableStatusCode(statusCode)
            ? DeliveryErrorCategory.Retryable
            : DeliveryErrorCategory.Permanent;

    /// <summary>
    /// 判断失败状态码是否可重试：ProcessingFailure (0x0110)、ResourceLimitation (0x0213) 与 0xA7xx 资源类状态。
    /// </summary>
    public static bool IsRetryableStatusCode(ushort statusCode) =>
        statusCode == 0x0110
        || statusCode == 0x0213
        || (statusCode & OutOfResourcesStatusCodeGroupMask) == OutOfResourcesStatusCodeGroup;
}
