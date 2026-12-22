# M3-T3 验证记录：Delivery Worker 错误分类、退避与 Dead Letter

- **日期：** 2026-12-22
- **任务：** [M3-T3](../M3里程碑开发任务计划.md)（错误分类、指数退避 + 抖动、最大尝试、UNKNOWN 与 Dead Letter）
- **版本：** 0.3（进行中）

## 实现摘要

| 项 | 内容 |
|---|---|
| 错误分类 | `Delivery/DeliveryErrorClassifier.cs`（命名空间 `ImagingFlow.Gateway.Delivery`，仅依赖 Core/BCL）：`DeliveryErrorCategory`（`Permanent`/`Retryable`/`Unknown`）；Permanent 集合含 `DESTINATION_UNAVAILABLE`、`OBJECT_NOT_FOUND`、`INVALID_OBJECT_PATH`、`OBJECT_FILE_MISSING`、`INVALID_REQUEST`、`INVALID_DICOM_FILE`、`UNSUPPORTED_SOP_CLASS`、`UNSUPPORTED_TRANSFER_SYNTAX`、`ASSOCIATION_REJECTED`；Retryable 集合含 `DELIVERY_TIMEOUT`、`DELIVERY_ERROR`、`NO_RESPONSE`；Unknown 集合含 `ASSOCIATION_ABORTED`、`DELIVERY_UNKNOWN`；样例如 `C_STORE_XXXX` 解析状态码；`ClassifyStatusCode`/`IsRetryableStatusCode` 判定 `0x0110`、`0x0213` 与 `0xA7xx`（高字节 `0xA7`）可重试，其余失败状态码为 Permanent；未识别、空或空白错误码返回 Unknown |
| 退避策略 | `Delivery/RetryPolicy.cs`：`min(Base * 2^(attempt-1), Max) * (1 ± Jitter)`，指数上限 30；随机源 `Func<double>?` 可注入（默认 `Random.Shared.NextDouble()`），输入 clamp 到 `[0,1]`；暴露 `ComputeBaseDelay`、`ComputeDelay`、`IsMaxAttemptsReached`、`HasAttemptsRemaining`；非法构造参数抛 `ArgumentOutOfRangeException`/`ArgumentNullException` |
| 投递处理 | `Delivery/TransferDeliveryProcessor.cs`：构造注入可选 `RetryPolicy`、`ITransferJobTransitionService`、`ILogger<TransferDeliveryProcessor>`；`Permanent` → `Failed`；`Retryable` 未达上限 → `RetryWait`（`NextRetryAt = now + delay`），达上限 → `DeadLetter`；`Unknown` 先 `CompleteAsync` 记录 `Unknown` + `TransferAttemptResult.Unknown`，再通过迁移服务迁至 `RetryWait`（理由 `UnknownRetry`、操作者 `WORKER`），Unknown 达上限迁至 `Failed`（理由 `MaxAttemptsExceeded`，状态机无 `Unknown → DeadLetter`）；未注入迁移服务时单步落库最终状态并避免重复递增 attempts；发送结果缺失错误码归一为 `DELIVERY_FAILED`（Unknown） |
| DICOM 发送侧 | `Dicom/DicomStatusMapper.cs` 新增 `AssociationAbortedErrorCode = "ASSOCIATION_ABORTED"`、`IsRetryableStatusCode(ushort)`（`IsRetryableStatus` 委托）；`Dicom/DicomStoreScu.cs` 捕获 `DicomAssociationAbortedException`，记录 Warning 日志并返回 `DicomStoreSendResult.Failed(false, "ASSOCIATION_ABORTED", message)` |
| 配置与宿主 | `Core/Configuration/DeliveryOptions.cs` 新增 `BaseRetryDelaySeconds=5`、`MaxRetryDelaySeconds=300`、`RetryJitterRatio=0.2`；`DeliveryOptionsValidator` 校验 Base > 0、Max > 0、Max ≥ Base、Jitter ∈ [0,1)；`Delivery/TransferDeliveryOptions.cs` 新增 `JitterRatio=0.2`；`WorkerHost/Program.cs` 组装选项并注册 `RetryPolicy` 单例；`WorkerHost/appsettings.json` 补齐 Delivery 重试配置；`Directory.Packages.props` 与 Delivery 项目新增 `Microsoft.Extensions.Logging.Abstractions` 10.0.16 |
| 日志 | `TransferDeliveryProcessor` LoggerMessage 3301（Unknown 结果：JobId/SopInstanceUid/Attempts/ErrorCode）、3302（DeadLetter：JobId/Attempts/ErrorCode）、3303（后续迁移失败：JobId/TargetStatus/ReasonCode/Outcome）；`DicomStoreScu` 新增 Association 中断 Warning 日志 |
| 文档 | `docs/logging-and-error-codes.md` 更新标准字段、日志事件、`ASSOCIATION_ABORTED`/`DELIVERY_UNKNOWN`/`DELIVERY_FAILED` 错误码、错误分类与退避策略表、发送侧可重试状态码（`0xA7xx` 资源组）、重试策略与配置校验项 |

## 设计决策与偏差

1. **错误分类不引用 Dicom 模块**：架构约束要求领域模块互不引用；`DeliveryErrorClassifier` 自行解析 `C_STORE_*` 的状态码重试判定，与 `DicomStatusMapper.IsRetryableStatusCode` 保持同一规则（`0x0110`、`0x0213`、`0xA7xx`），避免 Delivery → Dicom 依赖。
2. **Unknown 的两步迁移**：状态机允许 `InProgress → Unknown` 与 `Unknown → RetryWait/Failed`，但 `InProgress → Unknown` 迁移不携带投递尝试记录；为同时满足“记录 `TransferAttempt(Unknown)`”与“状态机驱动”，`TransferDeliveryProcessor` 先 `CompleteAsync` 写 `Unknown` 摘要与尝试，再调用 `ITransferJobTransitionService.TransitionAsync` 迁至 `RetryWait`（理由 `UnknownRetry`）或最终 `Failed`（理由 `MaxAttemptsExceeded`）。后续迁移失败时记录 3303 日志并由下一次租约回收/调度处理，已记录的 `Unknown` 结果不会丢失。
3. **未注入迁移服务的兼容路径**：部分旧单元测试直接构造处理器且未注入 `ITransferJobTransitionService`；此时单步落库最终状态（`RetryWait`/`Failed`）并记录一次尝试，保持不重复递增 attempts。生产 DI 路径已注册迁移服务。
4. **Unknown 达上限的终态选择**：状态机矩阵无 `Unknown → DeadLetter`；为不扩大 T1 状态机矩阵，Unknown 达到最大尝试次数时迁至 `Failed`（理由 `MaxAttemptsExceeded`）并保留错误码与尝试记录，人工重试（M3-T4）可覆盖。
5. **发送错误码缺失归一为 `DELIVERY_FAILED`**：分类器将 `DELIVERY_FAILED` 归为 Unknown，避免未知失败被误判为永久失败而丢弃至少一次投递机会。

## 测试证据

### 单元测试（已执行）

命令：

```bash
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release
```

结果：`Passed: 1171, Failed: 0`（T2 基线 1073，本任务新增 98 个用例），本任务新增/调整覆盖：

- `Delivery/DeliveryErrorClassifierTests`：全部 Permanent/Retryable/Unknown 错误码、大小写与首尾空白、`C_STORE_*` 各类状态码（`0110`/`0213`/`A700`~`A7FF` 与 `C000`/`A900`/非法十六进制）、`ClassifyStatusCode`/`IsRetryableStatusCode` 边界、空/空白/未知码返回 Unknown。
- `Delivery/RetryPolicyTests`：默认参数（5s/300s/0.2/5）、非法构造参数（Base/Max/Jitter/MaxAttempts 越界与 null 随机源）、退避序列与上限、抖动 ± 极值与确定性随机源、零抖动不调用随机源、随机源返回值 clamp、`IsMaxAttemptsReached`/`HasAttemptsRemaining` 边界。
- `Delivery/TransferDeliveryProcessorTests`：可重试失败未达上限进入 `RetryWait` 并设置 `NextRetryAt`；达到最大尝试次数进入 `DeadLetter`（原“达上限 Failed”断言按新语义调整）；永久错误直接 `Failed`；`C_STORE_*` 永久/可重试分流；`Unknown` 记录结果并迁至 `RetryWait`（含 SOP UID 日志字段 3301）；Unknown 达上限转 `Failed`（理由 `MaxAttemptsExceeded`）；未注入迁移服务的单步回退；发送错误码缺失归一 `DELIVERY_FAILED`；3302/3303 日志与迁移失败路径；`ComputeRetryDelay` 注入确定性策略。
- `Dicom/DicomStatusMapperTests`：`IsRetryableStatus` 新增 `A701`/`A702`/`A7FF`/`A800`；`IsRetryableStatusCode` 状态码分组。
- `Dicom/DicomStoreScuTests`：发送抛出 `DicomAssociationAbortedException` 时返回 `ASSOCIATION_ABORTED` 且不可重试标记为 `false`（按未知结果由分类器处理）。
- `Configuration/DeliveryOptionsValidatorTests`：Base/Max/Jitter 合法与非法组合（Base ≤ 0、Max ≤ 0、Max < Base、Jitter < 0 / ≥ 1）、空参数。
- `Configuration/GatewayHostConfigurationTests`：`BindDeliveryOptions` 新增重试配置默认值与配置值绑定。
- `Configuration/EnvironmentConfigurationTests`：环境变量表新增 `Delivery__BaseRetryDelaySeconds`、`Delivery__MaxRetryDelaySeconds`、`Delivery__RetryJitterRatio` 及绑定值。
- `Docs/RepositoryDocumentationTests`：日志事件、错误码与配置校验文档与源码常量一致。

### 集成测试（已编写，本环境未执行）

- `tests/IntegrationTests/EndToEnd/DeliveryRetryIntegrationTests`（PostgreSQL/Testcontainers + WorkerHost 进程 + DCMTK `storescp`）：
  - `OfflineDestination_EntersRetryWait_ThenRecoversAndDeliversAutomatically`（SEND-002/003）：目标端口离线时任务进入 `RetryWait`（`Attempts=1`、`NextRetryAt` 非空、错误码非空）；随后启动 `storescp`，任务自动重试并最终 `Delivered`（`Attempts=2`、`NextRetryAt`/错误码清空），尝试记录依次为 Failure/Success，审计含 `C_STORE_DELIVERY_FAILED` 与 `C_STORE_DELIVERED`，目标目录收到文件。
  - `RejectedAssociation_IsPermanentFailure_MovesDirectlyToFailed`：使用 `storescp --refuse` 拒绝 Association，任务经一次尝试直接进入 `Failed`（`Attempts=1`、错误码 `ASSOCIATION_REJECTED`、无 `NextRetryAt`），源 spool 文件保留。
  - `RetryableFailure_ReachingMaxAttempts_MovesToDeadLetter_AndKeepsSourceObject`（SEND-004）：`Dicom__DeliveryMaxAttempts=2` 且目标离线，任务达上限进入 `DeadLetter`（`Attempts=2`），两次尝试均为 Failure，源 spool 文件存在且 SHA-256 不变，`dicom_object`/`storage_object` 记录保留，审计包含两次投递失败记录。

未执行原因：当前执行环境无可用 Docker/PostgreSQL，Testcontainers 无法启动；不依赖 Docker 的集成测试仍全部通过：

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
- 单元测试覆盖率（`dotnet test --collect:"XPlat Code Coverage"` + CoverageGate）：`ImagingFlow.Gateway.Delivery` 行 307/314（97.8%）、分支 80/86（93.0%）；`ImagingFlow.Gateway.Dicom` 行 959/992（96.7%）、分支 437/466（93.8%）；`ImagingFlow.Gateway.Core` 行 611/624（97.9%）、分支 260/270（96.3%）；`ImagingFlow.Gateway.Jobs` 行 195/196（99.5%）、分支 121/130（93.1%），均满足核心模块 ≥90% 要求。全仓门禁仍存在 Infrastructure/Lifecycle/Persistence/Storage 等历史缺口，未在本任务扩大修改范围。

## 后续衔接

- M3-T4 基于 `DeadLetter`/`Failed`/`Unknown` 提供人工重试、取消、暂停/恢复（操作者主体）与启动 reconciliation，并补 `/api/v1/jobs*` 路由。
- M3-T5 完善 Routing Engine 默认规则、缺失值语义、优先级稳定排序与决策快照持久化；`NO_ROUTE` 改为保留对象。
- M3-T6 汇总端到端 DCMTK 多目标、目标离线恢复、进程终止恢复与 Dead Letter 人工重试报告。
