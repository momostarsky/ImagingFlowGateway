# 存储容量规划与清理红线（M2）

**适用范围：** ImagingFlow Gateway Spool 本地卷容量保护、准入控制、保留策略与清理 dry-run。  
**相关配置：** `Storage` 配置节（WorkerHost / ApiHost `appsettings.json`、`.env.example`、`docker-compose.yml`）。  
**相关接口：** `GET /api/v1/storage/status`、`GET /api/v1/storage/events`、`GET/PUT /api/v1/storage/policies`、`POST /api/v1/cleanup/dry-run`、`GET /api/v1/cleanup/jobs`。

## 1. 设计红线

- **绝不返回虚假成功**：容量不足、保护状态 Critical/Recovery/Offline 或写入中途击穿应急预留时，C-STORE 返回失败（`0xA700`）或中止关联；不产生 `dicom_object`/`storage_object`/`transfer_job` 记录。
- **M2 只评估不删除**：`cleanup_job.mode` 仅允许 `DryRun`，`deleted_count` 恒为 0；M2 不注册任何破坏性 CleanupWorker，不删除 Spool 文件。
- **保留判定唯一归属**：`RetentionEvaluator`（Lifecycle）是保留期、转发完成状态、已验证副本门禁及高风险分支的唯一实现；M5 清理执行必须复用其判定结果。
- **启动一致性唯一归属**：文件级扫描（缺失/孤儿/残留）仅由 `SpoolStartupScanner` 完成，写入 `storage_protection_event(StartupConsistency)` 并将缺失对象标记为 `Missing`。
- **单实例卷锁**：WorkerHost 必须持有 Spool 卷锁后才启用准入控制；未持锁时拒绝接收。

## 2. 容量规划建议

| 项 | 建议 |
|---|---|
| 磁盘/阵列 | Spool 使用独立数据卷；推荐硬件 RAID10 或 RAID6（带热备盘），避免单盘故障导致不可恢复；不建议对接收 Spool 使用无冗余 RAID0 |
| 文件系统 | Linux 推荐 XFS 或 ext4，启用 `noatime`；挂载时保留 5%–10% 给系统与元数据 |
| 容量估算 | `日接收量 ≈ 日均检查数 × 平均对象大小 ×（1 + 并发在途系数）`；预留至少 90 天在线保留量 + 30% 增长余量 + 应急预留 |
| 监控告警 | Warning（默认剩余 20%）用于扩容/归档；Critical（默认剩余 10%）立即停止接收并触发人工处置 |
| 应急预留 | 默认 `EmergencyReserveBytes = 256 MiB`，必须小于可用容量且大于最大单对象在途增量；生产可调大至 1–5 GiB |
| 并发预留 | `InitialReservationBytes` 默认 16 MiB，`ReservationIncrementBytes` 默认 16 MiB；按并发 C-STORE 数与单对象大小调整，避免大对象写入中途频繁拒绝 |
| 接收期保护 | `ReceiveGuardChunkBytes` 默认 4 MiB；高吞吐网络可适当增大，但需保证在应急预留内可检测到击穿 |
| 归档与清理 | 生产启用前必须配置远端归档并确认 `archive_copy.status=Verified` 且 `verified_at` 有效；清理开关默认关闭，且 `allowCleanupWithoutArchive=true` 必须显式二次确认并审计 |

## 3. 阈值、状态机与配置

| 配置项 | 默认值 | 说明 |
|---|---|---|
| `MonitorIntervalSeconds` | 10 | 容量采样周期（秒） |
| `WarningFreePercent` | 20 | Warning 阈值（剩余百分比），须大于 Critical |
| `CriticalFreePercent` | 10 | Critical 阈值（剩余百分比，`(0,100]`） |
| `MinimumFreeSpaceBytes` | 0 | 最小保留空间；与 Emergency Reserve 相加构成绝对容量 Critical 阈值 |
| `EmergencyReserveBytes` | 268435456（256 MiB） | 应急预留；接收期保护不允许击穿 |
| `RecoveryHysteresisPercent` | 5 | 恢复滞回百分比；`Critical + 滞回 < 100` |
| `RecoveryBufferBytes` | 0 | 恢复额外字节缓冲 |
| `InitialReservationBytes` | 16777216（16 MiB） | 每个 C-STORE 请求初始预留 |
| `ReservationIncrementBytes` | 16777216（16 MiB） | 分块写入预留递增步长 |
| `ReceiveGuardChunkBytes` | 4194304（4 MiB） | 接收期保护复采样字节步长 |
| `RetentionDays` | 90 | 默认保留天数（`storage_policy` 初始值） |
| `CleanupEnabled` | false | 清理开关默认关闭 |
| `AllowCleanupWithoutArchive` | false | 高风险无归档清理默认关闭 |

状态机（带滞回）：

- `Normal ↔ Warning`：剩余百分比 ≤ Warning 进入 Warning；高于 Warning 回到 Normal。
- `Normal/Warning → Critical`：剩余百分比 ≤ Critical，或剩余字节 ≤ `MinimumFreeSpaceBytes + EmergencyReserveBytes`（任一触发）。
- `Critical → Recovery → Normal`：剩余百分比 ≥ `Critical + RecoveryHysteresisPercent` 且剩余字节 ≥ `MinimumFreeSpaceBytes + EmergencyReserveBytes + RecoveryBufferBytes` 时进入/保持 Recovery 并恢复为 Normal；Recovery 期间再次跌破 Critical 立即回到 Critical。
- 探针失败或容量不可用：`Offline`，不接收。
- `ReceptionAllowed` 仅在快照可用且状态为 `Normal`/`Warning` 时为 true。

## 4. 保留策略与清理红线（M2 dry-run）

判定顺序（短路，`RetentionEvaluator`）：

1. `local_storage_status != Persisted` → 保留（`LOCAL_NOT_PERSISTED`）。
2. 关联 `transfer_job` 为空或存在未达 `Delivered` → 保留（存在 `Failed` 为 `TRANSFER_FAILED`，否则 `TRANSFER_INCOMPLETE`）。
3. `now - local_created_at < retention_days`（恰好 N 天视为到期）→ 保留（`RETENTION_NOT_REACHED`）。
4. 无有效已验证副本（`archive_copy.status=Verified` 且 `verified_at` 非空，或 `storage_object.archive_status ∈ {Archived, Verified}` 且 `archive_verified_at` 非空）：
   - `AllowCleanupWithoutArchive=false` → 保留（`NO_VERIFIED_ARCHIVE`）；
   - `AllowCleanupWithoutArchive=true`（策略 PUT 已二次确认）→ 仅标记高风险候选（`HIGH_RISK_NO_ARCHIVE`），M2 不删除。
5. 其余（到期 + 已全部投递 + 已验证副本）→ `CANDIDATE`。

清理红线：

- M2 `POST /api/v1/cleanup/dry-run` 只写 `cleanup_job(mode=DryRun, status=Completed, deleted_count=0, candidate_count, candidate_bytes)` 与 `storage_protection_event(CleanupDryRun)`，不触碰任何文件与 `storage_object` 状态。
- 高风险候选只出现在 dry-run 结果与事件说明中，`deleted_count` 仍为 0。
- `storage_policy` 变更必须通过 `PUT /api/v1/storage/policies` 校验并写审计 `STORAGE_POLICY_CHANGED`；`allowCleanupWithoutArchive=true` 必须同时传 `confirmHighRisk=true`。

## 5. dry-run 使用说明

```bash
# 查看当前保留策略（首次访问按 Storage 配置播种默认值）
curl -s http://127.0.0.1:5080/api/v1/storage/policies

# 调整策略（高风险模式必须显式二次确认）
curl -s -X PUT http://127.0.0.1:5080/api/v1/storage/policies \
  -H 'Content-Type: application/json' \
  -d '{"retentionDays":90,"syncWindowStart":null,"syncWindowEnd":null,"cleanupEnabled":false,"allowCleanupWithoutArchive":false,"confirmHighRisk":false}'

# 执行清理评估（不删除文件）
curl -s -X POST http://127.0.0.1:5080/api/v1/cleanup/dry-run

# 查看历史 dry-run 记录（默认 page=1、pageSize=50，最大 200）
curl -s 'http://127.0.0.1:5080/api/v1/cleanup/jobs?page=1&pageSize=20'

# 查看状态与最近拒绝原因、事件
curl -s http://127.0.0.1:5080/api/v1/storage/status
curl -s 'http://127.0.0.1:5080/api/v1/storage/events?eventType=CleanupDryRun&page=1&pageSize=20'
```

dry-run 响应包含 `mode=DryRun`、`status=Completed`、`candidateCount`、`candidateBytes`、`deletedCount=0`、`highRiskCandidateCount` 与候选列表（对象 ID、SOP Instance UID、字节数、`decision`、`reasonCode`）。执行后必须核对 Spool 文件与 `storage_object` 状态未变化，再进行后续 M5 清理能力评估。

## 6. V1.0 容量规划验证（M8-T3）

验证入口：`bash scripts/test/m8-release-rehearsal.sh`；证据：`artifacts/verification/m8-t3-rehearsal.json` 的 `capacity` 段，步骤说明见 [m8-t3-release-rehearsal.md](verification/m8-t3-release-rehearsal.md) §5。

- 运行态 API 核对（默认配置）：`/api/v1/storage/status` 返回 `status=Normal`、`receptionAllowed=true`、`warningFreePercent=20`、`criticalFreePercent=10`、`emergencyReserveBytes=268435456`、`initialReservationBytes=16777216`、`receiveGuardChunkBytes=4194304`；`/api/v1/storage/policies` 返回 `retentionDays=90`、`cleanupEnabled=false`、`allowCleanupWithoutArchive=false`；`/api/v1/cleanup/dry-run` 返回 `mode=DryRun`、`status=Completed`、`candidateCount=0`、`deletedCount=0`。
- 示例规划计算（与 §2 公式一致）：`150 检查/日 × 10 MiB × (1 + 10% 在途) = 1.61 GiB/日`；`1.61 × 90 天 × 1.3 + 1 GiB 应急 = 189.53 GiB`；默认 256 MiB 应急预留与 16 MiB 并发/4 MiB 分块均小于规划容量，阈值排序与预留关系校验通过。
- 负向校验：将 `Storage:WarningFreePercent=10`、`Storage:CriticalFreePercent=20` 后启动 ApiHost，进程以非零退出并输出 `Invalid Storage configuration: Storage:WarningFreePercent must be greater than CriticalFreePercent.`，非法容量配置无法进入服务。
- 分级：以上为本地合成环境与 API 运行态校验；实际客户容量估算仍需按现场检查量、平均对象大小、并发与归档策略代入 §2 公式，并将示例中的应急预留按 §2 建议调至 1–5 GiB。
