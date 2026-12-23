# M4-T4 指标、健康检查与告警验证记录

- **任务：** M4-T4 可观测性（指标、健康检查、DICOM 监听心跳、告警）
- **计划依据：** [M4 里程碑开发任务计划.md](../M4里程碑开发任务计划.md) §3.4、§4.4；[技术方案](../ImagingFlowGatway技术方案.md) §7.x、§9.x；[DevGuid.md](../DevGuid.md)
- **日期：** 2026-12-22（质量门禁与覆盖率采集 2026-12-23）
- **状态：** 已完成（M4-T4 全部子任务完成）

---

## 0. 子任务分解与进度（断点续作检查点）

> 每完成一个子任务即更新本表与 [M4 里程碑开发任务计划.md](../M4里程碑开发任务计划.md) §4.4/§6，避免会话中断后重复分析。

| 子任务 | 范围 | 状态 | 证据/备注 |
|---|---|---|---|
| T4-1 指标与可观测性契约 | `ObservabilityOptions`、Core 契约、`GatewayMetrics` 渲染（Gauge/Counter/Histogram、标签白名单）、`MetricsCollector`、`CleanupCandidateMetricsProvider` 与单元测试 | 已完成 | 单测通过；Release 编译零警告 |
| T4-2 健康检查 | DB/迁移/Spool/`DicomListenerHealthCheck`、`/health/live` 与 `/health/ready` 分项状态/降级映射、单元测试 | 已完成 | 单测通过 |
| T4-3 DICOM 监听心跳 | `DicomListenerHeartbeatService` 启动/停止/周期写 `worker.dicom_listener`、`DicomScpHostedService` 接线、`WorkerHostHeartbeatTests` | 已完成 | 新增心跳集成测试 3 项通过 |
| T4-4 告警持久化与评估 | `alert_event` 实体/配置/迁移、`AlertStore`（去重冷却）、`SystemSettingStore`、`DatabaseHealthProbe`、`ObservabilityMetricsStore`、`AlertEvaluator`/`AlertEvaluationService`、告警 API 查询与审计 `ALERT_TRIGGERED`、存储 Critical 只读不重复写 | 已完成 | `ObservabilityPersistenceTests` 4 项、`ObservabilityApiIntegrationTests` 5 项通过 |
| T4-5 测试补齐与全量验证 | 新增/更新单元与集成测试（指标数值与 DB/磁盘一致、ready 降级、心跳超时、存储 Critical 只读、Dead Letter 告警与冷却、API 鉴权/格式/分页/排序）并全量运行 | 已完成 | Release 单测 1592/1592、集成 81/81（既有 69 + 新增 Observability 12）通过 |
| T4-6 质量门禁 | Release 全量构建零警告、`dotnet format` 校验、覆盖率门禁（不扩大历史缺口）、`m3-e2e` 回归 | 已完成 | Release 构建 0 警告、`dotnet format --verify-no-changes` 通过、单测 1610/1610 通过、`m3-e2e` 26/26 通过；覆盖率总体行 91.6%/分支 87.9%，`Observability` 81.8% 行通过，历史缺口仅余 `Lifecycle` 分支、`Persistence` 行/分支、`Storage` 行/分支且未扩大（`Persistence`/`Lifecycle` 较基线提升） |
| T4-7 文档同步 | `docs/operations.md`、`docs/logging-and-error-codes.md`、`docs/api-changelog.md`、`.env.example`（如需） | 已完成 | 新建 `docs/operations.md`（配置/指标/健康检查/心跳/告警/日志/排障）；更新 `docs/logging-and-error-codes.md`（日志事件、API 约定与错误码、审计 `ALERT_TRIGGERED`、Observability 校验）、`docs/api-changelog.md`（0.5.0-dev 非破坏性新增）、`.env.example`（Observability 环境变量示例）；`RepositoryDocumentationTests` 72/72 通过 |
| T4-8 验证记录与结构化证据 | 完成本验证记录、生成 `artifacts/verification/m4-t4-observability.json` | 已完成 | 本文件与 [m4-t4-observability.json](../../artifacts/verification/m4-t4-observability.json) |
| T4-9 台账同步与提交 | 更新 M4 计划 §6、工作台账、执行 `git status/diff` 审核并中文提交（不打 tag、不 force push） | 已完成 | 已同步 M4 计划 §4.4/§6、工作台账；`git status/diff` 审核后中文提交（未打 tag、未 force push） |

---

## 1. 实现范围

### 1.1 指标与采集

- `ObservabilityOptions` 与校验：`MetricsEndpointEnabled`、`MetricsRefreshIntervalSeconds`、`AlertEvaluationIntervalSeconds`、`AlertCooldownSeconds`、`DeadLetterGrowthThreshold`、`DeadLetterGrowthWindowMinutes`、`DicomListenerHeartbeatIntervalSeconds`、`DicomListenerHeartbeatTimeoutSeconds`、`HealthCheckTimeoutSeconds`（默认值见 [operations.md](../operations.md) 第 1 节）。
- `GatewayMetrics`：渲染 `gateway_jobs_by_status`、`gateway_delivery_total`、`gateway_delivery_failures_total`、`gateway_delivery_success_rate`、`gateway_delivery_duration_seconds`（histogram，`le` 桶 + `_sum`/`_count`）、`gateway_delivery_duration_seconds_quantile`（`0.5`/`0.95`/`0.99`）、`gateway_storage_free_bytes`/`used_bytes`/`reserved_bytes`、`gateway_reception_rejected_total`（`reason` 固定白名单，未知归 `other`）、`gateway_cleanup_candidates`；标签值仅有限枚举，不使用 UID/AE Title/路径等高基数值。
- `MetricsCollector`：`CollectAsync` 每次实时读取数据库聚合（`ObservabilityMetricsStore`）、Spool `storage_volume` 最新快照（缺失抛 `Spool storage volume snapshot is unavailable.`）与清理候选数（`CleanupCandidateMetricsProvider`）；`MetricsCollectionService` 按 `MetricsRefreshIntervalSeconds` 周期刷新。
- `GET /api/v1/metrics`：`Reader` 策略；文本类型 `text/plain; version=0.0.4; charset=utf-8`；可选 `format` 仅接受 `prometheus`（其他 400 `QUERY_INVALID`）；采集异常 503 `METRICS_UNAVAILABLE` 并记录 `ApiHost` Warning `Metrics collection failed.`；`MetricsEndpointEnabled=false` 时不映射路由。

### 1.2 健康检查

- `GET /health/live`：恒 200 `{ status: "ok", service }`。
- `GET /health/ready`：聚合 `database`（`DatabaseHealthCheck` + `DatabaseHealthProbe`：不可达/迁移待应用/超时/异常）、`spool`（`SpoolHealthCheck`：向 `<spool>/temp` 写入并删除探针文件）、`dicom_listener`（`DicomListenerHealthCheck`：心跳缺失/非法/非 listening/过期/读取超时/异常均 Degraded）。
- 汇总：任一 `Unhealthy` → 503 `status="unhealthy"`；仅 `Degraded` → 200 `status="degraded"`；全部 `Healthy` → 200 `status="ready"`。
- 单项检查超时统一使用 `HealthCheckTimeoutSeconds`（默认 5 秒）；各错误码见 [operations.md](../operations.md) 第 3 节与 [logging-and-error-codes.md](../logging-and-error-codes.md)。

### 1.3 DICOM 监听心跳

- `DicomListenerHeartbeatService`：随 `DicomScpHostedService` 启停，写入 `system_setting` 键 `worker.dicom_listener`，值 JSON `{ status, listenIpAddress, port, aeTitle, updatedAt }`；启动后写 `listening`、停止写 `stopped` 并按 `DicomListenerHeartbeatIntervalSeconds` 周期刷新 `updatedAt`；写入失败仅 Warning 日志。

### 1.4 告警

- `alert_event` 实体/配置/迁移 `AddAlertEvents`；`AlertStore.TryWriteAsync` 按 `dedup_key` 与 `AlertCooldownSeconds` 冷却去重（命中返回 `null`，不写事件与审计）；`QueryAsync` 支持分页与 `triggeredAt`/`alertType`/`severity` 排序。
- `AlertEvaluator`：`database_unavailable`（`critical`，DB 探针不可达或异常时触发并结束本轮）与 `dead_letter_growth`（`warning`，窗口内 Dead Letter 数 `>` 阈值）；写入后记录审计 `ALERT_TRIGGERED`（`Actor=system`、`Resource=alert:{alertType}`）；`AlertEvaluationService` 按 `AlertEvaluationIntervalSeconds` 周期评估，步骤/循环异常仅 Warning 日志。
- `GET /api/v1/alerts`：`Reader` 策略；`page`/`pageSize` 与 `sort`（`triggeredAt` 默认 desc、`alertType`、`severity`）；响应 `{ items, page, pageSize, total, storageCritical }`；`storageCritical` 读取 `storage_protection_event` 最新 `StateChanged` 事件，不重复写事件/告警/审计。

### 1.5 文档同步

- 新建 [operations.md](../operations.md)；更新 [logging-and-error-codes.md](../logging-and-error-codes.md)、[api-changelog.md](../api-changelog.md)（`0.5.0-dev（M4-T4）`）与 [.env.example](../../.env.example)。

## 2. 验证环境

| 项 | 值 |
|---|---|
| 操作系统 | Linux（Asia/Shanghai） |
| .NET SDK | `10.0.405` |
| EF Core | `10.0.16` |
| Docker | `29.10.2`（集成测试 PostgreSQL Testcontainers） |
| 配置 | `Release`；测试数据使用 EF InMemory 与 Npgsql provider |

## 3. 自动化测试结果

| 检查 | 命令 | 结果 |
|---|---|---|
| Release 全量构建 | `dotnet build ImagingFlowGateway.sln -c Release --nologo` | 0 警告、0 错误 |
| 格式校验 | `dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore` | 通过 |
| 单元测试（Release） | `dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release --no-build` | 1610/1610 通过（T4-1~T4-6 新增 66 项，含 `DatabaseHealthProbeTests` 4 项） |
| 集成测试（Release，Observability） | `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --filter "FullyQualifiedName~Observability"` | 12/12 通过（心跳 3、持久化 4、API/评估器 5） |
| 集成测试（Release，其余全量） | `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --filter "FullyQualifiedName!~Observability"` | 69/69 通过（合计 81/81） |
| M3 E2E 回归 | `m3-e2e` 过滤集（`artifacts/verification/m3-e2e-results.json`） | 26/26 通过 |
| 文档契约测试 | `dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release --no-build --filter "FullyQualifiedName~RepositoryDocumentationTests"` | 72/72 通过（T4-7 文档同步后） |
| 覆盖率门禁 | `COVERAGE_REPORT_DIR=artifacts/coverage bash scripts/ci/check-coverage.sh` | 退出码 1（仅剩 3 个历史缺口包），未扩大缺口；总体行 8086/8825（91.6%）、分支 2708/3082（87.9%） |

覆盖率采集命令：

```bash
rm -rf artifacts/coverage/*
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release --no-build --nologo -v q \
  --collect:"XPlat Code Coverage" --results-directory artifacts/coverage \
  --logger "trx;LogFileName=unit-tests.trx"
COVERAGE_REPORT_DIR=artifacts/coverage bash scripts/ci/check-coverage.sh
```

覆盖率分项（采集报告 `artifacts/coverage/coverage-summary.json`，排除 `Persistence/Migrations/`、`Persistence/Entities/`、`/obj/`、`ImagingFlow.Gateway.ApiHost/`）：

| 包 | 行覆盖率 | 分支覆盖率 | 结果 |
|---|---|---|---|
| 总体 | 8086/8825（91.6%） | 2708/3082（87.9%） | 通过（历史缺口未扩大） |
| `ImagingFlow.Gateway.Observability` | 351/429（81.8%） | 77/120（64.2%） | 通过（非核心包，新增代码） |
| `ImagingFlow.Gateway.Infrastructure` | 82/90（91.1%） | 30/32（93.8%） | 通过 |
| `ImagingFlow.Gateway.Persistence` | 2023/2388（84.7%） | 495/599（82.6%） | 历史缺口（较基线 83.7%/80.9% 提升） |
| `ImagingFlow.Gateway.Lifecycle` | 104/104（100.0%） | 26/32（81.3%） | 历史缺口（分支较基线 78.6% 提升） |
| `ImagingFlow.Gateway.Storage` | 716/806（88.8%） | 227/294（77.2%） | 历史缺口（与基线一致，本次未修改 Storage 代码） |

> 其余包（`Api` 91.0%/94.2%、`Auth` 98.7%/93.5%、`Core` 98.0%/92.7%、`Dicom` 96.7%/93.8%、`Jobs` 99.4%/93.0%、`Routing` 97.4%/95.4% 等）均通过。覆盖率采集运行期间 DICOM 编码器单测曾出现一次偶发抖动，重跑后 1610/1610 通过，未修改 DICOM 代码。

## 4. 验收映射

| 验收点 | 验证方式 | 结果 |
|---|---|---|
| 指标可查询且与任务/磁盘数据一致 | `GatewayMetricsTests`、`MetricsCollectorTests`、`CleanupCandidateMetricsProviderTests`、`ObservabilityPersistenceTests`、`ObservabilityApiIntegrationTests` | 通过 |
| 标签/基数限制（禁止 UID/PHI 作为标签值） | `GatewayMetricsTests`（`reason` 白名单归一 `other`、状态全量输出、非法耗时过滤） | 通过 |
| `/health/live` 恒 200、`/health/ready` 分项与降级/503 | `ObservabilityHealthCheckTests`、`ObservabilityApiIntegrationTests`、`DatabaseHealthProbeTests` | 通过 |
| DICOM 监听心跳写入与超时/非 listening 降级 | `WorkerHostHeartbeatTests`（3 项）、`ObservabilityHealthCheckTests` | 通过 |
| 告警触发、冷却去重、审计 `ALERT_TRIGGERED` | `AlertEvaluatorTests`、`ObservabilityPersistenceTests`、`ObservabilityApiIntegrationTests` | 通过 |
| 存储 Critical 只读不重复写事件/告警/审计 | `ObservabilityPersistenceTests`、`ObservabilityApiIntegrationTests`、`ObservabilityHealthCheckTests` | 通过 |
| `/api/v1/alerts` 认证、分页、排序、`storageCritical` 响应 | `ObservabilityApiIntegrationTests`（5 项） | 通过 |
| `/api/v1/metrics` 认证、`format`、`METRICS_UNAVAILABLE`、关闭开关 | `ObservabilityApiIntegrationTests`、`ApiContractIntegrationTests`、`GatewayHostConfigurationTests` | 通过 |
| 文档同步与契约文档测试 | `RepositoryDocumentationTests` 72/72；[operations.md](../operations.md) 等文档已更新 | 通过 |
| 覆盖率门禁不扩大历史缺口 | `check-coverage.sh` 退出码 1，仅剩 `Persistence`/`Lifecycle` 分支/`Storage` 历史缺口 | 通过 |
| 质量门禁与 M3 回归 | Release 构建 0 警告、`dotnet format` 通过、`m3-e2e` 26/26 | 通过 |

## 5. 新增/更新测试清单

- 单元测试：`tests/UnitTests/Observability/AlertEvaluatorTests.cs`、`GatewayMetricsTests.cs`、`MetricsCollectorTests.cs`、`ObservabilityHealthCheckTests.cs`、`ObservabilityOptionsValidatorTests.cs`、`ObservabilityTestDoubles.cs`；`tests/UnitTests/Lifecycle/CleanupCandidateMetricsProviderTests.cs`；`tests/UnitTests/Persistence/DatabaseHealthProbeTests.cs`、`ObservabilityPersistenceStoreTests.cs`；`GatewayHostConfigurationTests.cs`、`GatewayDbContextModelTests.cs` 增量。
- 集成测试：`tests/IntegrationTests/Observability/ObservabilityApiIntegrationTests.cs`（5）、`ObservabilityPersistenceTests.cs`（4）、`WorkerHostHeartbeatTests.cs`（3）；`ApiContractIntegrationTests.cs`、`GatewayMigrationTests.cs` 增量。

## 6. 结构化证据

- [artifacts/verification/m4-t4-observability.json](../../artifacts/verification/m4-t4-observability.json)：构建、格式、单测/集成/E2E、覆盖率分项、验收映射。
- 覆盖率原始报告：`artifacts/coverage/coverage-summary.json`、`artifacts/coverage/unit-tests.trx`；E2E 结果：`artifacts/verification/m3-e2e-results.json`。

## 7. 遗留与说明

- 历史覆盖率缺口：`ImagingFlow.Gateway.Persistence`（行/分支）、`ImagingFlow.Gateway.Lifecycle`（分支）、`ImagingFlow.Gateway.Storage`（行/分支），均未因本次变更扩大，`Persistence` 与 `Lifecycle` 分支较基线有提升；后续里程碑按计划补齐。
- `ImagingFlow.Gateway.ApiHost` 未纳入覆盖率统计（与既有门禁一致），其端点行为由 `ObservabilityApiIntegrationTests`、`ApiContractIntegrationTests` 与 `RepositoryDocumentationTests` 覆盖。
- 告警去重基于数据库同一 `dedup_key` 的最近一条记录判断；多 ApiHost 实例并发写入的极端竞态未做专项压测，部署时应保持单 ApiHost 实例（当前部署模型）。
- T4-9 已完成：已同步 [M4 里程碑开发任务计划.md](../M4里程碑开发任务计划.md) §6 与 [ImagingFlowGatway工作台账与进度.md](../ImagingFlowGatway工作台账与进度.md)，审核 `git status/diff` 并中文提交（不打 tag、不 force push）。
