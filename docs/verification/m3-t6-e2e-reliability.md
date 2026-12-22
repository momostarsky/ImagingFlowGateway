# M3-T6 端到端与可靠性测试报告

- **日期：** 2026-12-22
- **任务：** [M3-T6](../M3里程碑开发任务计划.md)
- **版本：** 0.3
- **结论：** M3 端到端与可靠性测试资产、运维文档、脚本与本地可执行验证已完成；依赖 Docker/Testcontainers 的完整端到端与可靠性用例均已编写并随 Release 构建通过编译，因当前环境无法连接 Docker 守护进程，真实 Docker 执行证据待 CI/有 Docker 环境通过 `bash scripts/test/m3-e2e.sh` 补齐。

## 1. 交付物

| 交付物 | 路径 | 状态 |
|---|---|---|
| 多目标部分失败 + INT-001 端到端用例 | [MultiTargetPartialFailureIntegrationTests.cs](../../tests/IntegrationTests/EndToEnd/MultiTargetPartialFailureIntegrationTests.cs) | 已编写、编译通过，待 Docker 执行 |
| 路由端到端用例 ROUTE-001~003 | [RoutingIntegrationTests.cs](../../tests/IntegrationTests/EndToEnd/RoutingIntegrationTests.cs) | 已编写、编译通过，待 Docker 执行 |
| 路由/对象 API 集成用例 | [RouteApiIntegrationTests.cs](../../tests/IntegrationTests/Api/RouteApiIntegrationTests.cs) | 已编写、编译通过，待 Docker 执行 |
| 路由规则运维指南 | [routing-operations.md](../routing-operations.md) | 已完成 |
| 端到端与可靠性测试脚本 | [m3-e2e.sh](../../scripts/test/m3-e2e.sh) | 已完成（`--help`/`--compile-only` 已验证） |
| 本地可执行验证证据 | [m3-local-verification.json](../../artifacts/verification/m3-local-verification.json) | 已生成 |
| Docker E2E 结果证据 | `artifacts/verification/m3-e2e-results.json` | 由脚本执行时生成（当前环境无 Docker，未生成） |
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
   - `dicom_object.size` = 源文件字节数 = spool 文件字节数 = `storage_object.local_size`；
   - `dicom_object.checksum` = spool 文件整体 SHA-256 = `storage_object.checksum_value`，算法为 `SHA-256`；
   - 源文件、spool 文件、目标 A 收到文件三者规范化数据集哈希相等，`DicomDatasetComparer.Compare` 差异为空；
   - 三方 Transfer Syntax、SOP Instance UID、Study Instance UID、Series Instance UID 一致，并与 `dicom_object` 记录一致。
   - 说明：DCMTK `storescp` 落盘时可能重写 File Meta Information，因此目标端整体文件字节哈希不与源文件逐字节相同；完整文件 SHA-256 一致性以 Gateway 接收存储的 spool 文件与数据库记录为准（M0-T6 已记录同样现象）。

### 2.2 M3 计划端到端与可靠性矩阵

| 验收用例 | 场景 | 对应用例 | 本地状态 |
|---|---|---|---|
| ROUTE-001 | 单规则匹配 → 指定目标任务 | `RoutingIntegrationTests.Route001_SingleRule_RoutesObjectAndCreatesJobForConfiguredDestination` | 编译通过，待 Docker |
| ROUTE-002 | 多规则冲突按优先级决策、规则修改不改既有快照 | `RoutingIntegrationTests.Route002_MultipleMatchingRules_SelectsHighestPriorityAndKeepsSnapshotAfterRuleChange` | 编译通过，待 Docker |
| ROUTE-003 | 无匹配 → `NO_ROUTE`、不丢弃对象、无隔离/无任务 | `RoutingIntegrationTests.Route003_NoMatchingRule_ReturnsSuccessAndRetainsNoRouteObject`（PostgreSQL/Testcontainers，待 Docker）；`NoFalseSuccessTests.Storescu_ReceivesSuccess_WhenNoRoute_AndPersistsObject`（进程内 SCP + 真实 `storescu`，本地通过） | 部分本地通过，PostgreSQL 全链路待 Docker |
| SEND-001 | 目标可用投递成功 | `EndToEndCStoreLoopTests.DcmtkStorescu_ToGateway_ToDcmtkStorescp_DeliversObjectAndPreservesDataset`；`MultiTargetPartialFailureIntegrationTests`（目标 A） | 编译通过，待 Docker |
| SEND-002 | 目标暂不可用进入 `RetryWait` | `DeliveryRetryIntegrationTests.OfflineDestination_EntersRetryWait_ThenRecoversAndDeliversAutomatically` | 编译通过，待 Docker |
| SEND-003 | 目标恢复后自动重试完成 | 同上；`MultiTargetPartialFailureIntegrationTests`（目标 B 离线达到上限 `DeadLetter`） | 编译通过，待 Docker |
| SEND-004 | 人工重试生成新尝试记录并完成 | `JobOperationsE2eIntegrationTests.WorkerHost_RespectsPause_AndManualRetryOfDeadLetterCreatesNewAttemptAndDelivers`；`DeliveryRetryIntegrationTests.RejectedAssociation_IsPermanentFailure_MovesDirectlyToFailed`、`RetryableFailure_ReachingMaxAttempts_MovesToDeadLetter_AndKeepsSourceObject` | 编译通过，待 Docker |
| REC-001 | 发送中进程终止，重启恢复 | `KillRecoveryIntegrationTests.WorkerSigKillDuringDelivery_RestartedWorkerReclaimsLeaseAndDelivers`；`LeaseRecoveryIntegrationTests.WorkerRestart_ReclaimsExpiredLease_AndDeliversJob` | 编译通过，待 Docker |
| REC-002 | 写入后 DB 提交前中断，启动扫描恢复/隔离 | `SpoolStartupRecoveryTests.WorkerHost_StartupScan_QuarantinesResidueAndOrphans_AndReportsMissingObjects`（预置 temp/incoming 残留与孤儿文件，隔离原因 `STARTUP_TEMP_RESIDUE`/`STARTUP_INCOMING_RESIDUE`/`ORPHAN_OBJECT_FILE`） | 编译通过，待 Docker |
| REC-003 | DB 有记录但文件缺失，标记异常不伪造成功 | `JobReconciliationIntegrationTests.WorkerStartup_ReportsReconciliation_AndDoesNotRepeatMissingObjectMarking`；`SpoolStartupRecoveryTests`（`MissingObjects=1`、`LocalStorageStatus.Missing`） | 编译通过，待 Docker |
| INT-001 | 转发前后 UID/TS/大小/SHA-256/数据集一致 | `EndToEndCStoreLoopTests`（M0）；`MultiTargetPartialFailureIntegrationTests`（M3，增加双目标与部分失败） | 编译通过，待 Docker |

补充：`DicomCompatibilityAndBidirectionalTests` 覆盖兼容模式与 DCMTK/fo-dicom 双向，纳入 `m3-e2e.sh` 回归集；`RouteApiIntegrationTests` 覆盖路由规则 CRUD/冲突/对象分页与过滤 API，需 PostgreSQL/Testcontainers。

## 3. 脚本执行方式

`scripts/test/m3-e2e.sh`：

- 默认模式：Release 构建解决方案 → 检查 `dotnet`、`docker`、`storescu`、`storescp`、`echoscu` → 检查 Docker daemon → 以 M3 端到端/可靠性类过滤执行集成测试 → 解析 TRX 生成 `artifacts/verification/m3-e2e-results.json`（含 Docker 服务端版本、测试计数、类/方法/结果/耗时），测试失败仍保留 JSON 并返回原退出码。
- `--compile-only`：仅 Release 构建（含全部集成测试编译），用于无 Docker 环境。
- `--help`：用法说明。

```bash
bash scripts/test/m3-e2e.sh --compile-only
bash scripts/test/m3-e2e.sh
```

## 4. 本地验证证据

证据 JSON：[m3-local-verification.json](../../artifacts/verification/m3-local-verification.json)。

| 检查 | 命令 | 结果 |
|---|---|---|
| 构建 | `dotnet build ImagingFlowGateway.sln -c Release --nologo`（及 `m3-e2e.sh --compile-only`） | 成功，0 警告 / 0 错误 |
| 格式 | `dotnet format ImagingFlowGateway.sln --no-restore --verify-no-changes` | 通过 |
| 单元测试 | `dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release --no-build --nologo` | 1336/1336 通过 |
| 非 Docker 集成测试 | 过滤 `StorageRealDiskBudgetTests`、`NoFalseSuccessTests`、`CStoreProtocolIntegrationTests`、`DicomProtocolAcceptanceTests`、`DicomCompatibilityAndBidirectionalTests` | 21/21 通过（含 `NoFalseSuccessTests` 3 个真实 `storescu` 用例：持久化失败/抛异常返回失败，`NO_ROUTE` 返回成功并持久化） |
| 覆盖率门禁 | CoverageGate | 整体 91.1%/87.8%；M3 涉及模块 Api 94.3%/95.1%、Routing 97.4%/95.9%、Jobs 99.4%/93.0%、Delivery 97.8%/93.0%、Core 98.2%/95.2%、Ingestion 92.6%/93.5% 通过；Persistence 80.2%/76.3%、Storage 88.8%/77.2%、Infrastructure 89.2%、Lifecycle 分支 78.6% 为既有历史缺口，本次未扩大范围 |
| Docker 端到端与可靠性 | `bash scripts/test/m3-e2e.sh` | **未执行**：`docker` 连接 `/var/run/docker.sock` 权限拒绝，Testcontainers 无法启动 PostgreSQL；脚本已完成语法/参数校验，测试代码编译通过 |

> 说明：当前执行环境 `dotnet 10.0.405`、DCMTK `3.6.6` 可用；Docker 守护进程仅因权限/可用性无法访问。需在具备 Docker 权限的环境运行 `bash scripts/test/m3-e2e.sh`，并将生成的 `artifacts/verification/m3-e2e-results.json` 与 CI 日志作为最终执行证据归档。

## 5. 已知限制与后续

1. **Docker 依赖用例待执行**：ROUTE-001~003、多目标部分失败、SEND/REC 系列及 API 集成用例依赖 Testcontainers PostgreSQL 与 DCMTK，需按第 3 节执行并留存 `m3-e2e-results.json`；本报告不将其标记为已通过。
2. **覆盖率历史缺口**：Persistence/Storage/Infrastructure/Lifecycle 未达 90% 门禁，非 M3-T6 引入；建议后续单独任务补测，不在本任务中扩大到未请求模块。
3. **规则变更不回溯**：历史 `NoRoute` 对象不会因新增规则自动重新路由，需重新发送；既有任务保留原 `route_rule_id`/`route_snapshot_hash`，详见 [routing-operations.md](../routing-operations.md)。
4. **多目标部分失败**：离线目标达到 `Dicom:DeliveryMaxAttempts` 后进入 `DeadLetter` 且不阻塞其他目标；恢复后需通过人工重试接口触发 `DeadLetter → Pending`（无自动 DeadLetter 重试）。
5. **REC-002 注入方式**：通过预置 spool 残留/孤儿文件验证启动扫描与隔离，非在文件写入与数据库提交之间精确注入 `SIGKILL`；核心恢复逻辑由单元测试与启动扫描集成用例覆盖。
