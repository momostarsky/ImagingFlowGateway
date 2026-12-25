# M7-T2：长稳负荷与故障演练验证记录

- **日期：** 2026-12-25
- **任务：** M7-T2 长时间运行稳定性与故障演练（加速负载 + 趋势指标 + 故障场景回归 + 缺陷回归修复）
- **脚本：** `scripts/test/m7-stability.sh`
  - `--duration-seconds <秒>`：负载时长，默认 15 秒；24h/72h 长稳可传 `86400` / `259200`
  - `--skip-fault-drills`：仅跑负载
  - `--compile-only`：仅 Release 构建
- **关联文档：** [known-issues.md](../known-issues.md)、[m7-t2 负载证据](#4-证据文件)

---

## 1. 验证策略与本轮范围

M7 计划允许长稳采用“加速负载 + 趋势指标”替代完整 24h 等待，并在文档中说明替代范围。本轮：

- **已执行：** 15 秒加速持续负载（191 个合成对象、端到端真实 WorkerHost + PostgreSQL + DCMTK 目标 SCP）与 19 条故障演练集成回归。
- **脚本支持但本轮未等待完成：** 24h / 72h 连续长稳；在有长时间窗口的预生产环境执行：
  ```bash
  bash scripts/test/m7-stability.sh --duration-seconds 86400
  # 可选 72h：
  bash scripts/test/m7-stability.sh --duration-seconds 259200
  ```
- **未伪造：** 本轮不声称已执行 24h/72h 连续运行；该待办记入 [known-issues.md](../known-issues.md) `M7-OBS-002` / `M7-REQ-002`。

---

## 2. 长稳期间发现并修复的缺陷

### M7-DEF-001（P1）：快速投递后 Worker 被心跳等待阻塞，持续吞吐崩塌

- **现象（修复前）：** 加速负载发送 56 个对象，60 秒后仅 8 个 `Delivered`，其余 48 个 `Pending` 且 `Attempts=0`；Worker 进程存活，Worker 日志出现 `Queue worker lost job lease`。
- **根因：** `src/ImagingFlow.Gateway.WorkerHost/QueueSchedulerHostedService.cs` 中 `RunHeartbeatAsync` 使用宿主 `stoppingToken` 等待 `LeaseRenewInterval`（默认 20 秒）。`ProcessLeaseAsync` 在单次投递完成后取消任务级 `leaseLostCts`，但心跳仍阻塞在 20 秒 `Task.Delay` 上，`finally` 等待心跳退出导致每个 Worker 在每次快速投递后空等约 20 秒；2 个 Worker 叠加后约 60 秒只能完成 8 个投递。
- **修复：** `RunHeartbeatAsync` 的等待与续租均使用任务级 `leaseLostCts.Token`，取消时立即返回；租约真正丢失时仍记录 `LogLeaseLost` 并取消处理。
- **回归验证：** `M7StabilityIntegrationTests.SustainedSyntheticLoad_DeliversAllObjectsWithoutFalseSuccess`
  - 修复后同条件 15 秒发送并投递 191 个对象，`jobsFailed=0`、`sendFailures=0`、目标落盘 191 个文件、无重复/遗漏；Worker 未退出。
  - 该测试已纳入 `scripts/test/m7-stability.sh` 常规执行，防止性能回归。

---

## 3. 本轮验证结果

### 3.1 加速长稳负载（15 秒）

| 指标 | 结果 | 阈值/判定 |
|---|---|---|
| 发送对象数 | 191 | — |
| 持久化对象数 | 191 | 必须等于发送数 |
| 投递成功任务数 | 191 | 必须等于发送数 |
| 投递失败/死信任务数 | 0 | 必须为 0 |
| 发送失败数 | 0 | 必须为 0 |
| 端到端吞吐 | 12.72 对象/秒 | 由 DCMTK `storescu` 逐对象进程发起决定 |
| 发送延迟 p50 / p95 / max | 76.4 ms / 91.9 ms / 254.7 ms | 无固定 SLA；记录基线 |
| Worker 工作集内存 baseline / peak / final | 168.96 MB / 213.91 MB / 213.91 MB | < 2 GB，且相对基线增长 < 512 MB（通过） |
| 成功审计事件 | 573 | 覆盖接收/投递等成功事件 |
| 目标 SCP 落盘文件数 | 191 | 必须等于发送数 |
| Worker 异常退出 | 否 | 必须为否 |

**趋势观察：** 15 秒窗口内 Worker 工作集从约 169 MB 升至约 214 MB，前 10 秒增长较快、后 5 秒趋缓（13.4s 后约 213.9 MB 基本平稳），符合 JIT/连接池/EF 查询缓存预热特征；未发现无界增长或句柄耗尽。完整 24h 趋势需按 §1 在预生产环境执行并归档。

### 3.2 故障演练回归（19/19 通过）

命令：`bash scripts/test/m7-stability.sh`（内含 `dotnet test ... --filter <故障演练集合>`），TRX：`artifacts/verification/m7-fault-drills.trx`。

| 场景类别 | 覆盖测试 | 结果 |
|---|---|---|
| Worker 进程被 SIGKILL 中断投递，重启后回收过期租约并投递 | `KillRecoveryIntegrationTests.WorkerSigKillDuringDelivery_RestartedWorkerReclaimsLeaseAndDelivers` | 通过 |
| Worker 重启回收过期租约并投递 | `LeaseRecoveryIntegrationTests.WorkerRestart_ReclaimsExpiredLease_AndDeliversJob` | 通过 |
| 启动对账不重复标记缺失对象 | `JobReconciliationIntegrationTests.WorkerStartup_ReportsReconciliation_AndDoesNotRepeatMissingObjectMarking` | 通过 |
| 目标离线→RetryWait→恢复后自动投递 | `DeliveryRetryIntegrationTests.OfflineDestination_EntersRetryWait_ThenRecoversAndDeliversAutomatically` | 通过 |
| 可重试失败达到最大次数→DeadLetter 并保留源对象 | `DeliveryRetryIntegrationTests.RetryableFailure_ReachingMaxAttempts_MovesToDeadLetter_AndKeepsSourceObject` | 通过 |
| 关联被拒绝→永久失败 Failed | `DeliveryRetryIntegrationTests.RejectedAssociation_IsPermanentFailure_MovesDirectlyToFailed` | 通过 |
| 无路由/接收成功但不虚报投递成功 | `NoFalseSuccessTests.Storescu_ReceivesSuccess_WhenNoRoute_AndPersistsObject` | 通过 |
| 入库失败/异常时 C-STORE 返回失败 | `NoFalseSuccessTests.Storescu_ReceivesFailure_WhenIngestionFails`、`Storescu_ReceivesFailure_WhenIngestionThrows` | 通过 |
| 多目标部分失败：一个成功一个 DeadLetter，对象完整性保留 | `MultiTargetPartialFailureIntegrationTests.Storescu_ToGateway_WithTwoTargets_OneDeliversAndOneDeadLetters_PreservesObjectIntegrity` | 通过 |
| spool 启动重扫隔离残留/孤儿并报告缺失对象 | `SpoolStartupRecoveryTests.WorkerHost_StartupScan_QuarantinesResidueAndOrphans_AndReportsMissingObjects` | 通过 |
| 同 spool 第二实例启动被拒绝，第一实例继续服务 | `SpoolStartupRecoveryTests.WorkerHost_SecondInstanceOnSameSpool_FailsStartup_AndFirstKeepsServing` | 通过 |
| 磁盘容量告警/严重级别：允许接收并持久化 / `0xA700` 拒绝并记录 | `StorageProtocolIntegrationTests.WorkerHost_WarningStatus_AcceptsStoreAndPersistsObject`、`WorkerHost_CriticalStatus_RejectsCStoreWithA700_AndRecordsRejection` | 通过 |
| 真实磁盘预算并发预留不超限、中途写满释放预留并清理临时文件 | `StorageRealDiskBudgetTests.ConcurrentReservations_RespectRealDiskBudget_AndNeverExceedBudget`、`MidWriteExhaustion_ReleasesReservation_AndCleansTempFile` | 通过 |
| C-ECHO 往返（DCMTK → Gateway；Gateway 作为 SCU） | `CEchoIntegrationTests.DcmtkEchoscu_ToGateway_ReturnsSuccess`、`NodeEchoApi_GatewayAsScu_AgainstDcmtkStorescp_ReportsSuccessRejectionAndTimeout` | 通过 |
| 持续负载无虚假成功（本轮） | `M7StabilityIntegrationTests.SustainedSyntheticLoad_DeliversAllObjectsWithoutFalseSuccess` | 通过 |

### 3.3 故障注入覆盖说明

- **已覆盖：** Worker 被 SIGKILL、租约过期回收、数据库任务状态与对象/投递记录一致性、目标离线/拒绝/超时、多目标部分失败、spool 残留/孤儿对象、同 spool 锁冲突、磁盘容量耗尽/预算并发、无路由。
- **说明：** 测试使用真实 PostgreSQL 容器、真实 WorkerHost 进程、真实 DCMTK 进程与文件系统；未使用 mocks 替代协议/持久化链路。
- **未覆盖：** 真实宿主机断电、PostgreSQL 进程 kill -9 后 WAL 恢复、内核级磁盘满。由 PostgreSQL 持久化与启动重扫机制承担，列于 [known-issues.md](../known-issues.md) `M7-OBS-005`，上线前在预生产环境补充演练。

---

## 4. 证据文件

| 文件 | 内容 |
|---|---|
| `artifacts/verification/m7-t2-stability-results.json` | 脚本汇总：负载 TRX + 故障演练 TRX 计数、M7-DEF-001 记录、总通过标记 |
| `artifacts/verification/m7-t2-stability-load.json` | 15 秒负载明细：吞吐、延迟分位、内存采样、审计与落盘一致性 |
| `artifacts/verification/m7-stability-load.trx` | 负荷测试 TRX |
| `artifacts/verification/m7-fault-drills.trx` | 19 条故障演练测试明细 |

**执行输出摘要：**

```text
[m7-stability] 负荷测试：1/1；故障演练：19/19；passed=True
[m7-stability] 长稳负荷与故障演练回归全部通过。
```

---

## 5. 结论

- 加速负载下全部对象持久化与投递成功、无虚假成功、无重复/遗漏，内存与延迟指标在记录阈值内。
- 修复 M7-DEF-001（P1）并有自动化回归测试覆盖。
- 19 条故障演练回归全部通过，覆盖 Worker 中断/租约回收/启动对账/重试死信/部分失败/磁盘容量保护/无路由/重启扫描等。
- 24h/72h 连续长稳与真实断电演练已提供脚本/待办，本轮未声称已完成，记为 `M7-OBS-002`、`M7-OBS-005`。
