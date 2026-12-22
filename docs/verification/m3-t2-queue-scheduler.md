# M3-T2 验证记录：Queue Scheduler 队列调度器

- **日期：** 2026-12-22
- **任务：** [M3-T2](../M3里程碑开发任务计划.md)（原子领取、心跳续租、租约过期回收、多 Worker 循环调度）
- **版本：** 0.3（进行中）

## 实现摘要

| 项 | 内容 |
|---|---|
| 配置 | `Core/Configuration/DeliveryOptions.cs`：Section `Delivery`，默认 `WorkerCount=2`、`LeaseDurationSeconds=60`、`LeaseRenewSeconds=20`；`DeliveryOptionsValidator.cs`：`MaxWorkerCount=16`，校验 WorkerCount ∈ [1,16]、租约时长 > 0、续租间隔 > 0 且小于租约时长；`Infrastructure/Hosting/GatewayHostConfiguration.cs` 新增 `BindDeliveryOptions`；`WorkerHost/appsettings.json` 新增 `Delivery` 节 |
| 租约契约 | `Core/Contracts/JobLeaseContracts.cs`：`JobLeaseLimits`（租约持有者/操作者最大 200 字符）、`JobLeaseClaim`、`IJobLeaseStore`（`TryClaimNextAsync`、`TryRenewAsync`、`ReclaimExpiredAsync`） |
| 调度器 | `Jobs/QueueScheduler.cs`：`QueueSchedulerOptions`（默认值同 Delivery 配置，`PollInterval=2s`，`Validate()` 校验 WorkerCount/租约/续租/轮询间隔）、`QueueWorkerIdentity`（实例 ID `{MachineName}:{ProcessId}:{Guid:N}`；Worker ID `{instanceId}:w{index}`，总长截断至 200）、`QueueScheduler`（注入 `IJobLeaseStore` 与 `TimeProvider`；`TryClaimNextAsync`、`TryRenewAsync`（新到期时间 = 当前时间 + 租约时长）、`ReclaimExpiredAsync`（操作者固定 `QUEUE_SCHEDULER`）、`IsLeaseExpired`（`now >= ExpiresAt` 判定过期）） |
| 租约持久化 | `Persistence/JobLeaseStore.cs`：PostgreSQL 领取使用原始 SQL `FOR UPDATE SKIP LOCKED` 原子选出一条 `Pending/RetryWait` 且 `next_retry_at IS NULL OR next_retry_at <= @now` 且租约为空/已过期且存在 `dicom_object` 的任务（按 `id` 排序取 1），同事务更新为 `InProgress`、写入 `lease_owner`/`lease_expires_at`/`status_changed_at`、清空 `next_retry_at`/`last_error_code`/`last_error_message`，并写入 `TRANSFER_JOB_CLAIMED` 审计；无对象则回滚返回 `null`。续租使用 `ExecuteUpdateAsync` 条件更新（`Id + Status=InProgress + LeaseOwner + LeaseExpiresAt > now`），仅更新 `lease_expires_at`。过期回收单条 `UPDATE ... WHERE status='InProgress' AND (lease_expires_at IS NULL OR lease_expires_at <= @now) RETURNING id`，按任务写 `TRANSFER_JOB_LEASE_EXPIRED` 审计（操作者 `QUEUE_SCHEDULER`），状态置回 `Pending`、清空租约与错误/下次重试字段、保留 `attempts` 且不新增尝试记录。非 Npgsql（单测 InMemory）提供语义等价的跟踪实体回退路径 |
| 投递处理拆分 | `Delivery/TransferDeliveryProcessor.cs`：拆分 `ProcessClaimedAsync(TransferJobClaim, CancellationToken)` 供调度器在受租约保护的取消令牌下调用；`ProcessNextAsync` 领取后复用同一方法 |
| 调度宿主 | `WorkerHost/QueueSchedulerHostedService.cs`：启动时先执行一次过期回收，再启动 `WorkerCount` 个 Worker 循环（抢占领取→`ProcessClaimedAsync`→空轮询间隔 `PollInterval`）与独立回收循环（每 `LeaseRenewInterval` 扫描一次）；处理在途任务时每 `LeaseRenewInterval` 续租，续租返回 `false` 或异常时取消处理令牌；优雅停止捕获 `OperationCanceledException`；LoggerMessage EventId 3201–3208（`LogSchedulerStarted` 3201、`LogReclaimed` 3202、`LogReclaimFailed` 3203、`LogWorkerIterationFailed` 3204、`LogLeaseRenewed` 3205、`LogLeaseLost` 3206、`LogLeaseRenewFailed` 3207、`LogSchedulerStopped` 3208） |
| 依赖注入与宿主 | `WorkerHost/Program.cs`：绑定并注册 `DeliveryOptions`；注册 `IJobLeaseStore → JobLeaseStore`、`QueueSchedulerOptions`（由 `DeliveryOptions` 与 `DicomOptions.DeliveryPollIntervalSeconds` 组装）、`QueueScheduler`；删除旧 `TransferDeliveryHostedService.cs`，托管服务切换为 `QueueSchedulerHostedService` |
| 文档 | `docs/logging-and-error-codes.md` 更新标准日志字段、日志事件表、配置校验项与 `TRANSFER_JOB_CLAIMED`/`TRANSFER_JOB_LEASE_EXPIRED` 审计操作者语义 |

## 设计决策与偏差

1. **契约放置 `Core/Contracts/JobLeaseContracts.cs`**：仓库架构测试要求领域模块（`Jobs`/`Persistence`/`Delivery` 等）仅引用 Core；`Persistence` 与 `WorkerHost` 无法引用 `Jobs` 中的接口与 DTO，因此租约契约置于 Core；`QueueScheduler` 与选项/身份保留在 `Jobs`，EF 适配器在 `Persistence`。计划中的 `Jobs/IJobLeaseStore.cs` 合并至 Core 契约文件，与 M3-T1 的先例一致。
2. **领取与回收绕过 T1 迁移服务的事务边界**：T1 的 `TransferJobStore.ClaimNextAsync` 仍经 `ITransferJobTransitionService`（条件更新 + 尝试/审计），保留给 `ProcessNextAsync`/兼容调用；T2 的 `QueueScheduler` 通过 `IJobLeaseStore` 在单条事务内完成 `FOR UPDATE SKIP LOCKED` 领取与审计，避免多 Worker 并发领取同一任务。领取语义与 T1 状态机一致（`Pending/RetryWait → InProgress`，清空错误与下次重试，不递增 `attempts`），审计动作同为 `TRANSFER_JOB_CLAIMED`。多 Worker 路径由 `QueueSchedulerHostedService` 使用，不依赖 T1 的服务层条件更新重试循环。
3. **回收语义**：`InProgress` 且租约缺失或 `lease_expires_at <= now` 视为过期；回收置回 `Pending`（不是 `RetryWait`），清空 `next_retry_at`/错误摘要，使任务在下一次领取立即可用；`attempts` 不变、不写 `transfer_attempt`，与 T1 状态机 `InProgress → Pending`（理由 `LEASE_EXPIRED`）及“自动过期作废不增加尝试”的约定一致。
4. **非 Npgsql 回退**：单元测试环境使用 EF Core InMemory 且不支持 `FOR UPDATE SKIP LOCKED` 与原始 SQL；`JobLeaseStore` 通过 `IsNpgsql()` 分支提供跟踪实体回退，语义（筛选条件、排序、字段清理、审计、续租条件、回收边界）与 PostgreSQL 路径一致；真实并发不重复领取由 PostgreSQL 集成测试验证。
5. **`ProcessNextAsync` 保留旧路径**：`TransferDeliveryProcessor.ProcessNextAsync` 继续使用 `ITransferJobStore.ClaimNextAsync`，本任务只提取 `ProcessClaimedAsync` 供租约调度复用；M3-T3 迁移错误分类/退避/Dead Letter 时再统一评估旧路径，避免超出 T2 范围改动旧行为。
6. **续租与丢失租约**：续租严格以数据库条件更新结果为准（持有者匹配且租约未过期）；续租失败或异常时取消在途 `ProcessClaimedAsync`，任务保持 `InProgress` 直至租约到期后被回收循环置回 `Pending`；处理中的 `OperationCanceledException` 不写失败结果。
7. **时间精度**：PostgreSQL `timestamptz` 为微秒精度；`JobLeaseStore` 统一将传入时间转换为 UTC；集成测试对时间做微秒截断以避免断言抖动。

## 测试证据

### 单元测试（已执行）

命令：

```bash
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release
```

结果：`Passed: 1073, Failed: 0`（T1 基线 1000，本任务新增 73 个用例），本任务新增覆盖：

- `Configuration/DeliveryOptionsValidatorTests`：默认值通过、WorkerCount 0/负数/超上限、`LeaseDurationSeconds`/`LeaseRenewSeconds` 非正、续租间隔 ≥ 租约时长、多错误合并报告、空参数。
- `Configuration/GatewayHostConfigurationTests`：`BindDeliveryOptions` 缺省节使用默认值、配置绑定、非法配置错误含键名、空配置参数校验。
- `Configuration/EnvironmentConfigurationTests`：环境变量键清单同步 `Delivery__WorkerCount`/`Delivery__LeaseDurationSeconds`/`Delivery__LeaseRenewSeconds`；环境变量绑定成功与非法续租间隔报错。
- `Jobs/QueueSchedulerTests`：`QueueSchedulerOptions` 默认值、WorkerCount/间隔校验、续租间隔必须小于租约时长；构造参数与非法选项校验；属性透传；`TryClaimNextAsync`/`TryRenewAsync`/`ReclaimExpiredAsync` 参数透传与“当前时间 + 租约时长”计算、回收操作者固定为 `QUEUE_SCHEDULER`；`IsLeaseExpired` 边界（到期前 `false`、恰好到期 `true`、过期后 `true`、空参数）；`QueueWorkerIdentity` 实例 ID 含机器名/进程号且唯一、Worker ID 序号后缀与并发索引唯一、超长前缀截断至 200 且保留 `:w{index}`、空实例与负索引校验。
- `Persistence/JobLeaseStoreTests`（EF Core InMemory）：空队列返回 `null`；领取 `Pending` 任务并校验返回字段、状态/租约/`status_changed_at`/清空 `next_retry_at`/错误字段、`attempts` 不变、`TRANSFER_JOB_CLAIMED` 审计字段；`RetryWait` 未到期跳过、到点领取、`next_retry_at` 为空可领取；`InProgress`（含租约过期）不参与领取；终态任务跳过；无 `dicom_object` 跳过且不落状态/审计；按 `job_id` 顺序领取；租约持有者空/超长校验；租约时长非正校验；续租仅匹配持有者且租约未过期（到期边界 `<= now` 失败）、租约缺失/状态非 `InProgress`/任务缺失返回 `false`、新到期时间不晚于当前时间报错；过期回收仅处理 `InProgress` 且租约缺失或到期（含恰好到期边界）、置回 `Pending` 并清空租约/错误/下次重试、`attempts` 保持不变、活跃租约不回收、按任务写入 `TRANSFER_JOB_LEASE_EXPIRED` 审计（操作者 `QUEUE_SCHEDULER`）、无过期任务返回空、操作者截断至 200、空操作者校验、回收后任务可被新 Worker 领取且 `attempts` 不增加。
- `Docs/RepositoryDocumentationTests`：更新的日志事件、配置校验与审计动作与源码常量/文档保持一致。

### 集成测试（已编写，本环境未执行）

- `tests/IntegrationTests/Persistence/JobLeasePersistenceTests`（PostgreSQL/Testcontainers）：
  - `ConcurrentWorkers_NeverClaimSameJobTwice`：4 个 Worker 并发领取 12 个 `Pending` 任务，断言共领取 12 次、任务 ID 去重后 12 个、每个任务恰好被领取一次，任务均为 `InProgress` 且租约/时间/错误字段符合预期，`TRANSFER_JOB_CLAIMED` 审计每个任务恰好一条。
  - `ReclaimExpiredAsync_ReclaimsPersistedLeases_PreservesAttempts_AndWritesAudit`：仅回收过期租约，字段清空、`attempts` 保持 2 不变、活跃租约不受影响、审计操作者 `QUEUE_SCHEDULER`、回收后新 Worker 可领取且 `attempts` 仍为 2。
  - `TryRenewAsync_OnlyExtendsActiveLeaseForOwningWorker`：非持有者续租失败；持有者在租约有效期内续租成功并延长；租约过期后续租失败且到期时间不变。
- `tests/IntegrationTests/EndToEnd/LeaseRecoveryIntegrationTests`（PostgreSQL/Testcontainers + WorkerHost 进程 + DCMTK `storescp`）：
  - `WorkerRestart_ReclaimsExpiredLease_AndDeliversJob`（REC-001）：预置崩溃 Worker 遗留在 `InProgress` 且租约已过期的任务（`attempts=1`）与有效 spool 文件；启动 WorkerHost 后断言启动回收将其置回 `Pending` 并写入 `TRANSFER_JOB_LEASE_EXPIRED` 审计，新 Worker 领取并投递成功，`C_STORE_DELIVERED` 审计存在、目标目录收到文件、最终 `attempts=2`、租约已清空。

未执行原因：当前执行环境无可用 Docker/PostgreSQL，Testcontainers 无法启动；不依赖 Docker 的集成测试（21 个）仍全部通过：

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
- 单元测试覆盖率（`dotnet test --collect:"XPlat Code Coverage"` + CoverageGate）：`ImagingFlow.Gateway.Jobs` 行 195/196（99.5%）、分支 121/130（93.1%）；`ImagingFlow.Gateway.Core` 行 600/613（97.9%）、分支 248/258（96.1%）；`ImagingFlow.Gateway.Delivery` 行 124/124（100.0%）、分支 34/38（89.5%），均满足核心模块 ≥90% 要求。`Persistence/JobLeaseStore.cs` 的 PostgreSQL 原始 SQL/`SKIP LOCKED` 分支由集成测试覆盖（本环境未执行）；全仓门禁仍存在 Infrastructure/Lifecycle/Persistence/Storage 等历史缺口，未在本任务扩大修改范围。

## 后续衔接

- M3-T3 在 `TransferDeliveryProcessor.ProcessClaimedAsync` 接入投递错误分类、退避与 `DeadLetter` 迁移，复用本任务租约取消令牌语义。
- M3-T4 提供人工重试/重放/取消经状态机迁移服务；M3-T5 增加目标节点 CRUD/启停/维护窗口，调度领取将在领取阶段过滤维护中的目标节点。
