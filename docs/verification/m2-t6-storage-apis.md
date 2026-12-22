# M2-T6 验证记录：滞回事件与存储 API

- **日期：** 2026-12-22
- **任务：** [M2-T6](../M2里程碑开发任务计划.md)（事件查询、策略读写、状态拒绝原因、事件去重与并发保护）

## 实现摘要

| 项 | 内容 |
|---|---|
| 事件查询契约 | `Core/Contracts/StorageContracts.cs`：`StorageProtectionEventEntry` 增加可选 `Id`；新增 `StorageEventQueryLimits`（默认 50 / 上限 200）、`StorageProtectionEventQuery`、`IStorageProtectionEventQueryStore`（`QueryAsync`、`GetLatestRejectionAsync`） |
| 事件查询持久化 | `Persistence/StorageProtectionEventStore.cs`：按 `from`/`to`（闭区间）、`eventType` 过滤，按 `occurredAt` 倒序 + `Id` 倒序，`limit` 强制夹取到 1–200；最近拒绝只取 `CapacityRejected`/`ReceiveAborted` |
| 策略契约与校验 | 新增 `StoragePolicySnapshot`、`StoragePolicyUpdateStatus`、`StoragePolicyUpdateResult`、`IStoragePolicyStore`；`Persistence/StoragePolicyStore.cs` 的 `StoragePolicyValidation` 纯函数校验（`retentionDays >= 1`、同步窗口成对、开始早于结束、`allowCleanupWithoutArchive=true` 需 `confirmHighRisk=true`），`CreateDefault` 从 `Storage` 配置生成默认值 |
| 策略持久化与审计 | `StoragePolicyStore`：单行读取/按配置默认值播种（并发插入冲突时重读胜者）、更新落库、成功写入审计 `STORAGE_POLICY_CHANGED`（Actor `API`，Resource `storage_policy:{Id}`）；校验失败/未确认高风险不落库、不写审计 |
| API | `Api/StorageApiModels.cs`、`StorageApiMapper.cs`、`ApiHost/Program.cs`：新增 `GET /api/v1/storage/events`（参数校验 + 分页上限）、`GET/PUT /api/v1/storage/policies`；`/storage/status` 增加预留明细阈值字段（初始预留、增量、接收块）与 `lastRejection` 摘要；查询/策略错误返回 `STORAGE_VALIDATION_FAILED`/`HIGH_RISK_CONFIRMATION_REQUIRED` |
| 事件去重与并发 | `StorageMonitorService.SampleOnceAsync` 增加 `SemaphoreSlim` 串行化采样与事件写入，避免并发采样重复写状态迁移事件；同状态重复采样不写事件、Recovery 迁移规则沿用 T3 状态机 |
| 文档 | `docs/logging-and-error-codes.md` 新增 `STORAGE_POLICY_CHANGED` 审计动作、事件/策略 API 与错误码说明 |

## 测试证据

命令：`dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release`

结果：`Passed: 898, Failed: 0`，T6 新增覆盖：

- `Persistence/StoragePolicyAndEventStoreTests`（EF Core InMemory）：
  - 策略默认值播种（来自 `StorageOptions`、重复读取不重复建行）；
  - 静态校验：保留天数非正、同步窗口只填一端、开始不早于结束、高风险未确认、合法策略通过；
  - 策略更新：校验失败/高风险未确认不落库不写审计；合法更新（含 `confirmHighRisk=true` 高风险模式）落库并写 `STORAGE_POLICY_CHANGED` 审计；
  - 事件查询：时间范围闭区间过滤、按类型过滤、倒序排序、limit 上限、`GetLatestRejectionAsync` 仅返回最近拒绝事件、无拒绝时返回 null。
- `Api/StorageApiMapperTests`：`/storage/status` 预留明细字段与 `lastRejection` 摘要映射；事件响应字段映射；`TryParseEventQuery` 默认/最大 limit、类型忽略大小写、非法参数三类错误；策略请求/响应映射。
- `Storage/StorageMonitorServiceTests`：8 个并发 `SampleOnceAsync` 仅产生一条 `Normal → Warning` 状态迁移事件。

## 待环境验证（集成）

以下依赖 PostgreSQL + WorkerHost/ApiHost 多进程，当前环境无 Docker 无法执行；已编写并编译通过：

- `tests/IntegrationTests/Api/StorageApiIntegrationTests.cs`：`/api/v1/storage/status` 快照/阈值/最近拒绝摘要、`/api/v1/storage/events` 时间/类型/分页与非法参数、`GET/PUT /api/v1/storage/policies` 默认播种/高风险确认/校验/持久化与审计；
- `tests/IntegrationTests/EndToEnd/StorageProtocolIntegrationTests.cs`：WorkerHost Critical 状态 API 可查、`lastCheckedAt` 前进、拒绝事件查询；
- STO-005 跨进程 Critical→Recovery 滞回仍受 WorkerHost 不支持运行时调整阈值限制，由单元测试状态机/监控服务与进程重启快照验证覆盖，后续如需运行期调参再补充配置热更新能力。

需在具备 PostgreSQL/Docker 的 CI 或开发机执行上述用例并归档到 `docs/verification/`。
