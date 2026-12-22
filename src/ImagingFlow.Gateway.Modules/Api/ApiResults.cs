namespace ImagingFlow.Gateway.Api;

/// <summary>
/// 管理 API 统一错误响应体：{ code, message, details }。
/// </summary>
public sealed record ApiErrorResponse(
    string Code,
    string Message,
    IReadOnlyList<string> Details);

/// <summary>
/// 统一错误响应与分页响应构造助手。
/// </summary>
public static class ApiResults
{
    /// <summary>构造统一错误响应体。</summary>
    public static ApiErrorResponse Error(
        string code,
        string message,
        IReadOnlyList<string>? details = null)
        => new(code, message, details ?? []);

    /// <summary>构造统一分页响应体。</summary>
    public static PagedResponse<T> Paged<T>(
        IReadOnlyList<T> items,
        int page,
        int pageSize,
        int total)
        => new(items, page, pageSize, total);

    /// <summary>由偏移量与每页条数反推统一分页响应体。</summary>
    public static PagedResponse<T> PagedFromOffset<T>(
        IReadOnlyList<T> items,
        int limit,
        int offset,
        int total)
        => new(items, offset / limit + 1, limit, total);
}
