using System.Text;
using System.Text.Json;
using FellowOakDicom;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Security;
using ImagingFlow.Gateway.Research.Deidentification;
using ImagingFlow.Gateway.Research.Filter;
using ImagingFlow.Gateway.Research.OverridePolicy;

namespace ImagingFlow.Gateway.Research.Export;

/// <summary>
/// 导出编排：冻结查询 → 容量预留 → 逐对象匿名化与 Fail-Closed 校验 → 原子发布 → manifest/report。
/// 支持容量暂停、断点续导、失败项重试与烧录显式放行。
/// </summary>
public sealed class ExportJobService : IExportJobService
{
    private readonly IResearchQueryService _queryService;
    private readonly IResearchQueryStore _queryStore;
    private readonly IDeidentificationProfileService _profileService;
    private readonly IExportJobStore _jobStore;
    private readonly IMappingStore _mappingStore;
    private readonly IMappingKeyProvider _keyProvider;
    private readonly IResearchObjectCatalog _catalog;
    private readonly RuleTableRegistry _ruleTables;
    private readonly DeidentificationPipeline _pipeline;
    private readonly DeidentificationValidator _validator;
    private readonly BurnedInAnnotationOverrideService _overrideService;
    private readonly IExportAreaCapacityProvider _capacityProvider;
    private readonly IExportReservationCoordinator _reservations;
    private readonly IPhiContentScanner _phiScanner;
    private readonly IAuditEventWriter _auditWriter;
    private readonly ResearchOptions _options;
    private readonly GatewayOptions _gatewayOptions;
    private readonly TimeProvider _timeProvider;

    public ExportJobService(
        IResearchQueryService queryService,
        IResearchQueryStore queryStore,
        IDeidentificationProfileService profileService,
        IExportJobStore jobStore,
        IMappingStore mappingStore,
        IMappingKeyProvider keyProvider,
        IResearchObjectCatalog catalog,
        RuleTableRegistry ruleTables,
        DeidentificationPipeline pipeline,
        DeidentificationValidator validator,
        BurnedInAnnotationOverrideService overrideService,
        IExportAreaCapacityProvider capacityProvider,
        IExportReservationCoordinator reservations,
        IPhiContentScanner phiScanner,
        IAuditEventWriter auditWriter,
        ResearchOptions options,
        GatewayOptions gatewayOptions,
        TimeProvider? timeProvider = null)
    {
        _queryService = queryService ?? throw new ArgumentNullException(nameof(queryService));
        _queryStore = queryStore ?? throw new ArgumentNullException(nameof(queryStore));
        _profileService = profileService ?? throw new ArgumentNullException(nameof(profileService));
        _jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));
        _mappingStore = mappingStore ?? throw new ArgumentNullException(nameof(mappingStore));
        _keyProvider = keyProvider ?? throw new ArgumentNullException(nameof(keyProvider));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _ruleTables = ruleTables ?? throw new ArgumentNullException(nameof(ruleTables));
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _overrideService = overrideService ?? throw new ArgumentNullException(nameof(overrideService));
        _capacityProvider = capacityProvider ?? throw new ArgumentNullException(nameof(capacityProvider));
        _reservations = reservations ?? throw new ArgumentNullException(nameof(reservations));
        _phiScanner = phiScanner ?? throw new ArgumentNullException(nameof(phiScanner));
        _auditWriter = auditWriter ?? throw new ArgumentNullException(nameof(auditWriter));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _gatewayOptions = gatewayOptions ?? throw new ArgumentNullException(nameof(gatewayOptions));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<ExportCreateResult> CreateAsync(
        ExportCreateRequest request,
        string actor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorName = NormalizeActor(actor);

        var profile = await ResolveProfileForCreateAsync(request, cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            return ExportCreateResult.Failed(ExportErrorCodes.ProfileNotFound, "指定的匿名化 Profile 不存在。");
        }

        ResolvedDeidentificationProfile resolvedProfile;
        try
        {
            resolvedProfile = DeidentificationProfileResolver.Resolve(profile, _ruleTables);
        }
        catch (RuleTableValidationException exception)
        {
            return ExportCreateResult.Failed(ExportErrorCodes.ProfileInvalid, exception.Message);
        }

        var frozen = await _queryService
            .FreezeAsync(
                request.Filter,
                string.IsNullOrWhiteSpace(request.QueryName) ? $"export-{_timeProvider.GetUtcNow():yyyyMMddHHmmss}" : request.QueryName,
                actorName,
                cancellationToken)
            .ConfigureAwait(false);
        if (!frozen.Success || frozen.Snapshot is null)
        {
            return ExportCreateResult.Failed(
                frozen.ErrorCode ?? ResearchErrorCodes.FilterInvalid,
                frozen.ErrorMessage ?? "筛选条件无法冻结。");
        }

        var snapshot = frozen.Snapshot;
        var jobId = Guid.NewGuid();
        var createdAt = _timeProvider.GetUtcNow();
        var destination = BuildDestinationRelativePath(jobId);
        var items = snapshot.MatchedObjectIds
            .Select(objectId => new ExportItemRecord(
                Guid.NewGuid(),
                jobId,
                objectId,
                string.Empty,
                string.Empty,
                ExportItemStatus.Pending,
                null,
                null,
                null,
                false,
                null))
            .ToArray();

        var capacity = _capacityProvider.Sample();
        var reserved = _reservations.TryReserve(jobId, snapshot.EstimatedBytes, capacity, out var capacityError);
        if (!reserved)
        {
            var rejected = new ExportJobRecord(
                jobId,
                snapshot.Id,
                profile.Id,
                profile.RuleSnapshotHash,
                ExportJobStatus.Rejected,
                destination,
                items.Length,
                0,
                0,
                0,
                null,
                null,
                null,
                createdAt,
                null,
                null,
                actorName,
                createdAt,
                capacityError ?? ExportErrorCodes.StorageCritical,
                "导出区容量不足或不可用。",
                null);
            await _jobStore.CreateJobAsync(rejected, [], cancellationToken).ConfigureAwait(false);
            await AuditAsync(actorName, ExportAuditActions.ExportCreated, jobId, AuditOutcome.Denied, cancellationToken)
                .ConfigureAwait(false);
            return new ExportCreateResult(
                false,
                rejected.ErrorCode,
                rejected.ErrorMessage,
                ToSummary(rejected));
        }

        var job = new ExportJobRecord(
            jobId,
            snapshot.Id,
            profile.Id,
            profile.RuleSnapshotHash,
            ExportJobStatus.Queued,
            destination,
            items.Length,
            0,
            0,
            snapshot.EstimatedBytes,
            null,
            null,
            null,
            null,
            null,
            null,
            actorName,
            createdAt,
            null,
            null,
            null);
        await _jobStore.CreateJobAsync(job, items, cancellationToken).ConfigureAwait(false);
        await AuditAsync(actorName, ExportAuditActions.ExportCreated, jobId, AuditOutcome.Success, cancellationToken)
            .ConfigureAwait(false);

        var finished = await RunInternalAsync(jobId, cancellationToken).ConfigureAwait(false);
        return ExportCreateResult.Succeeded(ToSummary(finished ?? job));
    }

    public async Task<ExportOperationResult> RunAsync(Guid jobId, string actor, CancellationToken cancellationToken)
    {
        var job = await _jobStore.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return ExportOperationResult.Failed(
                ExportOperationOutcome.NotFound,
                ExportErrorCodes.JobNotFound,
                "导出任务不存在。");
        }

        if (!ExportStateMachine.CanResumeOrRetry(job.Status))
        {
            return ExportOperationResult.Failed(
                ExportOperationOutcome.InvalidState,
                ExportErrorCodes.InvalidState,
                $"导出任务当前状态 {job.Status} 不允许运行。");
        }

        var finished = await RunInternalAsync(jobId, cancellationToken).ConfigureAwait(false);
        return finished is null
            ? ExportOperationResult.Failed(ExportOperationOutcome.NotFound, ExportErrorCodes.JobNotFound, "导出任务不存在。")
            : ExportOperationResult.Succeeded(ToSummary(finished));
    }

    public async Task<ExportOperationResult> CancelAsync(Guid jobId, string actor, CancellationToken cancellationToken)
    {
        var job = await _jobStore.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return ExportOperationResult.Failed(
                ExportOperationOutcome.NotFound,
                ExportErrorCodes.JobNotFound,
                "导出任务不存在。");
        }

        if (ExportStateMachine.IsTerminal(job.Status))
        {
            return ExportOperationResult.Failed(
                ExportOperationOutcome.InvalidState,
                ExportErrorCodes.InvalidState,
                $"导出任务当前状态 {job.Status} 不允许取消。");
        }

        _reservations.Release(jobId);
        var cancelled = job with
        {
            Status = ExportJobStatus.Cancelled,
            FinishedAt = _timeProvider.GetUtcNow(),
            ErrorCode = "EXPORT_CANCELLED",
            ErrorMessage = "导出任务已取消。",
        };
        await _jobStore.UpdateJobAsync(cancelled, cancellationToken).ConfigureAwait(false);
        await AuditAsync(NormalizeActor(actor), ExportAuditActions.ExportCancelled, jobId, AuditOutcome.Success, cancellationToken)
            .ConfigureAwait(false);
        return ExportOperationResult.Succeeded(ToSummary(cancelled));
    }

    public async Task<ExportOperationResult> RetryAsync(
        Guid jobId,
        string actor,
        bool includeFailed,
        CancellationToken cancellationToken)
    {
        var job = await _jobStore.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return ExportOperationResult.Failed(
                ExportOperationOutcome.NotFound,
                ExportErrorCodes.JobNotFound,
                "导出任务不存在。");
        }

        switch (job.Status)
        {
            case ExportJobStatus.Completed:
            case ExportJobStatus.Cancelled:
            case ExportJobStatus.Rejected:
                return ExportOperationResult.Failed(
                    ExportOperationOutcome.InvalidState,
                    ExportErrorCodes.InvalidState,
                    $"导出任务当前状态 {job.Status} 不允许重试。");
            case ExportJobStatus.Failed or ExportJobStatus.PartialFailed:
                if (!includeFailed)
                {
                    return ExportOperationResult.Failed(
                        ExportOperationOutcome.InvalidState,
                        ExportErrorCodes.InvalidState,
                        "未选择重试失败项。");
                }

                var items = await _jobStore.ListItemsAsync(jobId, cancellationToken).ConfigureAwait(false);
                var retryable = items
                    .Where(item => item.Status is ExportItemStatus.Failed or ExportItemStatus.Blocked)
                    .ToArray();
                if (retryable.Length == 0)
                {
                    return ExportOperationResult.Failed(
                        ExportOperationOutcome.InvalidState,
                        ExportErrorCodes.InvalidState,
                        "导出任务没有可重试的失败项。");
                }

                foreach (var item in retryable)
                {
                    var reset = item with
                    {
                        Status = ExportItemStatus.Pending,
                        OutputPath = string.Empty,
                        OutputSopInstanceUid = string.Empty,
                        ErrorCode = null,
                        ErrorMessage = null,
                        ValidationResult = null,
                        BurnedInRisk = false,
                        Checksum = null,
                    };
                    await _jobStore.UpdateItemAsync(reset, cancellationToken).ConfigureAwait(false);
                }

                job = job with
                {
                    Status = ExportJobStatus.Queued,
                    ErrorCode = null,
                    ErrorMessage = null,
                    FinishedAt = null,
                };
                await _jobStore.UpdateJobAsync(job, cancellationToken).ConfigureAwait(false);
                break;
            default:
                break;
        }

        var finished = await RunInternalAsync(jobId, cancellationToken).ConfigureAwait(false);
        return finished is null
            ? ExportOperationResult.Failed(ExportOperationOutcome.NotFound, ExportErrorCodes.JobNotFound, "导出任务不存在。")
            : ExportOperationResult.Succeeded(ToSummary(finished));
    }

    public async Task<IReadOnlyList<ExportJobSummary>> ListAsync(CancellationToken cancellationToken)
    {
        var jobs = await _jobStore.ListJobsAsync(cancellationToken).ConfigureAwait(false);
        return jobs.Select(ToSummary).ToArray();
    }

    public async Task<ExportJobSummary?> GetAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await _jobStore.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        return job is null ? null : ToSummary(job);
    }

    public async Task<IReadOnlyList<ExportItemSummary>> ListItemsAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var items = await _jobStore.ListItemsAsync(jobId, cancellationToken).ConfigureAwait(false);
        return items.Select(item => new ExportItemSummary(
            item.Id,
            item.ExportJobId,
            item.ObjectId,
            item.OutputPath,
            item.OutputSopInstanceUid,
            item.Status,
            item.ErrorCode,
            item.ErrorMessage,
            item.BurnedInRisk,
            item.Checksum)).ToArray();
    }

    public async Task<ExportDownloadResult?> GetManifestAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await _jobStore.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null || !IsDeliverable(job.Status))
        {
            return null;
        }

        var path = Path.Combine(ResolveJobDirectory(job), "package", ExportPackageBuilder.ManifestFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return new ExportDownloadResult(
            ExportPackageBuilder.ManifestFileName,
            "text/csv; charset=utf-8",
            bytes);
    }

    public async Task<ExportDownloadResult?> GetReportAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await _jobStore.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null || !IsDeliverable(job.Status))
        {
            return null;
        }

        var path = Path.Combine(ResolveJobDirectory(job), "package", ExportPackageBuilder.ReportFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return new ExportDownloadResult(
            ExportPackageBuilder.ReportFileName,
            "application/json; charset=utf-8",
            bytes);
    }

    public async Task<ExportDownloadResult?> GetPackageAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await _jobStore.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null || !IsDeliverable(job.Status))
        {
            return null;
        }

        var packageDirectory = Path.Combine(ResolveJobDirectory(job), "package");
        if (!Directory.Exists(packageDirectory))
        {
            return null;
        }

        var items = await _jobStore.ListItemsAsync(jobId, cancellationToken).ConfigureAwait(false);
        var relativePaths = items
            .Where(item => item.Status == ExportItemStatus.Exported && !string.IsNullOrWhiteSpace(item.OutputPath))
            .Select(item => item.OutputPath)
            .ToArray();
        var bytes = ExportPackageBuilder.BuildPackageZip(packageDirectory, relativePaths);
        return new ExportDownloadResult($"export-{jobId:D}.zip", "application/zip", bytes);
    }

    public async Task<ExportOperationResult> ApproveBurnedInOverrideAsync(
        Guid jobId,
        string actor,
        string role,
        bool confirm,
        CancellationToken cancellationToken)
    {
        var approval = await _overrideService
            .ApproveAsync(jobId, actor, role, confirm, cancellationToken)
            .ConfigureAwait(false);
        if (!approval.Success)
        {
            var outcome = approval.ErrorCode == ExportErrorCodes.JobNotFound
                ? ExportOperationOutcome.NotFound
                : ExportOperationOutcome.InvalidState;
            return ExportOperationResult.Failed(
                outcome,
                approval.ErrorCode ?? ExportErrorCodes.BurnedInOverrideNotAllowed,
                approval.ErrorMessage ?? "烧录高风险放行被拒绝。");
        }

        var job = await _jobStore.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return ExportOperationResult.Failed(
                ExportOperationOutcome.NotFound,
                ExportErrorCodes.JobNotFound,
                "导出任务不存在。");
        }

        var items = await _jobStore.ListItemsAsync(jobId, cancellationToken).ConfigureAwait(false);
        foreach (var item in items.Where(candidate =>
                     candidate.Status == ExportItemStatus.Blocked
                     || (candidate.Status == ExportItemStatus.Failed
                         && candidate.ErrorCode == DeidentificationValidationErrorCodes.BurnedInBlocked)))
        {
            var reset = item with
            {
                Status = ExportItemStatus.Pending,
                OutputPath = string.Empty,
                OutputSopInstanceUid = string.Empty,
                ErrorCode = null,
                ErrorMessage = null,
                ValidationResult = null,
                BurnedInRisk = false,
                Checksum = null,
            };
            await _jobStore.UpdateItemAsync(reset, cancellationToken).ConfigureAwait(false);
        }

        job = job with
        {
            Status = ExportJobStatus.Queued,
            ErrorCode = null,
            ErrorMessage = null,
            FinishedAt = null,
        };
        await _jobStore.UpdateJobAsync(job, cancellationToken).ConfigureAwait(false);

        var finished = await RunInternalAsync(jobId, cancellationToken).ConfigureAwait(false);
        return finished is null
            ? ExportOperationResult.Failed(ExportOperationOutcome.NotFound, ExportErrorCodes.JobNotFound, "导出任务不存在。")
            : ExportOperationResult.Succeeded(ToSummary(finished));
    }

    private async Task<ExportJobRecord?> RunInternalAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await _jobStore.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null || ExportStateMachine.IsTerminal(job.Status))
        {
            return job;
        }

        var profileDefinition = await _profileService.GetAsync(job.ProfileId, cancellationToken).ConfigureAwait(false);
        if (profileDefinition is null)
        {
            return await FailJobAsync(job, ExportErrorCodes.ProfileNotFound, "匿名化 Profile 不存在。", cancellationToken)
                .ConfigureAwait(false);
        }

        ResolvedDeidentificationProfile profile;
        try
        {
            profile = DeidentificationProfileResolver.Resolve(profileDefinition, _ruleTables);
        }
        catch (RuleTableValidationException exception)
        {
            return await FailJobAsync(job, ExportErrorCodes.ProfileInvalid, exception.Message, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!string.Equals(profile.RuleSnapshotHash, job.ProfileSnapshotHash, StringComparison.OrdinalIgnoreCase))
        {
            return await FailJobAsync(
                job,
                ExportErrorCodes.ProfileInvalid,
                "Profile 规则快照哈希与导出任务不一致。",
                cancellationToken).ConfigureAwait(false);
        }

        var query = await _queryStore.GetAsync(job.QueryId, cancellationToken).ConfigureAwait(false);
        if (query is null)
        {
            return await FailJobAsync(job, ExportErrorCodes.QueryNotFound, "冻结的科研查询不存在。", cancellationToken)
                .ConfigureAwait(false);
        }

        byte[] jobKey;
        try
        {
            var masterKey = _keyProvider.GetMappingKey();
            jobKey = MappingEncryption.DeriveJobKey(masterKey, job.Id);
        }
        catch (Exception exception) when (exception is MappingKeyUnavailableException or MappingKeyPermissionException)
        {
            return await FailJobAsync(job, MappingErrorCodes.KeyUnavailable, exception.Message, cancellationToken)
                .ConfigureAwait(false);
        }

        var now = _timeProvider.GetUtcNow();
        if (ExportStateMachine.CanTransition(job.Status, ExportJobStatus.Running))
        {
            job = job with
            {
                Status = ExportJobStatus.Running,
                StartedAt = job.StartedAt ?? now,
                PausedAt = null,
                ErrorCode = null,
                ErrorMessage = null,
                FinishedAt = null,
            };
            await _jobStore.UpdateJobAsync(job, cancellationToken).ConfigureAwait(false);
        }
        else if (job.Status != ExportJobStatus.Running)
        {
            return job;
        }

        var capacity = _capacityProvider.Sample();
        if (capacity.State is ExportCapacityState.Critical or ExportCapacityState.Unavailable)
        {
            return await PauseJobAsync(
                job,
                ExportErrorCodes.StorageCritical,
                capacity.ErrorMessage ?? "导出区容量不足，任务暂停。",
                cancellationToken).ConfigureAwait(false);
        }

        if (!_reservations.IsReserved(job.Id)
            && !_reservations.TryReserve(job.Id, job.ReservedBytes, capacity, out var reserveError))
        {
            return await PauseJobAsync(
                job,
                reserveError ?? ExportErrorCodes.StorageCritical,
                "导出区容量不足以继续导出，任务暂停。",
                cancellationToken).ConfigureAwait(false);
        }

        var jobDirectory = ResolveJobDirectory(job);
        var stagingDirectory = Path.Combine(jobDirectory, "staging");
        var packageDirectory = Path.Combine(jobDirectory, "package");
        try
        {
            Directory.CreateDirectory(stagingDirectory);
            Directory.CreateDirectory(packageDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return await FailJobAsync(job, ExportErrorCodes.IoFailed, "创建导出目录失败。", cancellationToken)
                .ConfigureAwait(false);
        }

        IReadOnlyList<ResearchObjectFact> facts;
        try
        {
            facts = await _catalog.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return await FailJobAsync(job, ExportErrorCodes.IoFailed, "读取对象目录失败。", cancellationToken)
                .ConfigureAwait(false);
        }

        var factsById = facts.ToDictionary(fact => fact.ObjectId);
        var grant = BurnedInOverrideGrant.TryParse(job.BurnedInOverrideJson, job.Id);
        var items = await _jobStore.ListItemsAsync(job.Id, cancellationToken).ConfigureAwait(false);
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Status != ExportItemStatus.Pending)
            {
                continue;
            }

            capacity = _capacityProvider.Sample();
            if (capacity.State is ExportCapacityState.Critical or ExportCapacityState.Unavailable)
            {
                var counts = await PersistCountsAsync(job.Id, cancellationToken).ConfigureAwait(false);
                return await PauseJobAsync(
                    job with { ExportedObjects = counts.Exported, FailedObjects = counts.Failed },
                    ExportErrorCodes.PausedByStorageProtection,
                    capacity.ErrorMessage ?? "导出区容量不足，任务暂停。",
                    cancellationToken).ConfigureAwait(false);
            }

            factsById.TryGetValue(item.ObjectId, out var fact);
            ExportItemRecord updated;
            try
            {
                updated = await ProcessItemAsync(job, profile, item, fact, jobKey, grant, stagingDirectory, packageDirectory, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is MappingKeyUnavailableException or MappingKeyPermissionException)
            {
                return await FailJobAsync(job, MappingErrorCodes.KeyUnavailable, "映射表主密钥不可用。", cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                updated = item with
                {
                    Status = ExportItemStatus.Failed,
                    ErrorCode = ExportErrorCodes.IoFailed,
                    ErrorMessage = "导出项处理失败。",
                    ValidationResult = ExportPackageBuilder.SerializeValidationEnvelope(
                        new ExportValidationEnvelope(false, false, ExportErrorCodes.IoFailed, [ExportErrorCodes.IoFailed], null, null)),
                };
            }

            await _jobStore.UpdateItemAsync(updated, cancellationToken).ConfigureAwait(false);
        }

        var refreshedItems = await _jobStore.ListItemsAsync(job.Id, cancellationToken).ConfigureAwait(false);
        var exportedItems = refreshedItems.Where(item => item.Status == ExportItemStatus.Exported).ToArray();
        var exportedCount = exportedItems.Length;
        var failedCount = refreshedItems.Count - exportedCount;
        job = job with { ExportedObjects = exportedCount, FailedObjects = failedCount };

        var metadataList = new List<ExportItemMetadata>();
        foreach (var exported in exportedItems)
        {
            var envelope = ExportPackageBuilder.TryParseValidationEnvelope(exported.ValidationResult);
            if (envelope?.Metadata is null)
            {
                return await FailJobAsync(job, ExportErrorCodes.IoFailed, "导出项元数据缺失。", cancellationToken)
                    .ConfigureAwait(false);
            }

            metadataList.Add(envelope.Metadata);
        }

        var manifestText = ExportPackageBuilder.BuildManifestCsv(metadataList);
        var manifestBytes = Encoding.UTF8.GetBytes(manifestText);
        var manifestSha = ExportPackageBuilder.ComputeSha256Hex(manifestBytes);
        var packageSha = ExportPackageBuilder.ComputePackageSha256(metadataList);
        var completedAt = _timeProvider.GetUtcNow();
        var status = failedCount == 0
            ? ExportJobStatus.Completed
            : exportedCount > 0
                ? ExportJobStatus.PartialFailed
                : ExportJobStatus.Failed;
        var overrideGrant = grant is null
            ? null
            : new BurnedInOverrideGrantData(grant.Actor, grant.Role, grant.ApprovedAt);
        var currentJob = job;
        var reportText = ExportPackageBuilder.BuildReportJson(
            currentJob,
            profile,
            profile.Options,
            refreshedItems,
            metadataList.ToArray(),
            manifestSha,
            packageSha,
            completedAt,
            overrideGrant);

        var manifestFindings = _phiScanner.Scan(ExportPackageBuilder.ManifestFileName, manifestText);
        var reportFindings = _phiScanner.Scan(ExportPackageBuilder.ReportFileName, reportText);
        if (manifestFindings.Count > 0 || reportFindings.Count > 0)
        {
            var manifestPath = Path.Combine(packageDirectory, ExportPackageBuilder.ManifestFileName);
            var reportPath = Path.Combine(packageDirectory, ExportPackageBuilder.ReportFileName);
            DeleteIfExists(manifestPath);
            DeleteIfExists(reportPath);
            foreach (var exported in exportedItems)
            {
                await _jobStore.UpdateItemAsync(
                    exported with
                    {
                        Status = ExportItemStatus.Failed,
                        OutputPath = string.Empty,
                        OutputSopInstanceUid = string.Empty,
                        ErrorCode = ExportErrorCodes.PhiScanFailed,
                        ErrorMessage = "导出清单或报告未通过 PHI 扫描，已阻断交付。",
                        Checksum = null,
                    },
                    cancellationToken).ConfigureAwait(false);
            }

            try
            {
                if (Directory.Exists(packageDirectory))
                {
                    Directory.Delete(packageDirectory, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 交付目录删除失败不掩盖已触发的阻断状态。
            }

            var failedJob = job with
            {
                Status = ExportJobStatus.Failed,
                FinishedAt = completedAt,
                ErrorCode = ExportErrorCodes.PhiScanFailed,
                ErrorMessage = "导出清单或报告未通过 PHI 扫描，已阻断交付。",
                ExportedObjects = 0,
                FailedObjects = refreshedItems.Count,
                ManifestSha256 = null,
                PackageSha256 = null,
            };
            await _jobStore.UpdateJobAsync(failedJob, cancellationToken).ConfigureAwait(false);
            ReleaseReservation(job.Id);
            await AuditAsync("system", ExportAuditActions.ExportCompleted, job.Id, AuditOutcome.Failure, cancellationToken)
                .ConfigureAwait(false);
            return failedJob;
        }

        WriteTextAtomic(Path.Combine(packageDirectory, ExportPackageBuilder.ManifestFileName), manifestText);
        WriteTextAtomic(Path.Combine(packageDirectory, ExportPackageBuilder.ReportFileName), reportText);

        var finalJob = job with
        {
            Status = status,
            FinishedAt = completedAt,
            ManifestSha256 = manifestSha,
            PackageSha256 = packageSha,
            ErrorCode = status == ExportJobStatus.Failed
                ? refreshedItems.FirstOrDefault(item => item.ErrorCode is not null)?.ErrorCode ?? "EXPORT_FAILED"
                : null,
            ErrorMessage = status == ExportJobStatus.Completed ? null : "部分或全部导出项失败。",
        };
        await _jobStore.UpdateJobAsync(finalJob, cancellationToken).ConfigureAwait(false);
        ReleaseReservation(job.Id);
        await AuditAsync(
            "system",
            ExportAuditActions.ExportCompleted,
            job.Id,
            status == ExportJobStatus.Completed ? AuditOutcome.Success : AuditOutcome.Failure,
            cancellationToken).ConfigureAwait(false);
        return finalJob;
    }

    private async Task<ExportItemRecord> ProcessItemAsync(
        ExportJobRecord job,
        ResolvedDeidentificationProfile profile,
        ExportItemRecord item,
        ResearchObjectFact? fact,
        byte[] jobKey,
        BurnedInOverrideGrant? grant,
        string stagingDirectory,
        string packageDirectory,
        CancellationToken cancellationToken)
    {
        if (fact is null
            || fact.LocalStorageStatus != LocalStorageStatus.Persisted)
        {
            return FailItem(item, ExportErrorCodes.SourceObjectMissing, "源对象不存在或未处于 Persisted 状态。");
        }

        var dataRoot = Path.GetFullPath(_gatewayOptions.DataRootPath);
        var sourcePath = Path.GetFullPath(Path.Combine(dataRoot, fact.FilePath));
        if (!sourcePath.StartsWith(dataRoot, StringComparison.Ordinal))
        {
            return FailItem(item, ExportErrorCodes.SourceFileMissing, "源对象路径非法。");
        }

        if (!File.Exists(sourcePath))
        {
            return FailItem(item, ExportErrorCodes.SourceFileMissing, "源文件缺失。");
        }

        DeidentificationCanary canary;
        try
        {
            using var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var sourceFile = DicomFile.Open(stream, FileReadOption.ReadAll);
            canary = CanaryBuilder.FromDataset(sourceFile.Dataset);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return FailItem(item, DeidentificationValidationErrorCodes.FileInvalid, "源 DICOM 文件无法解析。");
        }

        var stagingPath = Path.Combine(stagingDirectory, $"{item.ObjectId:D}.dcm");
        DeleteIfExists(stagingPath);

        DeidentificationPipelineResult pipelineResult;
        try
        {
            pipelineResult = await _pipeline.ExecuteAsync(
                new DeidentificationPipelineRequest(sourcePath, stagingPath, job.Id, profile, jobKey),
                cancellationToken).ConfigureAwait(false);
        }
        catch (DeidentificationException exception)
        {
            return FailItem(item, exception.ErrorCode, exception.Message);
        }

        var validation = await _validator.ValidateAsync(
            stagingPath,
            new DeidentificationValidationRequest(job.Id, profile, canary, grant),
            cancellationToken).ConfigureAwait(false);

        if (!validation.Passed)
        {
            DeleteIfExists(stagingPath);
            var blocked = validation.ErrorCode == DeidentificationValidationErrorCodes.BurnedInBlocked;
            var envelope = new ExportValidationEnvelope(
                false,
                validation.BurnedInRisk,
                validation.ErrorCode,
                validation.Findings,
                null,
                null);
            return item with
            {
                Status = blocked ? ExportItemStatus.Blocked : ExportItemStatus.Failed,
                ErrorCode = validation.ErrorCode,
                ErrorMessage = validation.ErrorMessage,
                ValidationResult = ExportPackageBuilder.SerializeValidationEnvelope(envelope),
                BurnedInRisk = validation.BurnedInRisk,
                OutputPath = string.Empty,
                OutputSopInstanceUid = string.Empty,
                Checksum = null,
            };
        }

        var anonSop = string.IsNullOrWhiteSpace(validation.AnonSopUid)
            ? pipelineResult.AnonSopInstanceUid
            : validation.AnonSopUid!;
        var relativePath = $"{ExportPackageBuilder.FilesDirectoryName}/{anonSop}.dcm";
        var destinationPath = Path.Combine(packageDirectory, ExportPackageBuilder.FilesDirectoryName, $"{anonSop}.dcm");
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        File.Move(stagingPath, destinationPath, overwrite: true);
        var size = new FileInfo(destinationPath).Length;
        var metadata = new ExportItemMetadata(
            pipelineResult.AnonPatientKey,
            validation.AnonStudyUid ?? pipelineResult.AnonStudyUid,
            validation.AnonSeriesUid ?? pipelineResult.AnonSeriesUid,
            anonSop,
            validation.Modality ?? pipelineResult.Modality,
            validation.BodyPartExamined ?? pipelineResult.BodyPartExamined,
            validation.ShiftedStudyDate ?? pipelineResult.ShiftedStudyDate,
            relativePath,
            size,
            validation.Sha256);
        var passedEnvelope = new ExportValidationEnvelope(
            true,
            validation.BurnedInRisk,
            null,
            validation.Findings,
            validation.Sha256,
            metadata);
        return item with
        {
            Status = ExportItemStatus.Exported,
            OutputPath = relativePath,
            OutputSopInstanceUid = anonSop,
            ErrorCode = null,
            ErrorMessage = null,
            ValidationResult = ExportPackageBuilder.SerializeValidationEnvelope(passedEnvelope),
            BurnedInRisk = validation.BurnedInRisk,
            Checksum = validation.Sha256,
        };
    }

    private static ExportItemRecord FailItem(ExportItemRecord item, string errorCode, string errorMessage)
    {
        var envelope = new ExportValidationEnvelope(false, false, errorCode, [errorCode], null, null);
        return item with
        {
            Status = ExportItemStatus.Failed,
            ErrorCode = errorCode,
            ErrorMessage = errorMessage,
            ValidationResult = ExportPackageBuilder.SerializeValidationEnvelope(envelope),
            BurnedInRisk = false,
            OutputPath = string.Empty,
            OutputSopInstanceUid = string.Empty,
            Checksum = null,
        };
    }

    private async Task<(int Exported, int Failed)> PersistCountsAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var items = await _jobStore.ListItemsAsync(jobId, cancellationToken).ConfigureAwait(false);
        var exported = items.Count(item => item.Status == ExportItemStatus.Exported);
        return (exported, items.Count - exported);
    }

    private async Task<ExportJobRecord> PauseJobAsync(
        ExportJobRecord job,
        string errorCode,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        var paused = job with
        {
            Status = ExportJobStatus.PausedByStorageProtection,
            PausedAt = _timeProvider.GetUtcNow(),
            ErrorCode = errorCode,
            ErrorMessage = errorMessage,
        };
        await _jobStore.UpdateJobAsync(paused, cancellationToken).ConfigureAwait(false);
        return paused;
    }

    private async Task<ExportJobRecord> FailJobAsync(
        ExportJobRecord job,
        string errorCode,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        var failed = job with
        {
            Status = ExportJobStatus.Failed,
            FinishedAt = _timeProvider.GetUtcNow(),
            ErrorCode = errorCode,
            ErrorMessage = errorMessage,
        };
        await _jobStore.UpdateJobAsync(failed, cancellationToken).ConfigureAwait(false);
        ReleaseReservation(job.Id);
        await AuditAsync("system", ExportAuditActions.ExportCompleted, job.Id, AuditOutcome.Failure, cancellationToken)
            .ConfigureAwait(false);
        return failed;
    }

    private void ReleaseReservation(Guid jobId) => _reservations.Release(jobId);

    private async Task<DeidentificationProfileDefinition?> ResolveProfileForCreateAsync(
        ExportCreateRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ProfileId is not null)
        {
            return await _profileService.GetAsync(request.ProfileId.Value, cancellationToken).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(request.ProfileName))
        {
            var profiles = await _profileService.ListAsync(cancellationToken).ConfigureAwait(false);
            return profiles
                .Where(profile => string.Equals(profile.Name, request.ProfileName.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(profile => profile.Version)
                .FirstOrDefault();
        }

        return await _profileService.EnsureDefaultProfileAsync(cancellationToken).ConfigureAwait(false);
    }

    private string BuildDestinationRelativePath(Guid jobId)
    {
        var relative = _options.ExportRelativePath.Replace('\\', '/').Trim('/');
        return $"{relative}/jobs/{jobId:D}";
    }

    private string ResolveJobDirectory(ExportJobRecord job)
    {
        var dataRoot = Path.GetFullPath(_gatewayOptions.DataRootPath);
        var exportRoot = Path.GetFullPath(Path.Combine(dataRoot, _options.ExportRelativePath));
        var directory = Path.GetFullPath(Path.Combine(dataRoot, job.DestinationPath));
        if (!directory.StartsWith(exportRoot, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("导出目录不在导出区根目录内。");
        }

        return directory;
    }

    private static bool IsDeliverable(ExportJobStatus status)
        => status is ExportJobStatus.Completed or ExportJobStatus.PartialFailed or ExportJobStatus.Failed;

    private async Task AuditAsync(
        string actor,
        string action,
        Guid jobId,
        AuditOutcome outcome,
        CancellationToken cancellationToken)
    {
        await _auditWriter.WriteAsync(
            new AuditEntry(actor, action, $"export_job:{jobId:D}", _timeProvider.GetUtcNow(), outcome),
            cancellationToken).ConfigureAwait(false);
    }

    private static void WriteTextAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, content, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    private static void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // 清理暂存文件失败不阻断后续错误结果记录。
        }
    }

    private static string NormalizeActor(string? actor)
        => string.IsNullOrWhiteSpace(actor) ? "unknown" : actor.Trim();

    public static ExportJobSummary ToSummary(ExportJobRecord job)
        => new(
            job.Id,
            job.QueryId,
            job.ProfileId,
            job.ProfileSnapshotHash,
            job.Status,
            job.DestinationPath,
            job.TotalObjects,
            job.ExportedObjects,
            job.FailedObjects,
            job.ReservedBytes,
            job.ManifestSha256,
            job.PackageSha256,
            job.StartedAt,
            job.FinishedAt,
            job.PausedAt,
            job.CreatedBy,
            job.CreatedAt,
            job.ErrorCode,
            job.ErrorMessage,
            BurnedInOverrideGrant.TryParse(job.BurnedInOverrideJson, job.Id) is not null);
}
