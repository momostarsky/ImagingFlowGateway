using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.ApiHost;

/// <summary>
/// 管理界面操作面板展示的任务操作。
/// </summary>
public enum TransferJobUiAction
{
    Retry,
    Cancel,
    Pause,
    Resume,
}

/// <summary>
/// 管理界面节点 C-ECHO 结果。
/// </summary>
public sealed record AdminEchoResult(
    bool Succeeded,
    IReadOnlyList<string> Errors,
    string? ErrorMessage);

/// <summary>
/// 管理界面 Dashboard 聚合视图。
/// </summary>
public sealed record AdminDashboardView(
    int TotalNodes,
    int EnabledNodes,
    int EnabledRemoteNodes,
    int RouteCount,
    int TotalObjects,
    int TotalJobs,
    int PendingJobs,
    int FailedJobs,
    IReadOnlyList<JobListItemResponse> RecentJobs,
    IReadOnlyList<AuditEventResponse> RecentAudit,
    StorageStatusResponse? StorageStatus,
    StoragePolicyResponse Policy,
    IReadOnlyList<StorageProtectionEventResponse> RecentStorageEvents);

/// <summary>
/// 管理界面存储页聚合视图。
/// </summary>
public sealed record AdminStorageView(
    AdminDashboardView Summary,
    PagedResponse<StorageProtectionEventResponse> Events,
    PagedResponse<CleanupJobResponse> CleanupJobs);

/// <summary>
/// 管理界面用户行，不包含密码哈希与盐值。
/// </summary>
public sealed record AdminUserView(
    Guid Id,
    string UserName,
    string Role,
    bool Enabled,
    bool MustChangePassword,
    int FailedLoginAttempts,
    DateTimeOffset? LockedUntil,
    DateTimeOffset? LastLoginAt,
    DateTimeOffset CreatedAt);

/// <summary>
/// 管理界面令牌行，不包含令牌哈希、盐值与明文。
/// </summary>
public sealed record AdminTokenView(
    Guid Id,
    string Name,
    string Prefix,
    string Role,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUsedAt,
    bool IsRevoked,
    DateTimeOffset? RevokedAt);

/// <summary>
/// 管理界面数据访问与操作封装。
/// </summary>
public interface IAdminUiService
{
    Task<AdminDashboardView> GetDashboardAsync(CancellationToken cancellationToken);

    Task<AdminStorageView> GetStorageAsync(StorageProtectionEventQuery query, CancellationToken cancellationToken);

    Task<ArchiveJobQueryResult> QueryArchiveJobsAsync(ArchiveJobQuery query, CancellationToken cancellationToken);

    Task<ArchiveCopyDetails?> GetArchiveCopyAsync(string sopInstanceUid, CancellationToken cancellationToken);

    Task<ArchiveJobOperationResult> RetryArchiveJobAsync(
        Guid jobId,
        string actor,
        CancellationToken cancellationToken);

    Task<ArchiveRestoreResult> RestoreArchiveAsync(
        string? studyInstanceUid,
        string? seriesInstanceUid,
        string actor,
        CancellationToken cancellationToken);

    Task<CleanupJobQueryResult> QueryCleanupJobsAsync(CleanupJobQuery query, CancellationToken cancellationToken);

    Task<IReadOnlyList<CleanupRecordDetails>> ListCleanupRecordsAsync(
        Guid cleanupJobId,
        CancellationToken cancellationToken);

    Task<StoragePolicyUpdateResult> UpdateStoragePolicyAsync(
        StoragePolicySnapshot policy,
        bool confirmHighRisk,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<DicomNodeDetails>> ListNodesAsync(CancellationToken cancellationToken);

    Task<NodeOperationResult> CreateNodeAsync(
        DicomNodeRegistration registration,
        CancellationToken cancellationToken);

    Task<NodeOperationResult> UpdateNodeAsync(
        Guid id,
        DicomNodeUpdate update,
        CancellationToken cancellationToken);

    Task<bool> DeleteNodeAsync(Guid id, CancellationToken cancellationToken);

    Task<AdminEchoResult?> EchoNodeAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<RouteRuleDetails>> ListRoutesAsync(CancellationToken cancellationToken);

    Task<RouteRuleOperationResult> CreateRouteAsync(
        RouteRuleRegistration registration,
        CancellationToken cancellationToken);

    Task<RouteRuleOperationResult> UpdateRouteAsync(
        Guid id,
        RouteRuleUpdate update,
        CancellationToken cancellationToken);

    Task<bool> DeleteRouteAsync(Guid id, CancellationToken cancellationToken);

    Task<TransferJobQueryResult> QueryJobsAsync(
        TransferJobQuery query,
        CancellationToken cancellationToken);

    Task<TransferJobDetails?> GetJobAsync(Guid id, CancellationToken cancellationToken);

    Task<TransferJobOperationResult> OperateJobAsync(
        Guid id,
        TransferJobUiAction action,
        string actor,
        CancellationToken cancellationToken);

    Task<DicomObjectQueryResult> QueryObjectsAsync(
        DicomObjectQuery query,
        CancellationToken cancellationToken);

    Task<DicomObjectSummary?> GetObjectAsync(Guid id, CancellationToken cancellationToken);

    Task<AuditEventQueryResult> QueryAuditAsync(
        AuditEventQuery query,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AdminUserView>> ListUsersAsync(CancellationToken cancellationToken);

    Task<UserOperationResult> CreateUserAsync(
        string actor,
        string userName,
        string password,
        string role,
        bool mustChangePassword,
        CancellationToken cancellationToken);

    Task<UserOperationResult> SetUserRoleAsync(
        string actor,
        string userName,
        string role,
        CancellationToken cancellationToken);

    Task<UserOperationResult> SetUserEnabledAsync(
        string actor,
        string userName,
        bool enabled,
        CancellationToken cancellationToken);

    Task<UserOperationResult> ResetUserPasswordAsync(
        string actor,
        string userName,
        string password,
        bool mustChangePassword,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AdminTokenView>> ListTokensAsync(CancellationToken cancellationToken);

    Task<TokenIssueResult> CreateTokenAsync(
        string actor,
        string name,
        string role,
        DateTimeOffset? expiresAt,
        CancellationToken cancellationToken);

    Task<TokenOperationResult> RevokeTokenAsync(
        string actor,
        Guid id,
        CancellationToken cancellationToken);
}
