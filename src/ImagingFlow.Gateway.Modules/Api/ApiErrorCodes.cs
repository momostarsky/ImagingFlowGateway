namespace ImagingFlow.Gateway.Api;

/// <summary>
/// 管理 API 通用错误码。
/// </summary>
public static class ApiErrorCodes
{
    /// <summary>请求体或参数校验失败。</summary>
    public const string ValidationFailed = "VALIDATION_FAILED";

    /// <summary>列表查询参数非法。</summary>
    public const string InvalidQuery = "QUERY_INVALID";
}
