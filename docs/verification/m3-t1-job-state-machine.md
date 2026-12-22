# M3-T1 验证记录：任务状态机与统一迁移服务

- **日期：** 2026-12-22
- **任务：** [M3-T1](../M3里程碑开发任务计划.md)（`transfer_job`/`transfer_attempt` 状态机、统一状态迁移服务、任务/路由实体迁移）
- **版本：** 0.3（进行中）

## 实现摘要

| 项 | 内容 |
|---|---|
| 状态枚举 | `Core/Domain/DomainEnums.cs`：`TransferJobStatus` 新增 `DeadLetter` |
| 迁移契约与理由码 | `Core/Contracts/JobContracts.cs`：`TransferJobTransitionErrors`（`JOB_NOT_FOUND`/`INVALID_STATE_TRANSITION`/`CONCURRENCY_CONFLICT`）、`TransferJobTransitionReasons`、`TransferJobAuditActions`、`TransferJobTransitionLimits`、迁移请求/快照/更新/结果 DTO、`ITransferJobTransitionService`、`ITransferJobTransitionStore` |
| 状态机 | `Jobs/TransferJobStateMachine.cs`：纯函数迁移矩阵；`Pending → InProgress/Cancelled`、`InProgress → Delivered/RetryWait/Failed/Unknown/DeadLetter/Pending`、`RetryWait → InProgress/Cancelled/DeadLetter`、`Unknown → RetryWait/Delivered/Failed`、`Failed → Pending`、`DeadLetter → Pending`；`Delivered`/`Cancelled` 为终态；`IsTerminal`、`GetAllowedTargets` |
| 迁移服务 | `Jobs/TransferJobTransitionService.cs`：读取快照 → 同状态幂等返回（不写尝试/审计）→ 状态机校验（非法返回 `INVALID_STATE_TRANSITION`）→ 构造条件更新（`ExpectedStatus` 为快照状态）→ 尝试记录/审计/时间戳字段；条件更新失败返回 `CONCURRENCY_CONFLICT`；错误码截断至 64 字符；注入 `TimeProvider` 便于确定性测试 |
| 持久化条件更新 | `Persistence/TransferJobTransitionStore.cs`：PostgreSQL 使用 `ExecuteUpdateAsync` 按 `Id + ExpectedStatus` 条件更新（受影响行数 0 → 冲突），同一事务内写 `transfer_attempt` 与 `audit_event`；非 Npgsql（单测 InMemory）采用跟踪实体状态比对等价路径；更新清空 `lease_owner`/`lease_expires_at`、刷新 `status_changed_at`；仅带尝试记录时 `attempts` 递增 |
| 任务存储改造 | `Persistence/TransferJobStore.cs`：领取与完成均改经 `ITransferJobTransitionService`，移除直接赋值 `Status`/手写尝试与审计；领取仅在迁移结果为 `Success` 时返回（`Idempotent`/`Conflict`/`InvalidState` 不重复领取），冲突时循环尝试下一候选（最多 8 次）；完成按目标状态映射理由码 |
| 实体与配置 | `Persistence/Entities/TransferJob.cs` 新增 `LeaseOwner`、`LeaseExpiresAt`、`LastErrorCode`、`LastErrorMessage`、`StatusChangedAt`、`CreatedAt`、`RouteRuleId`、`RouteSnapshotHash`；`Configurations/GatewayEntityConfigurations.cs` 映射列/长度（`lease_owner` 200、`last_error_code` 64、`route_snapshot_hash` 128）、`status_changed_at`/`created_at` 默认 `now()`、索引（`status,next_retry_at` 原有、`lease_expires_at`、`destination_id` 原有外键索引）；`CStorePersistence` 创建任务时写入 `created_at`/`status_changed_at` |
| 迁移 | `20261222020047_AddTransferJobStateMachine`：只向前兼容（仅 `AddColumn`/`CreateIndex`，无破坏性操作）；同步更新模型快照 |
| 依赖注入 | `WorkerHost/Program.cs` 注册 `ITransferJobTransitionStore → TransferJobTransitionStore`、`ITransferJobTransitionService → TransferJobTransitionService` |
| 文档 | `docs/logging-and-error-codes.md` 新增任务状态迁移矩阵、错误码、`DeadLetter` 语义与审计动作 |

## 设计决策与偏差

1. **契约放置 `Core/Contracts/JobContracts.cs`**：仓库架构测试要求领域模块仅引用 Core；`Persistence`/`WorkerHost` 无法引用 `Jobs` 中的接口与理由码常量，因此迁移契约、理由码与审计动作常量置于 Core；纯状态机与迁移编排实现保留在 `Jobs`，EF 条件更新适配器在 `Persistence`。计划中的 `Jobs/ITransferJobTransitionService.cs` 合并至 Core 契约文件。
2. **`transfer_attempt` 无需新增列**：现有 `job_id`/`started_at`/`ended_at`/`result`/`error_code`/`error_message` 已覆盖尝试历史；本任务只扩展 `transfer_job` 字段。
3. **重复迁移语义**：目标状态等于当前状态时返回 `Idempotent`（`Succeeded = true`），不重复写 `transfer_attempt`/`audit_event`、不递增 `attempts`；状态已并发变化导致条件更新失败返回 `Conflict`（错误码 `CONCURRENCY_CONFLICT`），不修改任何行。终态（`Delivered`/`Cancelled`）向其他状态迁移返回 `INVALID_STATE_TRANSITION`。
4. **领取实现**：T1 领取通过条件迁移 `Pending/RetryWait → InProgress` 保证多 Worker 不重复领取（不再持有原 `FOR UPDATE SKIP LOCKED` 事务）；租约写入、续租、过期回收与专用 `QueueScheduler` 由 M3-T2 按计划交付，本任务仅预留租约字段并在完成任务时清空。
5. **审计理由可追踪**：`audit_event` 表结构保持不变；`ReasonCode` 用于映射审计动作（`C_STORE_DELIVERED`、`C_STORE_DELIVERY_FAILED`、`TRANSFER_JOB_CLAIMED`、`TRANSFER_JOB_LEASE_EXPIRED`、`TRANSFER_JOB_RETRIED`、`TRANSFER_JOB_REPLAYED`、`TRANSFER_JOB_CANCELLED`、`TRANSFER_JOB_TRANSITIONED`）并在迁移结果中返回，便于测试与调用方判断；`C_STORE_DELIVERED`/`C_STORE_DELIVERY_FAILED` 与既有行为兼容。
6. **Dead Letter 语义**：`DeadLetter` 不删除源对象；仅允许人工重放到 `Pending`，`DLQ → Delivered/InProgress` 等均被拒绝；投递尝试进入 `DeadLetter` 时仍记录尝试与失败审计。

## 测试证据

### 单元测试（已执行）

命令：

```bash
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release
```

结果：`Passed: 1000, Failed: 0`，本任务新增覆盖：

- `Jobs/TransferJobStateMachineTests`：全量状态矩阵（8×8 逐对断言合法/非法）、终态判定、`GetAllowedTargets` 全状态匹配、`DeadLetter` 语义（仅重放到 `Pending`）。
- `Jobs/TransferJobTransitionServiceTests`：空请求/空理由/空操作者参数校验、`JOB_NOT_FOUND`、全部 16 个合法迁移成功、全部非法迁移（含终态与自迁移外的组合）返回 `INVALID_STATE_TRANSITION` 且不落更新、全部 8 个状态重复迁移幂等、条件更新失败返回 `CONCURRENCY_CONFLICT`、错误码截断与尝试时间填充、尝试错误详情优先、无尝试不递增 `attempts`、审计动作/结果映射全表、理由码与 `TimeProvider` 时间戳。
- `Persistence/TransferJobTransitionStoreTests`（EF Core InMemory）：快照读取/缺失、条件更新字段（状态/时间/尝试/重试时间/错误摘要/清空租约）、尝试与审计字段、无尝试不写尝试、状态不匹配回滚且不写尝试/审计、任务缺失、操作者与错误码截断、空更新参数校验。
- `Persistence/TransferJobStoreTests`：领取写入 `TRANSFER_JOB_CLAIMED` 审计；迁移结果非 `Success` 时不领取；完成成功/重试等待/Dead Letter 迁移；同状态重复完成幂等；非法迁移（如 `Pending → Delivered`）不修改状态且不写尝试/审计；未知任务忽略。
- `Persistence/GatewayDbContextModelTests`：`transfer_job` 新增列类型/长度、`lease_expires_at` 与 `destination_id` 索引、既有枚举字符串转换。
- `Docs/RepositoryDocumentationTests`：新增错误码与任务审计动作已在 `docs/logging-and-error-codes.md` 文档化且存在于源码。

### 集成测试（已编写，本环境未执行）

- `tests/IntegrationTests/Persistence/GatewayMigrationTests`：迁移数量更新为 3（含 `_AddTransferJobStateMachine`）、幂等与只向前兼容断言。
- `tests/IntegrationTests/Persistence/TransferJobTransitionPersistenceTests`：PostgreSQL 并发条件迁移同一任务仅一次成功且状态/尝试/审计一致；条件更新刷新字段并清空租约。

未执行原因：当前执行环境无可用 Docker/PostgreSQL，Testcontainers 无法启动；需在具备环境的 CI/开发机执行：

```bash
dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj --configuration Release
```

## 构建、格式与覆盖率

- `dotnet build ImagingFlowGateway.sln -c Release`：成功，0 warning / 0 error（`TreatWarningsAsErrors` 开启）。
- `dotnet format ImagingFlowGateway.sln --no-restore` 与 `--verify-no-changes`：通过。
- 单元测试覆盖率（`dotnet test --collect:"XPlat Code Coverage"` + CoverageGate）：`ImagingFlow.Gateway.Jobs` 行 134/135（99.3%）、分支 93/102（91.2%）；`ImagingFlow.Gateway.Core` 行 581/594（97.8%）、分支 234/244（95.9%），均满足核心模块 ≥90% 要求。`Persistence/TransferJobTransitionStore.cs` 的 PostgreSQL `ExecuteUpdateAsync` 分支由集成测试覆盖（本环境未执行）；全仓门禁仍存在 Infrastructure/Lifecycle/Persistence/Storage 等非本任务范围的历史缺口，未在 T1 扩大修改范围。

## 后续衔接

- M3-T2 在 `transfer_job` 租约字段与状态机基础上实现 `QueueScheduler` 原子领取/续租/过期回收（`LEASE_EXPIRED` 回收不增加 `attempts`）。
- M3-T3 在 `Delivery` 接入错误分类、退避与 `DeadLetter` 迁移；M3-T4 人工重试/重放经本迁移服务完成。
- M3-T5 写入 `route_rule_id` 与 `route_snapshot_hash` 冻结路由决策快照。
