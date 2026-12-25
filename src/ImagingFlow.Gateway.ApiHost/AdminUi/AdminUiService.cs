using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Lifecycle;
using ImagingFlow.Gateway.Storage;

namespace ImagingFlow.Gateway.ApiHost;

/// <summary>
/// 管理界面服务实现：复用既有模块契约并投影为不含秘密的视图数据。
/// </summary>
public sealed class AdminUiService(
    INodeRegistry nodeRegistry,
    IRouteRuleService routeRuleService,
    ITransferJobQueryService jobQueryService,
    ITransferJobOperations jobOperations,
    IDicomObjectQueryService objectQueryService,
    IStorageVolumeStore volumeStore,
    IStorageProtectionEventQueryStore storageEventQueryStore,
    IStoragePolicyStore storagePolicyStore,
    ICleanupJobRepository cleanupJobRepository,
    IAuditEventQueryStore auditEventQueryStore,
    IDicomEchoScu echoScu,
    UserService userService,
    TokenService tokenService,
    SpoolLayout spoolLayout,
    StorageOptions storageOptions,
    DicomOptions dicomOptions,
    IArchiveJobQueryService archiveJobQueryService,
    ArchiveJobService archiveJobService,
    ArchiveRestoreService archiveRestoreService,
    ICleanupRecordQueryStore cleanupRecordQueryStore) : IAdminUiService
{
    public async Task<AdminDashboardView> GetDashboardAsync(CancellationToken cancellationToken)
    {
        var nodes = await nodeRegistry.ListAsync(cancellationToken);
        var routes = await routeRuleService.ListAsync(cancellationToken);
        var objects = await objectQueryService.QueryAsync(
            new DicomObjectQuery(null, 1, 0),
            cancellationToken);
        var jobs = await jobQueryService.ListAsync(
            new TransferJobQuery(null, null, null, 1, 0),
            cancellationToken);
        var pendingJobs = await jobQueryService.ListAsync(
            new TransferJobQuery(TransferJobStatus.Pending, null, null, 1, 0),
            cancellationToken);
        var failedJobs = await jobQueryService.ListAsync(
            new TransferJobQuery(TransferJobStatus.Failed, null, null, 1, 0),
            cancellationToken);
        var recentJobs = await jobQueryService.ListAsync(
            new TransferJobQuery(null, null, null, 5, 0),
            cancellationToken);
        var recentAudit = await auditEventQueryStore.QueryAsync(
            new AuditEventQuery(null, null, null, null, null, null, 5, 0),
            cancellationToken);
        var snapshot = await volumeStore.GetSnapshotByPathAsync(spoolLayout.SpoolPath, cancellationToken);
        var latestRejection = await storageEventQueryStore.GetLatestRejectionAsync(cancellationToken);
        var policy = await storagePolicyStore.GetOrCreateAsync(cancellationToken);
        var recentEvents = await storageEventQueryStore.QueryAsync(
            new StorageProtectionEventQuery(null, null, null, 5, 0),
            cancellationToken);

        return new AdminDashboardView(
            nodes.Count,
            nodes.Count(node => node.Enabled),
            nodes.Count(node => node.Enabled && node.Role == DicomNodeRole.Remote),
            routes.Count,
            objects.Total,
            jobs.TotalCount,
            pendingJobs.TotalCount,
            failedJobs.TotalCount,
            recentJobs.Items.Select(JobApiMapper.ToListItemResponse).ToArray(),
            recentAudit.Items.Select(AuditApiMapper.ToResponse).ToArray(),
            snapshot is null ? null : StorageApiMapper.ToStatusResponse(snapshot, storageOptions, latestRejection),
            StorageApiMapper.ToPolicyResponse(policy),
            recentEvents.Items.Select(entry => StorageApiMapper.ToEventResponse(entry)).ToArray());
    }

    public async Task<AdminStorageView> GetStorageAsync(
        StorageProtectionEventQuery query,
        CancellationToken cancellationToken)
    {
        var summary = await GetDashboardAsync(cancellationToken);
        var events = await storageEventQueryStore.QueryAsync(query, cancellationToken);
        var cleanupJobs = await cleanupJobRepository.QueryAsync(
            new CleanupJobQuery(5, 0),
            cancellationToken);

        return new AdminStorageView(
            summary,
            StorageApiMapper.ToPagedResponse(events, query),
            CleanupApiMapper.ToPagedResponse(cleanupJobs, new CleanupJobQuery(5, 0)));
    }

    public Task<StoragePolicyUpdateResult> UpdateStoragePolicyAsync(
        StoragePolicySnapshot policy,
        bool confirmHighRisk,
        CancellationToken cancellationToken)
        => storagePolicyStore.UpdateAsync(policy, confirmHighRisk, cancellationToken);

    public Task<ArchiveJobQueryResult> QueryArchiveJobsAsync(
        ArchiveJobQuery query,
        CancellationToken cancellationToken)
        => archiveJobQueryService.QueryJobsAsync(query, cancellationToken);

    public Task<ArchiveCopyDetails?> GetArchiveCopyAsync(
        string sopInstanceUid,
        CancellationToken cancellationToken)
        => archiveJobQueryService.GetCopyBySopInstanceUidAsync(sopInstanceUid, cancellationToken);

    public Task<ArchiveJobOperationResult> RetryArchiveJobAsync(
        Guid jobId,
        string actor,
        CancellationToken cancellationToken)
        => archiveJobService.RetryAsync(jobId, actor, cancellationToken);

    public Task<ArchiveRestoreResult> RestoreArchiveAsync(
        string? studyInstanceUid,
        string? seriesInstanceUid,
        string actor,
        CancellationToken cancellationToken)
        => archiveRestoreService.RestoreAsync(studyInstanceUid, seriesInstanceUid, actor, cancellationToken);

    public Task<CleanupJobQueryResult> QueryCleanupJobsAsync(
        CleanupJobQuery query,
        CancellationToken cancellationToken)
        => cleanupJobRepository.QueryAsync(query, cancellationToken);

    public Task<IReadOnlyList<CleanupRecordDetails>> ListCleanupRecordsAsync(
        Guid cleanupJobId,
        CancellationToken cancellationToken)
        => cleanupRecordQueryStore.ListByJobAsync(cleanupJobId, cancellationToken);

    public Task<IReadOnlyList<DicomNodeDetails>> ListNodesAsync(CancellationToken cancellationToken)
        => nodeRegistry.ListAsync(cancellationToken);

    public Task<NodeOperationResult> CreateNodeAsync(
        DicomNodeRegistration registration,
        CancellationToken cancellationToken)
        => nodeRegistry.CreateAsync(registration, cancellationToken);

    public Task<NodeOperationResult> UpdateNodeAsync(
        Guid id,
        DicomNodeUpdate update,
        CancellationToken cancellationToken)
        => nodeRegistry.UpdateAsync(id, update, cancellationToken);

    public Task<bool> DeleteNodeAsync(Guid id, CancellationToken cancellationToken)
        => nodeRegistry.DeleteAsync(id, cancellationToken);

    public async Task<AdminEchoResult?> EchoNodeAsync(Guid id, CancellationToken cancellationToken)
    {
        var node = await nodeRegistry.GetAsync(id, cancellationToken);
        if (node is null)
        {
            return null;
        }

        if (!NodeApiMapper.TryCreateEchoRequest(node, dicomOptions.AeTitle, out var request, out var errors))
        {
            return new AdminEchoResult(false, errors, "C-ECHO request is invalid.");
        }

        var result = await echoScu.SendAsync(request!, cancellationToken);
        var response = NodeApiMapper.ToEchoResponse(node, result);
        return new AdminEchoResult(
            response.Success,
            response.Success ? [] : [response.ErrorMessage ?? response.ErrorCode ?? "ECHO_FAILED"],
            response.ErrorMessage ?? response.ErrorCode);
    }

    public Task<IReadOnlyList<RouteRuleDetails>> ListRoutesAsync(CancellationToken cancellationToken)
        => routeRuleService.ListAsync(cancellationToken);

    public Task<RouteRuleOperationResult> CreateRouteAsync(
        RouteRuleRegistration registration,
        CancellationToken cancellationToken)
        => routeRuleService.CreateAsync(registration, cancellationToken);

    public Task<RouteRuleOperationResult> UpdateRouteAsync(
        Guid id,
        RouteRuleUpdate update,
        CancellationToken cancellationToken)
        => routeRuleService.UpdateAsync(id, update, cancellationToken);

    public Task<bool> DeleteRouteAsync(Guid id, CancellationToken cancellationToken)
        => routeRuleService.DeleteAsync(id, cancellationToken);

    public Task<TransferJobQueryResult> QueryJobsAsync(
        TransferJobQuery query,
        CancellationToken cancellationToken)
        => jobQueryService.ListAsync(query, cancellationToken);

    public Task<TransferJobDetails?> GetJobAsync(Guid id, CancellationToken cancellationToken)
        => jobQueryService.GetAsync(id, cancellationToken);

    public Task<TransferJobOperationResult> OperateJobAsync(
        Guid id,
        TransferJobUiAction action,
        string actor,
        CancellationToken cancellationToken)
        => action switch
        {
            TransferJobUiAction.Retry => jobOperations.RetryAsync(id, actor, cancellationToken),
            TransferJobUiAction.Cancel => jobOperations.CancelAsync(id, actor, cancellationToken),
            TransferJobUiAction.Pause => jobOperations.PauseAsync(id, actor, cancellationToken),
            TransferJobUiAction.Resume => jobOperations.ResumeAsync(id, actor, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unsupported job operation."),
        };

    public Task<DicomObjectQueryResult> QueryObjectsAsync(
        DicomObjectQuery query,
        CancellationToken cancellationToken)
        => objectQueryService.QueryAsync(query, cancellationToken);

    public Task<DicomObjectSummary?> GetObjectAsync(Guid id, CancellationToken cancellationToken)
        => objectQueryService.GetAsync(id, cancellationToken);

    public Task<AuditEventQueryResult> QueryAuditAsync(
        AuditEventQuery query,
        CancellationToken cancellationToken)
        => auditEventQueryStore.QueryAsync(query, cancellationToken);

    public async Task<IReadOnlyList<AdminUserView>> ListUsersAsync(CancellationToken cancellationToken)
    {
        var users = await userService.ListUsersAsync(cancellationToken);
        return users.Select(user => new AdminUserView(
            user.Id,
            user.UserName,
            user.Role,
            user.Enabled,
            user.MustChangePassword,
            user.FailedLoginAttempts,
            user.LockedUntil,
            user.LastLoginAt,
            user.CreatedAt)).ToArray();
    }

    public Task<UserOperationResult> CreateUserAsync(
        string actor,
        string userName,
        string password,
        string role,
        bool mustChangePassword,
        CancellationToken cancellationToken)
        => userService.CreateUserAsync(actor, userName, password, role, mustChangePassword, cancellationToken);

    public Task<UserOperationResult> SetUserRoleAsync(
        string actor,
        string userName,
        string role,
        CancellationToken cancellationToken)
        => userService.SetRoleAsync(actor, userName, role, cancellationToken);

    public Task<UserOperationResult> SetUserEnabledAsync(
        string actor,
        string userName,
        bool enabled,
        CancellationToken cancellationToken)
        => userService.SetEnabledAsync(actor, userName, enabled, cancellationToken);

    public Task<UserOperationResult> ResetUserPasswordAsync(
        string actor,
        string userName,
        string password,
        bool mustChangePassword,
        CancellationToken cancellationToken)
        => userService.ResetPasswordAsync(actor, userName, password, mustChangePassword, cancellationToken);

    public async Task<IReadOnlyList<AdminTokenView>> ListTokensAsync(CancellationToken cancellationToken)
    {
        var tokens = await tokenService.ListTokensAsync(cancellationToken);
        return tokens.Select(token => new AdminTokenView(
            token.Id,
            token.Name,
            token.Prefix,
            token.Role,
            token.ExpiresAt,
            token.CreatedAt,
            token.LastUsedAt,
            token.IsRevoked,
            token.RevokedAt)).ToArray();
    }

    public Task<TokenIssueResult> CreateTokenAsync(
        string actor,
        string name,
        string role,
        DateTimeOffset? expiresAt,
        CancellationToken cancellationToken)
        => tokenService.CreateTokenAsync(actor, name, role, expiresAt, cancellationToken);

    public Task<TokenOperationResult> RevokeTokenAsync(
        string actor,
        Guid id,
        CancellationToken cancellationToken)
        => tokenService.RevokeTokenAsync(actor, id, cancellationToken);
}
