# 存储生命周期与远程归档运维指南（M5）

本文档描述 ImagingFlow Gateway 1.1 的归档同步、远端校验、受保护清理与归档恢复机制、配置、API/UI 与故障排查。远端存储挂载要求见 [remote-storage.md](./remote-storage.md)，错误码与审计动作见 [logging-and-error-codes.md](./logging-and-error-codes.md)，API 变更见 [api-changelog.md](./api-changelog.md)。

## 1. 红线与默认值

- **远端同步成功并校验通过之前，绝不删除本地唯一副本。**
- 默认 `Storage:Archive:Enabled=false`、`Storage:CleanupEnabled=false`、`Storage:AllowCleanupWithoutArchive=false`：默认不归档、不清理。
- 高风险无归档清理必须同时满足：策略 `allowCleanupWithoutArchive=true`（需管理员二次确认）、License 状态为 `Valid`、卷锁与 Admission Control 允许；否则跳过并记录 `LICENSE_RESTRICTED`/`HIGH_RISK_NOT_ALLOWED` 等留痕。
- 清理采用“先持久化 `cleanup_job` 与每个对象的 `cleanup_record`，提交后再删除文件”的顺序；删除失败保留记录与状态并告警。
- 所有状态变化经数据库条件更新/事务完成，可在进程中断后安全续跑。

## 2. 归档同步（StorageSyncWorker）

### 2.1 任务与窗口

- `StorageSyncWorker` 是 WorkerHost 中的独立 `BackgroundService`，按 `Storage:Archive:PollIntervalSeconds` 轮询；失败/异常不会终止后台服务。
- 窗口按 Gateway 本地时区计算（`WindowStart` 左闭、`WindowEnd` 右开），支持跨日窗口；存储策略中的窗口可覆盖配置（需成对设置且开始早于结束）。
- 窗口内无活动任务时创建 `archive_job`（`Pending → Running`）；窗口结束不再启动新任务，当前分块写完后安全中断，记录 `resume_offset` 与 `ARCHIVE_WINDOW_ENDED`；进程停止时记录 `ARCHIVE_SHUTDOWN`。
- 同一时刻只允许一个活动归档任务（`Pending/Running`）。

### 2.2 候选与重试

- 候选条件：`local_storage_status=Persisted`、所有关联 `transfer_job` 均为 `Delivered`、无有效 `archive_copy`、无活动尝试、达到 `MinObjectAgeDays`、未超过尝试/退避上限，并受 `MaxObjectsPerBatch`/`MaxBytesPerBatch` 限制。
- 每次对象尝试写入 `archive_attempt`（开始/结束、结果、错误码与消息、已传输字节、续传偏移、远端校验和）。
- 失败按 `RetryBaseDelaySeconds` 指数退避，受 `RetryMaxDelaySeconds` 与 `MaxAttemptsPerObject` 限制；每次重试先核对远端文件大小，从有效偏移续传；偏移不合法时记录 `ARCHIVE_RESUME_OFFSET_INVALID`。

### 2.3 远端校验与状态提交

- 传输完成后比较远端文件大小与 SHA-256（`storage_object.checksum`）；仅当二者均一致时提交。
- 成功：`archive_copy.status=Verified`、写入 `verified_at`/`verified_size`，`storage_object.archive_status=Archived`、`archive_verified_at`，审计 `ARCHIVE_VERIFIED`。
- 失败：记录 `archive_copy.status=Failed` 与尝试错误（如 `ARCHIVE_SIZE_MISMATCH`、`ARCHIVE_CHECKSUM_MISMATCH`、`ARCHIVE_REMOTE_*`），本地文件保留，写告警 `archive_sync_failed` 与审计 `ARCHIVE_FAILED`，下个窗口重试。
- 中断：写告警 `archive_sync_interrupted`，保留续传偏移。

### 2.4 配置

| 配置键 | 默认 | 说明 |
|---|---|---|
| `Storage:Archive:Enabled` | `false` | 同步开关 |
| `Storage:Archive:RemoteRootPath` | 空 | 绝对路径挂载点 |
| `Storage:Archive:WindowStart` / `WindowEnd` | `03:00` / `06:00` | 本地时区同步窗口 |
| `Storage:Archive:ChunkSizeBytes` | `8388608` | 分块大小 |
| `Storage:Archive:OperationTimeoutSeconds` | `30` | 单次远端操作超时 |
| `Storage:Archive:MaxAttemptsPerObject` | `3` | 单对象最大尝试次数 |
| `Storage:Archive:RetryBaseDelaySeconds` / `RetryMaxDelaySeconds` | `30` / `3600` | 重试退避 |
| `Storage:Archive:PollIntervalSeconds` | `5` | 轮询间隔 |
| `Storage:Archive:MinObjectAgeDays` | `0` | 最小对象年龄 |
| `Storage:Archive:MaxObjectsPerBatch` / `MaxBytesPerBatch` | `1000` / `10737418240` | 批上限 |
| `Storage:Archive:RestoreJobRoutingMode` | `CurrentRules` | 恢复后任务路由模式 |

## 3. 受保护清理（CleanupWorker）

- `CleanupWorker` 随 WorkerHost 启动，按 `Storage:CleanupPollIntervalSeconds` 轮询；是否执行由存储策略 `cleanupEnabled` 与 `Storage:CleanupEnabled` 控制。
- 删除前防御性门禁：对象 `local_storage_status=Persisted`、保留期已到、任务已 `Delivered`、严格校验的 `Verified` 副本与一致的大小/校验和、本地路径落在 Spool 根目录内、卷锁与 Admission Control 允许。
- 无归档高风险模式（`mode=HighRiskNoArchive`）仅在策略允许且 License `Valid` 时执行；License 限制不影响已验证副本（`VerifiedCleanup`）门禁。
- 执行顺序：
  1. 创建 `cleanup_job`（含 mode/总字节/开始时间）与每个对象的 `cleanup_record`（`outcome=Pending`）并提交事务；
  2. 逐文件删除；
  3. 记录 `Deleted`/`Failed`、更新 `storage_object.local_storage_status=Deleted`/`local_deleted_at`、汇总 `deleted_count`/`failed_count` 并完成 `cleanup_job`。
- 重复执行幂等：已删除对象不再进入候选；已存在的清理记录与对象状态不会重复应用。
- 失败处理：写 `cleanup_delete_failed` 告警与 `CLEANUP_DELETE_FAILED` 审计，分类错误码 `CLEANUP_PERMISSION_DENIED`/`CLEANUP_IO_ERROR`/`CLEANUP_FILE_MISSING`/`CLEANUP_DELETE_FAILED`；状态不一致对象跳过并记录 `CLEANUP_SKIPPED` 与原因码（`COPY_NOT_VERIFIED`、`ARCHIVE_NOT_VERIFIED`、`ARCHIVE_SIZE_MISMATCH`、`ARCHIVE_CHECKSUM_MISMATCH`、`LOCAL_PATH_INVALID`、`LICENSE_RESTRICTED` 等）。
- 批限制：每批最多 `Storage:CleanupMaxObjectsPerBatch`（默认 1000）与 `Storage:CleanupMaxBytesPerBatch`（默认 10 GiB）。

## 4. 归档恢复（ArchiveRestoreService）

触发方式：`POST /api/v1/archive/restore`（`admin`/`operator`）或管理界面 `/Archive` 恢复表单。请求需提供 `studyInstanceUid` 与/或 `seriesInstanceUid`（合法 DICOM UID，仅数字与点、≤64）。

流程：

1. 参数与远端配置校验，调用适配器探测；未匹配到已验证副本返回 `ARCHIVE_COPY_NOT_FOUND`。
2. 按 Study/Series 选择 `archive_copy.status=Verified` 候选并按 `ObjectId` 去重（重复恢复不会重复创建对象）。
3. 对每个对象：下载到 `spool/restore/<restoreJobId>/<objectId>.part`，逐文件校验大小与 SHA-256；失败删除临时文件并记录审计/告警，不落位。
4. 校验通过后原子 `File.Move` 到 `spool/objects/...`，提交 `storage_object` 状态（`local_storage_status=Persisted`、`archive_status=Restored`、`local_deleted_at=null`），在事务内重建 `transfer_job` 并写 `ARCHIVE_RESTORED` 审计。
5. 路由模式：`None` 不重建任务；`CurrentRules` 按当前路由规则重新决策；`OriginalDestinations` 复用历史任务目标；已有相同目标的 `Pending/InProgress/RetryWait` 活动任务时不重复创建。
6. 幂等：对象已恢复（`Persisted` + `Restored`）时返回成功且不重复创建任务；提交前再次读取对象状态。
7. 失败：写 `ARCHIVE_RESTORE_FAILED` 审计与 `archive_restore_failed` 告警，原对象状态不变。错误码包括 `ARCHIVE_RESTORE_OBJECT_MISSING`、`ARCHIVE_RESTORE_INTEGRITY_FAILED`、`ARCHIVE_RESTORE_SIZE_MISMATCH`、`ARCHIVE_RESTORE_CHECKSUM_MISMATCH`、`ARCHIVE_RESTORE_FILE_MISSING`、`ARCHIVE_RESTORE_REMOTE_FAILED`、`ARCHIVE_RESTORE_LOCAL_FAILED`、`ARCHIVE_RESTORE_COMMIT_FAILED`。

## 5. API 与界面

### 5.1 API 端点

| 方法 | 路径 | 权限 | 说明 |
|---|---|---|---|
| GET | `/api/v1/archive/jobs` | Reader | 分页查询归档任务；支持 `status`、`page`、`pageSize`（1–200）、`sort`（`startedAt` 默认 desc、`id`、`status`）；非法查询 400 `ARCHIVE_QUERY_INVALID` |
| GET | `/api/v1/archive/jobs/{id}` | Reader | 归档任务详情与尝试记录；不存在 404 `ARCHIVE_JOB_NOT_FOUND` |
| POST | `/api/v1/archive/jobs/{id}/retry` | Operator | 人工触发同步重试，受窗口策略/活动任务/候选约束；映射 `ARCHIVE_SYNC_DISABLED`、`ARCHIVE_OUTSIDE_WINDOW`、`ARCHIVE_JOB_CONFLICT`、`ARCHIVE_NO_CANDIDATES` 等 |
| GET | `/api/v1/archive/copies/{sopInstanceUid}` | Reader | 查询对象远程副本与校验状态；非法 UID 400 `ARCHIVE_VALIDATION_FAILED`，不存在 404 `ARCHIVE_COPY_NOT_FOUND` |
| POST | `/api/v1/archive/restore` | Operator | 按 Study/Series 恢复；缺少/非法 UID 400 `ARCHIVE_RESTORE_REQUEST_INVALID`，未配置远端 503 `ARCHIVE_VALIDATION_FAILED`，无副本 404 `ARCHIVE_COPY_NOT_FOUND`，部分失败 200 响应体 `success=false` |
| GET | `/api/v1/cleanup/jobs` | Reader | 分页查询清理任务（含 M2 dry-run） |
| GET | `/api/v1/cleanup/jobs/{id}/records` | Reader | 查询清理任务逐对象记录 |
| POST | `/api/v1/cleanup/dry-run` | Operator | dry-run 评估（不删除文件） |

### 5.2 管理界面

- `/Archive` 页面（Reader 可访问）：归档任务分页表格（状态、窗口、进度）、任务详情与尝试、按 SOP Instance UID 查询已验证副本、清理任务列表与逐对象记录、以及按 Study/Series 恢复表单。
- 恢复与重试操作仅对 `admin`/`operator` 显示并允许提交；`readonly`/`auditor` 隐藏表单且 POST 返回 403。
- 页面支持中/英/西三语资源（`Resources/SharedResources*.resx`）。

## 6. 故障排查

| 现象 | 可能原因 | 处理 |
|---|---|---|
| 无归档任务生成 | `Storage:Archive:Enabled=false`、窗口外、无候选（未全部 `Delivered`/已有 Verified 副本/未达最小年龄）、存在活动任务 | 检查配置、存储策略窗口与候选条件；查询 `GET /api/v1/archive/jobs` |
| 归档任务失败 | 远端挂载不可达/权限不足/空间不足/超时；本地文件缺失或大小变化；远端大小或校验和不一致 | 按尝试记录错误码排查；参考 [remote-storage.md](./remote-storage.md)；本地文件保留，修复后下个窗口重试 |
| 归档任务一直运行 | 大批量对象跨窗口续传；远端写入缓慢 | 查看任务进度与 `archive_attempt.resume_offset`；调整批上限/分块/窗口 |
| 本地文件未被清理 | 策略 `cleanupEnabled=false`、无 Verified 副本、校验不一致、高风险模式未允许或 License 非 `Valid`、存在活动卷锁/未持锁 | 查看清理跳过原因与 `cleanup_record` 记录；确认 `archive_status=Archived` 且 `archive_copy=Verified` |
| 清理失败告警 | 文件只读/权限不足、IO 错误、文件已缺失、记录先落库后删除失败 | 按 `cleanup_record.error_code`（`CLEANUP_PERMISSION_DENIED`/`CLEANUP_IO_ERROR`/`CLEANUP_FILE_MISSING`）修复权限/磁盘；记录保留供审计 |
| 恢复返回无副本 | 未选中已验证副本或 UID 不匹配 | 用 `GET /api/v1/archive/copies/{sopInstanceUid}` 确认 `status=Verified` |
| 恢复失败 | 远端探测失败、下载校验不符、路径非法、提交失败 | 查看响应 `items` 中逐对象错误码与告警 `archive_restore_failed`；临时文件与空任务目录会被清理 |
| 恢复后任务重复 | 路由模式为 `None`、当前规则无匹配或目标已有活动任务 | 核对 `RestoreJobRoutingMode` 与 `transfer_job` 状态 |

验证命令示例：

```bash
curl -s -H "X-Api-Key: <reader-key>" "http://127.0.0.1:5080/api/v1/archive/jobs?page=1&pageSize=20&sort=startedAt:desc"
curl -s -H "X-Api-Key: <reader-key>" "http://127.0.0.1:5080/api/v1/archive/copies/1.2.840.10008.1.2"
curl -s -H "X-Api-Key: <reader-key>" "http://127.0.0.1:5080/api/v1/cleanup/jobs?page=1&pageSize=20"
curl -s -X POST -H "X-Api-Key: <operator-key>" -H "Content-Type: application/json" \
  -d '{"studyInstanceUid":"1.2.826.0.1.3680043.8.498.1"}' \
  "http://127.0.0.1:5080/api/v1/archive/restore"
```
