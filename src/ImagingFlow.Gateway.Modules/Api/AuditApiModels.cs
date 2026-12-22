namespace ImagingFlow.Gateway.Api;

/// <summary>
/// 审计事件查询 API 错误码。
/// </summary>
public static class AuditApiErrorCodes
{
    /// <summary>审计查询参数非法。</summary>
    public const string InvalidQuery = "AUDIT_QUERY_INVALID";
}

/// <summary>
/// 审计事件元数据响应，仅暴露审计字段而不包含请求内容或秘密。
/// </summary>
public sealed record AuditEventResponse(
    Guid Id,
    string Actor,
    string Action,
    string Resource,
    DateTimeOffset Timestamp,
    string Outcome);
