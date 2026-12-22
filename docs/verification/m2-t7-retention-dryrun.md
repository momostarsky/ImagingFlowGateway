# M2-T7 验证记录：保留策略评估与清理 dry-run

- **日期：** 2026-12-22
- **任务：** [M2-T7](../M2里程碑开发任务计划.md)（保留判定唯一归属、dry-run、清理 API、容量规划文档）

## 实现摘要

| 项 | 内容 |
|---|---|
| 判定 DTO 与契约 | `Core/Contracts/CleanupContracts.cs`：`CleanupObjectFacts`、`ICleanupFactProvider`、`CleanupJobRecord`、`ICleanupJobRepository`、`RetentionDecisionKind`、`RetentionReasonCodes`、`RetentionDecision`、`CleanupCandidateEvaluation`、`CleanupDryRunResult`。因架构测试要求领域模块只能引用 Core，判定结果 DTO 置于 Core，评估/服务逻辑仍在 Lifecycle |
| 保留评估器 | `Lifecycle/RetentionEvaluator.cs`：纯函数按 3.5 顺序短路判定：`LOCAL_NOT_PERSISTED` → `TRANSFER_FAILED`/`TRANSFER_INCOMPLETE`（含无任务）→ `RETENTION_NOT_REACHED`（恰好 N 天视为到期）→ 无已验证副本时 `NO_VERIFIED_ARCHIVE` 或高风险 `HIGH_RISK_NO_ARCHIVE` → `CANDIDATE` |
| 候选计算 | `Lifecycle/CleanupCandidateCalculator.cs`：通过 `ICleanupFactProvider` 批量读取事实并逐条评估 |
| 事实读取 | `Persistence/CleanupFactStore.cs`：联合查询 `storage_object`、`dicom_object`、`transfer_job`、`archive_copy`；已验证副本为 `archive_copy(status=Verified, verified_at 非空)` 或存储对象 `ArchiveStatus ∈ {Archived, Verified}` 且 `ArchiveVerifiedAt` 非空 |
| dry-run 服务 | `Lifecycle/CleanupDryRunService.cs`：读取/播种策略→评估→写 `cleanup_job(mode=DryRun, status=Completed, deleted_count=0, candidate_count, candidate_bytes)`→写 `storage_protection_event(CleanupDryRun)`；不包含任何文件删除或 `storage_object` 更新逻辑，M2 不注册清理 Worker |
| 持久化适配 | `Persistence/CleanupJobStore.cs` 实现 `ICleanupJobRepository`（`CreateDryRunAsync`、`ListRecentAsync`），保留原有 `CreateAsync/GetAsync/ListAsync` |
| API | `Api/CleanupApiModels.cs`、`CleanupApiMapper.cs`、`ApiHost/Program.cs`：`GET /api/v1/cleanup/jobs`（默认 50、上限 200、非法 limit 返回 400）、`POST /api/v1/cleanup/dry-run`（返回 job 字段、高风险候选数与候选原因列表）；ApiHost 注册 Cleanup 服务与 `TimeProvider.System`，新增 Lifecycle 项目引用 |
| 文档 | 新增 `docs/storage-capacity-planning.md`（RAID/容量规划、阈值/预留/Emergency Reserve、保留与清理红线、dry-run 使用说明）；`docs/logging-and-error-codes.md` 补充事件/策略 API 说明 |

## 测试证据

命令：`dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release`

结果：`Passed: 923, Failed: 0`，T7 新增覆盖：

- `Lifecycle/RetentionEvaluatorTests`：未持久化、待转发/重试/取消/无任务、任一失败、未到期（含 `created_at` 缺失与未来时间）、恰好 N 天边界、N 天前 1 秒、无已验证副本且未启用高风险（LIFE-005）、高风险仅标记（`HIGH_RISK_NO_ARCHIVE`）、到期+已投递+已验证副本为候选。
- `Lifecycle/CleanupDryRunServiceTests`：混合 4 类对象 dry-run 仅 1 个候选、字节数正确、`deleted_count=0`、事件 `CleanupDryRun` 与 `deleted 0` 说明、文件仍存在；高风险策略下标记 `HighRiskCandidate` 且不删除；策略缺失时读取策略存储默认值。
- `Api/CleanupApiMapperTests`：job 映射、dry-run 候选与高风险计数映射、limit 默认/上限/非法值校验。
- `Persistence/StoragePolicyAndEventStoreTests`：InMemory 播种对象/任务/归档副本，验证 `CleanupFactStore` 事实组装（已验证副本、转发状态分组、缺失对象）。（使用 EF Core InMemory 代替 PostgreSQL，仅验证查询逻辑，不替代集成测试。）

## 待环境验证（集成）

以下依赖 PostgreSQL 的集成场景当前环境无 Docker 无法执行，已编写并编译通过（`tests/IntegrationTests/Api/StorageApiIntegrationTests.cs`）：

- `CleanupDryRunApi_EvaluatesRetentionWithoutDeletingFiles`：播种 4 类对象（到期+已投递+已验证副本 / 未完成转发 / 未到期 / 未归档）执行 `POST /api/v1/cleanup/dry-run`，断言候选数/字节、`deleted_count=0`、`cleanup_job` 与 `CleanupDryRun` 事件可查、磁盘文件与 `storage_object` 状态不变；再开启高风险策略二次 dry-run 断言高风险对象仅标记 `HighRiskCandidate` 且仍不删除；
- `StoragePoliciesApi_SeedsDefaultsValidatesAndAuditsUpdates`：`storage_policy` 缺失时默认值播种、更新持久化与审计；
- 需在具备 PostgreSQL/Docker 的 CI 或开发机执行并归档证据。
