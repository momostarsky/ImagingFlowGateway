# M3-T4 验证记录：人工操作、暂停恢复与启动 reconciliation

- **日期：** 2026-12-22
- **任务：** [M3-T4](../M3里程碑开发任务计划.md)（人工重试/取消/暂停/恢复、任务查询 API、启动 reconciliation 与崩溃恢复）
- **版本：** 0.3（进行中）

## 实现摘要

| 项 | 内容 |
|---|---|
| 操作契约与限制 | `Core/Contracts/JobOperationContracts.cs`（新）：`TransferJobOperationLimits`（`MaxActorLength=200`、`DefaultListLimit=50`、`MaxListLimit=200`）；`TransferJobPauseKeys`（前缀 `transfer_job.paused:`、值 `"true"`、`ForJob`/`TryParseJobId`）；`TransferJobOperationAuditActions`（`TRANSFER_JOB_PAUSED`/`TRANSFER_JOB_RESUMED`）；`TransferJobOperationErrorCodes`（`JOB_NOT_FOUND`/`JOB_INVALID_STATE`/`JOB_QUERY_INVALID`/`JOB_OPERATION_CONFLICT`）；`TransferJobOperationOutcome`；查询/列表/详情/尝试契约；`ITransferJobQueryService`、`ITransferJobOperations`、`ITransferJobPauseStore`、`TransferJobActorNormalizer`（去首尾空白、空抛 `ArgumentException`、截断 200） |
| 启动 reconciliation 契约 | `Core/Contracts/StartupReconciliationContracts.cs`（新）：`ISpoolScanReportProvider`/`ISpoolScanReportStore`、`StartupReconciliationReport`（`StartedAt`/`CompletedAt`/`ReclaimedJobIds`/`SpoolScan` 及汇总计数与 `HasSpoolFindings`）、`IStartupReconciliationService` |
| 人工操作服务 | `Jobs/TransferJobOperations.cs`（新）：重试（`Failed`/`DeadLetter → Pending`、`Unknown → RetryWait`，理由 `MANUAL_RETRY`，清空 `NextRetryAt`，不立即新增尝试/递增 `attempts`）、取消（仅 `Pending`/`RetryWait → Cancelled`，理由 `MANUAL_CANCEL`，成功后清理暂停键并重查详情）、暂停/恢复（经 `ITransferJobPauseStore`）；状态不允许返回 `InvalidState`/`JOB_INVALID_STATE`，不存在返回 `NotFound`，并发冲突返回 `Conflict`/`JOB_OPERATION_CONFLICT` |
| 暂停持久化 | `Persistence/JobPauseStore.cs`（新）：在 `system_setting` 以 `transfer_job.paused:{jobId:D}` = `"true"` 保存暂停标记，不新增/修改任务状态；仅 `Pending`/`RetryWait` 可暂停/恢复；重复暂停/恢复返回 `Idempotent` 不重复写审计；暂停/恢复同事务写 `audit_event`（Actor 为规范化主体、Resource `transfer_job:{id:D}`）；`ClearAsync` 仅在取消成功后清理键且不额外写审计 |
| 领取过滤 | `Persistence/TransferJobStore.cs`：`ClaimNextAsync` 加载 `transfer_job.paused:` 前缀键并排除已暂停任务，暂停任务不被领取；恢复后重新可领取 |
| 查询服务 | `Persistence/TransferJobQueryStore.cs`（新）：按 `status`/`destinationId`/`objectId` 过滤、分页（`limit`/`offset`）与排序，返回 `PagedResult`（`Items`/`TotalCount`）；详情聚合对象摘要、目标节点摘要、路由快照（`route_rule_id`/`route_snapshot_hash`）、暂停标记与按 `started_at` 升序的尝试历史 |
| 租约回收扩展 | `Persistence/JobLeaseStore.cs`：补充过期租约回收与租约相关持久化查询支持（`QUEUE_SCHEDULER`），供启动 reconciliation 复用 |
| reconciliation 服务与宿主 | `Jobs/StartupReconciliationService.cs`（新）：取 `startedAt` → `QueueScheduler.ReclaimExpiredAsync` → `ISpoolScanReportProvider.GetLatest()` → `completedAt`，组成 `StartupReconciliationReport`，不重复扫描/隔离/标记；`WorkerHost/SpoolScanReportStore.cs`（新）保存最近一次 M2 扫描报告；`WorkerHost/SpoolStartupHostedService.cs` 扫描后 `SetLatest`；`WorkerHost/StartupReconciliationHostedService.cs`（新）启动时执行并输出日志 3401/3402，异常记录 3403 并重新抛出；`WorkerHost/Program.cs` 注册顺序为 `SpoolStartupHostedService` → `StartupReconciliationHostedService` → `StorageMonitorService` → `DicomScpHostedService` → `QueueSchedulerHostedService` |
| 任务 API | `Api/JobApiModels.cs`、`Api/JobApiMapper.cs`（新）：`GET /api/v1/jobs`（`status` 仅接受枚举名称忽略大小写并拒绝纯数字、`destinationId`/`objectId` 非空 GUID、`limit` 1–200、`offset ≥ 0`，非法 400 `JOB_QUERY_INVALID`）、`GET /api/v1/jobs/{id}`（404 `JOB_NOT_FOUND`）、`POST /api/v1/jobs/{id}/retry|cancel|pause|resume`（200 `JobOperationResponse`，`outcome` 为 `Success`/`Idempotent`；404/409 错误映射；审计操作者取 `HttpContext.User.Identity?.Name`，空白回退 `API` 并规范化）；`ApiHost/Program.cs` 映射端点并引用 Jobs 项目 |
| 日志与文档 | 事件 3401（Summaries 汇总）、3402（存在 spool 发现项 Warning）、3403（失败 Error）；`docs/logging-and-error-codes.md` 补充标准字段、日志事件、暂停键与 reconciliation 语义、任务 API 与错误码、暂停/恢复审计动作 |

## 设计决策与偏差

1. **暂停不改状态**：遵循计划 Q1 推荐，任务级暂停使用 `system_setting` 键记录而非新增 `TransferJobStatus`；暂停/恢复不触发状态迁移与 `transfer_attempt`，仅写审计；列表/详情中的 `paused` 由键存在推导。取消成功清理暂停键，避免取消后残留。
2. **重试不立即生成尝试记录**：人工重试只把任务迁回可调度状态（`Pending`/`RetryWait`）并清空 `NextRetryAt`，`attempts` 不递增；下一次实际投递生成新 `transfer_attempt` 并递增 `attempts`，与 SEND-004 语义一致（E2E 集成测试覆盖）。
3. **reconciliation 仅任务级**：`StartupReconciliationService` 不直接调用 M2 扫描器，只读取 `SpoolScanReportStore` 最近报告并汇总；M2 启动扫描已标记的缺失对象只体现在报告的 `MissingObjectFiles` 与日志 3402 中，不再重复扫描、不再重复写 `Missing` 状态或 `StorageProtectionEvent`（REC-003 回归断言）。
4. **幂等与审计**：暂停/恢复重复调用返回 `Idempotent` 且不重复写审计；`GET /api/v1/jobs` 的 `status` 显式按枚举名称匹配，避免 `Enum.TryParse` 接受数字字符串。
5. **操作者来源**：当前 0.3 版本尚未接入认证（M4-T1 交付），API 从请求主体取名称，缺失时统一记录 `API`；服务层对空白操作者 fail-fast 抛出 `ArgumentException`。

## 测试证据

### 单元测试（已执行）

命令：

```bash
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release
```

结果：`Passed: 1263, Failed: 0`（T3 基线 1171，本任务新增 92 个用例）。新增/调整覆盖：

- `Jobs/TransferJobOperationsTests`：重试/取消/暂停/恢复的前置条件矩阵（`Pending`/`InProgress`/`RetryWait`/`Unknown`/`Failed`/`DeadLetter`/`Delivered`/`Cancelled`）、状态不允许返回 `InvalidState` 且不触发迁移/暂停存储、不存在返回 `NotFound`、并发冲突返回 `Conflict`、重复暂停/恢复幂等返回 `Idempotent`、取消成功后清理暂停键并重查详情、操作者空白拒绝与长度截断、`MANUAL_RETRY`/`MANUAL_CANCEL` 理由与清空 `NextRetryAt`。
- `Jobs/StartupReconciliationServiceTests`：`ReclaimedJobIds`/spool 报告汇总计数、无 spool 报告时计数为 0、`HasSpoolFindings` 判定、时间戳（`StartedAt`/`CompletedAt` 使用注入的 `TimeProvider`）、构造参数空校验、不重复调用扫描（仅取最近报告）。
- `Persistence/JobPauseStoreTests`：暂停写入键 `transfer_job.paused:{id:D}` 与值、暂停/恢复审计字段（Actor/Action/Resource/Outcome）、重复暂停/恢复幂等不重复审计、非 `Pending`/`RetryWait` 拒绝、任务不存在返回 `NotFound`、`ClearAsync` 清理键不写审计。
- `Persistence/TransferJobQueryStoreTests`：列表过滤（状态/目标/对象）、分页与排序、暂停标记推导、详情对象/目标/路由快照、尝试历史按 `StartedAt` 升序、缺失返回 null。
- `Persistence/TransferJobStoreTests`：已暂停任务不被 `ClaimNextAsync` 领取、恢复后可领取、其他可领取条件回归。
- `Persistence/JobLeaseStoreTests`：过期租约回收、未过期/已释放租约不回收、回收审计与任务字段更新。
- `Api/JobApiMapperTests`：查询参数解析（状态名称忽略大小写、拒绝数字/未知状态、非法 GUID、`limit` 1–200、`offset ≥ 0`、默认值）、响应映射（列表/详情/操作结果/错误响应字段）、`ResolveActor`（主体名称、空白回退 `API`、截断）。
- `Docs/RepositoryDocumentationTests`：文档与源码错误码/审计动作一致性回归。

### 集成测试（已编写，本环境未执行）

- `tests/IntegrationTests/Api/JobApiIntegrationTests`（PostgreSQL/Testcontainers + ApiHost 进程）：
  - `JobApi_QueriesFilterPaginateValidateAndReturnDetails`：播种节点/对象/多状态任务/尝试/暂停键，校验列表默认排序分页、`status`（忽略大小写与精确过滤）、`objectId` 过滤、`limit`/`offset` 分页、非法查询参数返回 400 `JOB_QUERY_INVALID`、详情对象/目标/路由/尝试升序与 `paused` 标记、缺失返回 404 `JOB_NOT_FOUND`。
  - `JobApi_OperationsEnforceStateAndAuditActorAndClearPause`：`Failed` 重试到 `Pending` 且不立即新增尝试、重复重试 409、`Unknown` 重试到 `RetryWait`、暂停写键并审计 `TRANSFER_JOB_PAUSED`、重复暂停 `Idempotent`、恢复清键并审计 `TRANSFER_JOB_RESUMED`、取消清理暂停键并审计 `TRANSFER_JOB_CANCELLED`、非法状态/终态操作 409、缺失 404。
- `tests/IntegrationTests/EndToEnd/JobReconciliationIntegrationTests`（PostgreSQL + WorkerHost 进程）：`WorkerStartup_ReportsReconciliation_AndDoesNotRepeatMissingObjectMarking`（REC-003 回归）：首次启动报告汇总过期租约回收与 spool 发现项（残留/孤儿隔离、缺失对象计数），DB 记录缺失对象 `Missing` 及 `StorageProtectionEvent`；随后杀死首个 WorkerHost 并用同一数据目录重启，验证报告不再重复回收/隔离，缺失对象保持 `Missing` 且事件数不增加。
- `tests/IntegrationTests/EndToEnd/JobOperationsE2eIntegrationTests`（PostgreSQL + WorkerHost/ApiHost 进程 + DCMTK `storescp`）：`WorkerHost_RespectsPause_AndManualRetryOfDeadLetterCreatesNewAttemptAndDelivers`（SEND-004）：已暂停任务不被领取；API 人工重试 `DeadLetter` 后生成新 `transfer_attempt` 并最终 `Delivered`；恢复已暂停任务后正常投递并清理暂停键，审计含 `TRANSFER_JOB_RETRIED`/`TRANSFER_JOB_RESUMED`/`C_STORE_DELIVERED`。
- `tests/IntegrationTests/EndToEnd/KillRecoveryIntegrationTests`（PostgreSQL + WorkerHost 进程 + DCMTK `storescp`）：`WorkerSigKillDuringDelivery_RestartedWorkerReclaimsLeaseAndDelivers`（REC-001）：投递中强制杀死 WorkerHost，租约过期后重启 WorkerHost 由启动 reconciliation 回收任务（`TRANSFER_JOB_LEASE_EXPIRED` 先于投递）并最终投递成功，尝试记录为单条成功。

未执行原因：当前执行环境无可用 Docker/PostgreSQL，Testcontainers 无法启动；上述 4 个文件共 5 个集成用例已随 Release 构建通过编译。不依赖 Docker 的集成测试仍全部通过：

```bash
dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~StorageRealDiskBudgetTests|FullyQualifiedName~NoFalseSuccessTests|FullyQualifiedName~CStoreProtocolIntegrationTests|FullyQualifiedName~DicomProtocolAcceptanceTests|FullyQualifiedName~DicomCompatibilityAndBidirectionalTests"
```

结果：`Passed: 21, Failed: 0`。完整集成测试需在具备 Docker 的 CI/开发机执行：

```bash
dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj --configuration Release
```

## 构建、格式与覆盖率

- `dotnet build ImagingFlowGateway.sln -c Release`：成功，0 warning / 0 error（`TreatWarningsAsErrors` 开启）。
- `dotnet format ImagingFlowGateway.sln --no-restore --verify-no-changes`：通过。
- 单元测试覆盖率（`dotnet test --collect:"XPlat Code Coverage"` + CoverageGate）：
  - `ImagingFlow.Gateway.Jobs` 行 331/333（99.4%）、分支 174/187（93.0%）PASS；
  - `ImagingFlow.Gateway.Core` 行 701/715（98.0%）、分支 280/294（95.2%）PASS；
  - `ImagingFlow.Gateway.Delivery` 行 307/314（97.8%）、分支 80/86（93.0%）PASS；
  - `ImagingFlow.Gateway.Api` 行 474/501（94.6%）、分支 101/108（93.5%）PASS；
  - 全仓门禁仍因既有模块历史缺口失败：`Persistence` 78.4%/73.8%、`Storage` 88.8%/77.2%、`Infrastructure` 89.2%、`Lifecycle` 分支 78.6%，Overall 90.6%/87.0%（均非本任务引入，未扩大修改范围）。

## 后续衔接

- M3-T5 完善 Routing Engine 默认规则、缺失值语义、优先级稳定排序、`/api/v1/routes` CRUD 与决策快照持久化；`NO_ROUTE` 改为持久化对象 + 标记 `NoRoute`（不隔离）并写入路由快照哈希。
- M3-T6 汇总端到端 DCMTK 目标、多目标部分失败、离线恢复、进程终止恢复与 Dead Letter 人工重试报告，交付 `docs/routing-operations.md` 与 `scripts/test/m3-e2e.sh`。
