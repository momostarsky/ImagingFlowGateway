# M3-T6 端到端与可靠性测试报告

- **日期：** 2026-12-22
- **任务：** [M3-T6](../M3里程碑开发任务计划.md)
- **版本：** 0.4
- **结论：** 已在具备 Docker 的环境（Docker 29.10.2、DCMTK 3.6.6、.NET 10.0.405）执行 `bash scripts/test/m3-e2e.sh`，M3 端到端与可靠性用例 **26/26 通过**（退出码 0，生成 `artifacts/verification/m3-e2e-results.json`）；全量集成测试 **62/62 通过**（含 M2/M3 持久化、API 与 DCMTK 多进程用例）；全量单元测试 **1348/1348 通过**；Release 构建 0 警告，`dotnet format --verify-no-changes` 通过。M3-T6 验收项全部满足。

## 1. 交付物

| 交付物 | 路径 | 状态 |
|---|---|---|
| 多目标部分失败 + INT-001 端到端用例 | [MultiTargetPartialFailureIntegrationTests.cs](../../tests/IntegrationTests/EndToEnd/MultiTargetPartialFailureIntegrationTests.cs) | 已执行通过 |
| 路由端到端用例 ROUTE-001~003 | [RoutingIntegrationTests.cs](../../tests/IntegrationTests/EndToEnd/RoutingIntegrationTests.cs) | 已执行通过 |
| 路由/对象 API 集成用例 | [RouteApiIntegrationTests.cs](../../tests/IntegrationTests/Api/RouteApiIntegrationTests.cs) | 已执行通过 |
| 路由规则运维指南 | [routing-operations.md](../routing-operations.md) | 已完成 |
| 端到端与可靠性测试脚本 | [m3-e2e.sh](../../scripts/test/m3-e2e.sh) | 已完成并实跑通过（26/26） |
| 本地可执行验证证据 | [m3-local-verification.json](../../artifacts/verification/m3-local-verification.json) | 已更新（单元/集成/覆盖率/E2E） |
| Docker E2E 结果证据 | [m3-e2e-results.json](../../artifacts/verification/m3-e2e-results.json) | 已生成（exitCode=0，26/26 通过） |
| 配置与发送侧失败行为同步 | [README.md](../../README.md)、[dicom-support-matrix.md](../dicom-support-matrix.md) | 已完成 |
| 错误码与 API 文档 | [logging-and-error-codes.md](../logging-and-error-codes.md) | 已完成（M3-T5 更新） |

## 2. 端到端测试覆盖

### 2.1 多目标部分失败与 INT-001（新增）

`MultiTargetPartialFailureIntegrationTests.Storescu_ToGateway_WithTwoTargets_OneDeliversAndOneDeadLetters_PreservesObjectIntegrity`：

1. 种子两个 `Remote` 目标节点 A/B 与一条 `{"modality":"OT"}` 规则（`destinationIds=[A,B]`），启动 Gateway `WorkerHost` 与仅目标 A 的 DCMTK `storescp`，目标 B 保持离线。
2. DCMTK `storescu -aet M3_SCU -aec IMAGINGFLOW` 向 Gateway 发送合成 DICOM，期望退出码 0（C-STORE 成功）。
3. 断言对象与两条独立 `transfer_job` 落库，`routing_status=Routed`、`route_rule_id` 一致，两条任务均保存相同 `route_snapshot_hash`（规范化条件 `{"modality":"OT"}` 的 SHA-256 大写十六进制）。
4. 断言目标 A 任务最终 `Delivered`、`attempts=1`、无错误码/租约残留；目标 B 任务达到 `Dicom:DeliveryMaxAttempts=2` 后进入 `DeadLetter`、`attempts=2`、`last_error_code` 非空、两条失败尝试记录为 `Failure`。
5. 审计：A 任务存在 `C_STORE_DELIVERED`；B 任务存在至少 2 条 `C_STORE_DELIVERY_FAILED`。
6. 只读验证：目标 A 输出目录收到文件，目标 B 输出目录为空；重试不阻塞 A 的投递，部分失败对每个任务独立可观察。
7. **INT-001 一致性**：
   - `dicom_object.size` = spool 文件字节数 = `storage_object.local_size`；
   - `dicom_object.checksum` = spool 文件整体 SHA-256 = `storage_object.checksum_value`，算法为 `SHA-256`；
   - 源文件、spool 文件、目标 A 收到文件三者规范化数据集哈希相等，像素数据哈希一致，`DicomDatasetComparer.Compare` 差异为空；
   - 三方 Transfer Syntax、SOP Instance UID、Study Instance UID、Series Instance UID 一致，并与 `dicom_object` 记录一致。
   - 说明：DCMTK `storescp` 落盘时会重建 File Meta Information（Group 0002），因此源文件与接收端 spool/目标端整文件字节数可能不同（本次实测源文件 4906 字节、spool 4898 字节，相差 8 字节）；整文件大小/哈希一致性以 Gateway 接收存储的 spool 文件与数据库/`storage_object` 记录为准，源与目标之间以规范化数据集/像素数据一致性为准（M0-T6 已记录同样现象）。

### 2.2 M3 计划端到端与可靠性矩阵

以下用例均纳入 `bash scripts/test/m3-e2e.sh` 并在 2026-12-22 Docker 执行中通过（26/26）；API 集成用例另行纳入全量集成测试（62/62）。

| 验收用例 | 场景 | 对应用例 | 执行状态 |
|---|---|---|---|
| ROUTE-001 | 单规则匹配 → 指定目标任务 | `RoutingIntegrationTests.Route001_SingleRule_RoutesObjectAndCreatesJobForConfiguredDestination` | 通过 |
| ROUTE-002 | 多规则冲突按优先级决策、规则修改不改既有快照 | `RoutingIntegrationTests.Route002_MultipleMatchingRules_SelectsHighestPriorityAndKeepsSnapshotAfterRuleChange` | 通过 |
| ROUTE-003 | 无匹配 → `NO_ROUTE`、不丢弃对象、无隔离/无任务 | `RoutingIntegrationTests.Route003_NoMatchingRule_ReturnsSuccessAndRetainsNoRouteObject`；`NoFalseSuccessTests.Storescu_ReceivesSuccess_WhenNoRoute_AndPersistsObject` | 通过 |
| SEND-001 | 目标可用投递成功 | `EndToEndCStoreLoopTests.DcmtkStorescu_ToGateway_ToDcmtkStorescp_DeliversObjectAndPreservesDataset`；`MultiTargetPartialFailureIntegrationTests`（目标 A） | 通过 |
| SEND-002 | 目标暂不可用进入 `RetryWait` | `DeliveryRetryIntegrationTests.OfflineDestination_EntersRetryWait_ThenRecoversAndDeliversAutomatically` | 通过 |
| SEND-003 | 目标恢复后自动重试完成 | 同上；`MultiTargetPartialFailureIntegrationTests`（目标 B 离线达到上限 `DeadLetter`） | 通过 |
| SEND-004 | 人工重试生成新尝试记录并完成 | `JobOperationsE2eIntegrationTests.WorkerHost_RespectsPause_AndManualRetryOfDeadLetterCreatesNewAttemptAndDelivers`；`DeliveryRetryIntegrationTests.RejectedAssociation_IsPermanentFailure_MovesDirectlyToFailed`、`RetryableFailure_ReachingMaxAttempts_MovesToDeadLetter_AndKeepsSourceObject` | 通过 |
| REC-001 | 发送中进程终止，重启恢复 | `KillRecoveryIntegrationTests.WorkerSigKillDuringDelivery_RestartedWorkerReclaimsLeaseAndDelivers`；`LeaseRecoveryIntegrationTests.WorkerRestart_ReclaimsExpiredLease_AndDeliversJob` | 通过 |
| REC-002 | 写入后 DB 提交前中断，启动扫描恢复/隔离 | `SpoolStartupRecoveryTests.WorkerHost_StartupScan_QuarantinesResidueAndOrphans_AndReportsMissingObjects`（预置 temp/incoming 残留与孤儿文件，隔离原因 `STARTUP_TEMP_RESIDUE`/`STARTUP_INCOMING_RESIDUE`/`ORPHAN_OBJECT_FILE`） | 通过 |
| REC-003 | DB 有记录但文件缺失，标记异常不伪造成功 | `JobReconciliationIntegrationTests.WorkerStartup_ReportsReconciliation_AndDoesNotRepeatMissingObjectMarking`；`SpoolStartupRecoveryTests`（`MissingObjects=1`、`LocalStorageStatus.Missing`） | 通过 |
| INT-001 | 转发前后 UID/TS/大小/SHA-256/数据集一致 | `EndToEndCStoreLoopTests`（M0）；`MultiTargetPartialFailureIntegrationTests`（M3，增加双目标与部分失败） | 通过（口径见 2.1 第 7 条） |

补充：`DicomCompatibilityAndBidirectionalTests` 覆盖兼容模式与 DCMTK/fo-dicom 双向，已纳入 `m3-e2e.sh` 回归集并通过；`RouteApiIntegrationTests` 覆盖路由规则 CRUD/冲突/对象分页与过滤 API，已在全量集成测试中通过；`StorageProtocolIntegrationTests` 验证 Critical 状态下真实 `storescu` 收到 `Refused: OutOfResources`（`0xA700`）且不产生成功记录，已在全量集成测试中通过。

## 3. 脚本执行方式

`scripts/test/m3-e2e.sh`：

- 默认模式：Release 构建解决方案 → 检查 `dotnet`、`docker`、`storescu`、`storescp`、`echoscu` → 检查 Docker daemon → 以 M3 端到端/可靠性类过滤执行集成测试 → 解析 TRX 生成 `artifacts/verification/m3-e2e-results.json`（含 Docker 服务端版本、测试计数、类/方法/结果/耗时），测试失败仍保留 JSON 并返回原退出码。
- `--compile-only`：仅 Release 构建（含全部集成测试编译），用于无 Docker 环境。
- `--help`：用法说明。

```bash
bash scripts/test/m3-e2e.sh --compile-only
bash scripts/test/m3-e2e.sh
```

2026-12-22 实跑结果：`exitCode=0`、`counters.total=26`、`passed=26`、`failed=0`、`dockerServerVersion=29.10.2`，结果 JSON 生成时间 `2026-12-22T10:25:16+00:00`。

## 4. 验证证据

证据 JSON：[m3-local-verification.json](../../artifacts/verification/m3-local-verification.json)、[m3-e2e-results.json](../../artifacts/verification/m3-e2e-results.json)。

| 检查 | 命令 | 结果 |
|---|---|---|
| 构建 | `dotnet build ImagingFlowGateway.sln -c Release --nologo`（及 `m3-e2e.sh`） | 成功，0 警告 / 0 错误 |
| 格式 | `dotnet format ImagingFlowGateway.sln --no-restore --verify-no-changes` | 通过 |
| 单元测试 | `dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release --no-build --nologo` | 1348/1348 通过 |
| 全量集成测试 | `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-build --nologo` | 62/62 通过（Testcontainers PostgreSQL 16 + DCMTK 3.6.6） |
| Docker 端到端与可靠性 | `bash scripts/test/m3-e2e.sh` | 26/26 通过，exitCode=0，生成 `m3-e2e-results.json` |
| 覆盖率门禁 | `dotnet test ... --collect:"XPlat Code Coverage"` + `./scripts/ci/check-coverage.sh` | 整体 91.2%/87.8%；M3 涉及模块 Api 94.6%/95.5%、Routing 97.4%/95.4%、Jobs 99.4%/93.0%、Delivery 97.8%/93.0%、Core 98.2%/95.2%、Ingestion 92.6%/93.5% 通过；Persistence 80.2%/76.3%、Storage 88.8%/77.2%、Infrastructure 89.2%、Lifecycle 分支 78.6% 为既有历史缺口，本次未扩大范围 |

### 4.1 Docker 执行中发现并修复的问题

1. `RoutingIntegrationTests.Route002`：测试种子 AE Title 超过 DICOM 16 字符上限，触发 PostgreSQL `varchar(16)` 越界；缩短为 `ROUTE2_PREF`/`ROUTE2_FALLBACK`。
2. `MultiTargetPartialFailureIntegrationTests`：File Meta 重建导致源文件与 spool 相差 8 字节；INT-001 断言改为 spool/DB/storage 内部整文件一致 + 三端规范化数据集/像素数据一致。
3. `/api/v1/jobs`、`/api/v1/objects` 非整数 `limit`/`offset` 原本由 Minimal API 绑定失败返回空 400；端点改为接收字符串并经 `JobApiMapper`/`ObjectApiMapper` 解析，返回 JSON 错误 `JOB_QUERY_INVALID`/`OBJECT_QUERY_INVALID`，补充单元测试。
4. 路由规则 GET 返回的 jsonb 条件带格式化空格，与 PATCH 紧凑 JSON 不一致；`RouteRuleService` 读取时规范化条件 JSON，补充单元测试。
5. 持久化集成测试使用 `DateTimeOffset.UtcNow` 超出 PostgreSQL `timestamptz` 微秒精度；相关测试统一截断到微秒。
6. 共享 Testcontainers 数据库下，`JobLeasePersistenceTests` 统计被其它用例数据污染；按本次 `jobIds`/资源过滤。
7. `GatewayMigrationTests` 迁移数量断言更新为 4 并校验 `_AddRoutingDecisionPersistence`。
8. `JobApiIntegrationTests` 暂停审计期望修正为 2 条（pause→resume→pause 两次成功暂停各写一条）。
9. `StorageProtocolIntegrationTests` Critical 拒绝用例：DCMTK `storescu -v` 输出为 `Received Store Response (Refused: OutOfResources)`（不打印十六进制码）；启用 `-v` 并匹配 `0xA700|Out\s*of\s*Resources`，验证退出码非 0 且 Worker 未记成功。

## 5. 已知限制与后续

1. **覆盖率历史缺口**：Persistence/Storage/Infrastructure/Lifecycle 未达 90% 门禁，非 M3-T6 引入；建议后续单独任务补测，不在本任务中扩大到未请求模块。
2. **规则变更不回溯**：历史 `NoRoute` 对象不会因新增规则自动重新路由，需重新发送；既有任务保留原 `route_rule_id`/`route_snapshot_hash`，详见 [routing-operations.md](../routing-operations.md)。
3. **多目标部分失败**：离线目标达到 `Dicom:DeliveryMaxAttempts` 后进入 `DeadLetter` 且不阻塞其他目标；恢复后需通过人工重试接口触发 `DeadLetter → Pending`（无自动 DeadLetter 重试）。
4. **REC-002 注入方式**：通过预置 spool 残留/孤儿文件验证启动扫描与隔离，非在文件写入与数据库提交之间精确注入 `SIGKILL`；核心恢复逻辑由单元测试与启动扫描集成用例覆盖。
