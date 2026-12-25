# 日志与错误码规范

本文档定义 ImagingFlow Gateway 的结构化日志字段、PHI 脱敏规则、错误码约定、DICOM 状态码映射与审计动作。对应技术方案第 8.1 节与工作台账 M0-T7。

## 1. 日志规范

### 1.1 输出方式

- 使用 `Microsoft.Extensions.Logging` 与 `[LoggerMessage]` 源生成（`partial` 类 + `static partial` 方法），禁止在热路径直接拼接日志字符串。
- 日志为结构化键值对，字段名使用 PascalCase 占位符（如 `{SopInstanceUid}`、`{ErrorCode}`）。
- 日志级别约定：
  - `Information`：生命周期与成功事件（Host 启动/停止、Association 接受、C-ECHO、C-STORE 接受、SCP 监听）。
  - `Warning`：可恢复或预期失败（Association 拒绝、C-STORE 拒绝、C-STORE 状态失败、超时、投递错误、解析失败）。
  - `Error`：未预期异常（C-STORE 未预期错误、投递循环失败、监听器异常）。
  - `Debug`：诊断细节（默认不输出）。

### 1.2 标准字段

| 字段 | 说明 | 示例 |
|---|---|---|
| `ServiceName` | 宿主服务名 | `ImagingFlow Gateway API` |
| `CorrelationId` | 单次 DICOM 连接/请求链路关联 ID（同一 Association 的日志共享） | `9f1c...` |
| `InstanceName` | 实例名（`Gateway:InstanceName`） | `ImagingFlow Gateway` |
| `ListenUrl` / `IpAddress` / `Port` | 监听地址与端口 | `127.0.0.1:11112` |
| `AeTitle` / `CallingAe` / `CalledAe` / `ExpectedAe` | DICOM AE Title | `IMAGINGFLOW` |
| `SopInstanceUid` | SOP Instance UID（非 PHI 标识） | `2.25.13961874915884477038.1.1.1` |
| `SizeBytes` | 对象字节数 | `4914` |
| `JobCount` | 创建的传输任务数 | `1` |
| `FailureKind` | 失败分类（`Validation`/`Storage`/`Routing`/`Persistence`/`Capacity`） | `Routing` |
| `ErrorCode` | 错误码（见第 2 节） | `NO_ROUTE` |
| `ErrorMessage` | 错误描述（不得包含 PHI） | `No routing rule matched the received object.` |
| `StatusCode` / `StatusDescription` | DICOM 状态码与描述 | `A700` / `Out of Resources` |
| `Retryable` | 是否可重试 | `True` |
| `Result` / `Source` / `Reason` | Association 拒绝结果/来源/原因 | `Permanent` / `ServiceUser` / `CalledAENotRecognized` |
| `TempFile` | 临时文件路径（仅服务端本地路径） | `/tmp/...` |
| `PollInterval` | Delivery Worker 轮询间隔 | `00:00:02` |
| `WorkerId` | 队列 Worker 唯一标识（实例 ID + `:w{index}`，≤200 字符） | `host:1234:abcd:w0` |
| `LeaseOwner` | 任务租约持有者（同 WorkerId） | `host:1234:abcd:w0` |
| `LeaseDuration` / `LeaseRenewInterval` | 租约时长与续租/回收扫描间隔 | `00:01:00` / `00:00:20` |
| `WorkerCount` | 调度 Worker 并发数 | `2` |
| `ReclaimedCount` | 一次过期租约回收扫描回收的任务数 | `1` |
| `Attempts` | 任务累计投递尝试次数（用于 Unknown/DeadLetter 日志与尝试记录） | `3` |
| `TargetStatus` / `ReasonCode` / `Outcome` | 后续迁移失败日志中的目标状态、迁移理由与迁移结果 | `RetryWait` / `UnknownRetry` / `ConcurrencyConflict` |
| `ReclaimedJobs` / `QuarantinedFiles` / `MissingObjectFiles` / `InvalidObjectPaths` | 启动 reconciliation 报告汇总计数（日志模板占位符分别为 `{ReclaimedCount}`/`{QuarantinedCount}`/`{MissingObjectCount}`/`{InvalidPathCount}`） | `1` / `3` / `1` / `0` |
| `HasSpoolFindings` | 启动 reconciliation 是否存在 M2 启动扫描发现项 | `True` / `False` |
| `SpoolRoot` / `SpoolScannedAt` | M2 启动扫描的 Spool 根目录与扫描时间 | `/var/lib/imagingflow/spool` / `2026-12-22T08:00:00Z` |

### 1.3 PHI 与秘密脱敏规则

日志**不得**记录：

- 患者姓名、患者 ID、AccessionNumber 等直接标识。
- 完整 DICOM Dataset 或 Pixel Data。
- 认证令牌、密码、私钥、连接字符串、远程归档凭据。
- 原始 UID 之外的敏感研究标识（导出/匿名化场景按技术方案 8.1 执行）。

允许记录：SOP Instance UID、SOP Class UID、Transfer Syntax UID、AE Title、对象大小、校验和、错误码、状态码、节点 Host/Port、任务/对象 ID。

诊断包默认脱敏：移除/替换患者姓名、患者 ID、AccessionNumber、原始 UID、原始 DICOM 值、日志中的 PHI、认证令牌、私钥与连接凭据；导出前执行 PHI/秘密扫描。

### 1.4 已实现日志事件

| 组件 | 级别 | 消息模板 |
|---|---|---|
| `ApiHost` | Information | `Starting {ServiceName} (instance {InstanceName}) on {ListenUrl}` |
| `GatewayWorkerService` | Information | `Worker host started. Service={ServiceName} Instance={InstanceName}` / `Worker host stopped. Service={ServiceName}` |
| `DicomScpHostedService` | Information | `DICOM SCP listening on {IpAddress}:{Port} with AE Title {AeTitle}` / `DICOM SCP stopped.` |
| `DicomScpHostedService` | Error | `DICOM SCP listener stopped with an error.` |
| `QueueSchedulerHostedService` | Information | `Queue scheduler started. InstanceId={InstanceId} WorkerCount={WorkerCount} LeaseDuration={LeaseDuration} LeaseRenewInterval={LeaseRenewInterval}` / `Queue scheduler reclaimed {ReclaimedCount} expired job lease(s).` / `Queue scheduler stopped.` |
| `QueueSchedulerHostedService` | Debug | `Queue worker renewed job lease. JobId={JobId} LeaseOwner={LeaseOwner}` |
| `QueueSchedulerHostedService` | Warning | `Queue worker lost job lease. JobId={JobId} LeaseOwner={LeaseOwner}` / `Queue worker lease renewal failed. JobId={JobId} LeaseOwner={LeaseOwner}` |
| `QueueSchedulerHostedService` | Error | `Queue scheduler reclaim scan failed.` / `Queue worker iteration failed. WorkerId={WorkerId}` |
| `GatewayCStoreScp` | Information | `Accepted association CorrelationId={CorrelationId} CallingAE={CallingAe} CalledAE={CalledAe} AcceptedContexts={AcceptedContexts} RejectedContexts={RejectedContexts}` / `Received C-ECHO request CorrelationId={CorrelationId}` / `C-STORE accepted CorrelationId={CorrelationId} SopInstanceUid={SopInstanceUid} SizeBytes={SizeBytes} Jobs={JobCount}` / `Permissive parsing mode accepted CorrelationId={CorrelationId} CallingAE={CallingAe}` / `Recorded permissive parsing audit event CorrelationId={CorrelationId} CallingAE={CallingAe} Resource={Resource} Description={Description}` |
| `GatewayCStoreScp` | Warning | `Rejected association CorrelationId={CorrelationId} CallingAE={CallingAe} CalledAE={CalledAe}: expected CalledAE={ExpectedAe}` / `Rejected association CorrelationId={CorrelationId} CallingAE={CallingAe}: no supported presentation context was proposed` / `Rejected C-STORE request CorrelationId={CorrelationId}: concurrent store limit {MaxConcurrentStores} reached` / `Received DICOM abort CorrelationId={CorrelationId} from {Source} with reason {Reason}` / `C-STORE rejected CorrelationId={CorrelationId} SopInstanceUid={SopInstanceUid} FailureKind={FailureKind} ErrorCode={ErrorCode} ErrorMessage={ErrorMessage}` / `Failed to quarantine unparsable C-STORE temp file CorrelationId={CorrelationId} TempFile={TempFile}` / `Permissive parsing mode could not be audited CorrelationId={CorrelationId} CallingAE={CallingAe}` |
| `GatewayCStoreScp` | Error | `DICOM connection closed with an error CorrelationId={CorrelationId}` / `C-STORE request failed with an unexpected error CorrelationId={CorrelationId}` / `Failed to parse a received C-STORE dataset CorrelationId={CorrelationId} TempFile={TempFile}` / `Failed to record permissive parsing audit event CorrelationId={CorrelationId} CallingAE={CallingAe} Resource={Resource}` |
| `TransferDeliveryProcessor` | Warning | `C-STORE delivery outcome is unknown for job {JobId} (SopInstanceUid={SopInstanceUid}, Attempts={Attempts}, ErrorCode={ErrorCode}); retrying with at-least-once semantics.` / `Transfer job {JobId} reached max attempts ({Attempts}) with error {ErrorCode}; moved to DeadLetter.` / `Follow-up transition for job {JobId} to {TargetStatus} with reason {ReasonCode} did not succeed (Outcome={Outcome}).` |
| `DicomStoreScu` | Warning | `C-STORE to {Host}:{Port} failed with status {StatusCode} ({StatusDescription}) Retryable={Retryable} CorrelationId={CorrelationId}` / `Association to {Host}:{Port} was rejected Result={Result} Source={Source} Reason={Reason} CorrelationId={CorrelationId}` / `Association to {Host}:{Port} was aborted before a C-STORE response was received CorrelationId={CorrelationId}` / `C-STORE to {Host}:{Port} was cancelled by timeout CorrelationId={CorrelationId}` / `C-STORE to {Host}:{Port} failed with an error CorrelationId={CorrelationId}` |
| `DicomEchoScu` | Warning | `C-ECHO to {Host}:{Port} failed with status {StatusCode} ({StatusDescription}) CorrelationId={CorrelationId}` / `Association to {Host}:{Port} was rejected Result={Result} Source={Source} Reason={Reason} CorrelationId={CorrelationId}` / `C-ECHO to {Host}:{Port} was cancelled by timeout CorrelationId={CorrelationId}` / `C-ECHO to {Host}:{Port} failed with an error CorrelationId={CorrelationId}` |
| `StartupReconciliationHostedService` | Information | `Startup reconciliation completed. ReclaimedJobs={ReclaimedCount} QuarantinedFiles={QuarantinedCount} MissingObjectFiles={MissingObjectCount} InvalidObjectPaths={InvalidPathCount} HasSpoolFindings={HasSpoolFindings} SpoolRoot={SpoolRoot} SpoolScannedAt={SpoolScannedAt}` |
| `StartupReconciliationHostedService` | Warning | `Startup reconciliation detected spool findings. QuarantinedFiles={QuarantinedCount} MissingObjectFiles={MissingObjectCount} InvalidObjectPaths={InvalidPathCount} SpoolRoot={SpoolRoot}` |
| `StartupReconciliationHostedService` | Error | `Startup reconciliation failed.`（记录异常后重新抛出） |
| `ApiHost` | Warning | `Metrics collection failed.`（`GET /api/v1/metrics` 采集异常，返回 `503 METRICS_UNAVAILABLE`） |
| `MetricsCollectionService` | Warning | `Periodic metrics refresh failed; the next scrape still reads live state.` |
| `AlertEvaluator` | Warning | `Alert evaluation step {Step} failed; evaluation continues on the next tick.` / `Alert triggered AlertType={AlertType} Severity={Severity} Message={Message}` |
| `AlertEvaluationService` | Warning | `Alert evaluation loop failed; retrying on the next tick.` |
| `DicomListenerHeartbeatService` | Warning | `Failed to persist DICOM listener heartbeat {SettingKey}: {Reason}` / `Failed to persist DICOM listener heartbeat {SettingKey}.` |
| `BackupService` | Information | 事件 4102：`备份完成：{BackupId}，迁移版本 {MigrationVersion}，备份目录 {BackupPath}` |
| `BackupService` | Warning | 事件 4104：`清理未完成备份目录失败：{BackupPath}` |
| `BackupService` | Error | 事件 4100：`启动 pg_dump 失败：{BackupId}`；4101：`pg_dump 失败：{BackupId}，退出码 {ExitCode}，错误：{StandardError}`；4103：`创建备份失败：{BackupId}` |
| `RestoreService` | Information | 事件 4113：`恢复完成：{BackupPath}，缺失 {MissingCount}，多余 {ExtraCount}，校验不符 {MismatchCount}` |
| `RestoreService` | Error | 事件 4110：`恢复前检查目标数据库失败`；4111：`pg_restore 失败：{BackupPath}，退出码 {ExitCode}，错误：{StandardError}`；4112：`启动 pg_restore 失败`；4114：`恢复后读取对象索引失败` |

## 2. 错误码规范

### 2.1 约定

- 错误码为大写 `SNAKE_CASE` 字符串，稳定、可检索、可映射到 UI 与告警。
- 错误码表示**失败原因分类**，不包含 PHI 或动态值。
- 失败时不得返回成功响应；持久化失败、路由失败（异常）、存储失败均返回 DICOM 失败状态并隔离对象；无匹配路由（`NO_ROUTE`）不视为接收失败，按 2.2.2 持久化并返回成功。
- 重试策略由错误码/状态码的可重试性决定（见 2.4）。

### 2.2 接收与入库（Ingestion / Storage / Routing / Persistence）

| 错误码 | 阶段 | 含义 | 可重试 | 处理 |
|---|---|---|---|---|
| `VALIDATION_FAILED` | Ingestion | 请求字段或 UID 校验失败 | 否 | 隔离临时文件，返回失败 |
| `SPOOL_WRITE_FAILED` | Storage | Spool 原子写入失败（IO/权限） | 否 | 隔离临时文件，返回 `ProcessingFailure`（`0110`），释放预留并写事件 |
| `RECEIVE_GUARD_ABORTED` | Storage Receive | 接收期间容量保护流中止关联 | 否 | Association Abort（不返回成功），清理残留、释放预留 |
| `STORAGE_PROTECTION_CRITICAL` | Storage Admission | 卷状态 Critical/Recovery/Offline 或容量探针不可用 | 否 | 拒绝 C-STORE（`0xA700`）并清理临时文件，写 `CapacityRejected` 事件 |
| `CAPACITY_RESERVATION_FAILED` | Storage Admission | 有效可用空间不足初始预留 | 否 | 拒绝 C-STORE（`0xA700`），写 `CapacityRejected` 事件 |
| `CAPACITY_EXHAUSTED` | Storage Admission/Receive | 增量预留不足或接收期间击穿应急预留 | 否 | 中止写入/关联，清理临时文件并释放预留，写事件 |
| `VOLUME_LOCK_NOT_HELD` | Storage Admission | 未持有 Spool 卷锁，准入控制禁用 | 否 | 拒绝接收 |
| `ROUTING_FAILED` | Routing | 路由引擎异常 | 否 | 隔离对象，返回失败 |
| `NO_ROUTE` | Routing | 无匹配路由（`RoutingDecision` 非命中；M3-T5 起不隔离） | 否 | 对象与 `storage_object` 正常持久化，`dicom_object.routing_status=NoRoute`，不创建 `transfer_job`，C-STORE 返回成功并写 `C_STORE_RECEIVED` 审计 |
| `NO_ROUTE_RULES` | Routing | 未配置任何启用路由规则（`RoutingDecision.Reason`） | 否 | 作为 `NO_ROUTE` 原因记录 |
| `NO_MATCHING_RULE` | Routing | 规则存在但无匹配（`RoutingDecision.Reason`） | 否 | 作为 `NO_ROUTE` 原因记录 |
| `PERSISTENCE_FAILED` | Persistence | 数据库事务失败 | 否 | 隔离对象，返回 `ProcessingFailure`（`0110`），释放预留并写事件 |
| `DUPLICATE_SOP_INSTANCE` | Persistence | SOP Instance UID 已存在 | 否 | 隔离对象，返回失败 |
| `C_STORE_PARSE_FAILED` | Dicom | 接收的 DICOM 数据集解析失败 | 否 | 隔离临时文件，返回 `ProcessingFailure` |
| `INVALID_DICOM_FILE` | Dicom | 文件不是合法 DICOM 文件（SCU 发送前校验） | 否 | 返回失败，不发起 Association |
| `UNSUPPORTED_SOP_CLASS` | Dicom | SOP Class 不在支持矩阵内（SCU 发送前校验 / SCP 接收校验） | 否 | 返回失败；SCP 返回 `SOPClassNotSupported`（`0122`） |
| `UNSUPPORTED_TRANSFER_SYNTAX` | Dicom | Transfer Syntax 不在支持矩阵内（SCU 发送前校验 / SCP 接收校验） | 否 | 返回失败；SCP 返回 `StorageCannotUnderstand`（`C000`） |
| `EMPTY_FILE` | Ingestion | 接收到的临时文件为空（0 字节） | 否 | 删除临时文件，返回 `ProcessingFailure`（`0110`） |
| `MAX_OBJECT_SIZE_EXCEEDED` | Ingestion | 对象大小超过 `Dicom:MaxObjectSizeBytes` | 否 | 删除临时文件，返回 `StorageStorageOutOfResources`（`A700`） |
| `INVALID_UID` | Ingestion | 数据集 UID 语法非法 | 否 | 删除临时文件，返回 `ProcessingFailure`（`0110`） |
| `SOP_INSTANCE_UID_MISMATCH` | Ingestion | `MediaStorageSOPInstanceUID` 与数据集 `SOPInstanceUID` 不一致 | 否 | 删除临时文件，返回 `ProcessingFailure`（`0110`） |
| `OBJECT_FILE_READ_FAILED` | Ingestion | 读取临时文件失败（IO/权限） | 否 | 删除临时文件，返回 `ProcessingFailure`（`0110`） |

### 2.2.0 分阶段容量拒绝矩阵（M2）

| 阶段 | 触发 | DICOM 状态 | 错误码 | 副作用 |
|---|---|---|---|---|
| C-STORE 请求开始 | 状态 Critical/Recovery/Offline 或探针不可用 | `0xA700` Out of Resources | `STORAGE_PROTECTION_CRITICAL` | 无落盘、无记录、写 `CapacityRejected` 事件、删除临时文件 |
| C-STORE 请求开始 | 初始预留失败（有效可用不足） | `0xA700` | `CAPACITY_RESERVATION_FAILED` | 无落盘、无记录、写事件、删除临时文件 |
| 接收中途 | 增量预留不足 / 击穿 Emergency Reserve（spool 写入回调） | `0xA700`（关联内正常返回） | `CAPACITY_EXHAUSTED` | 清理临时文件、释放预留、写事件 |
| 接收中途 | 网络流容量保护命中（`CapacityGuardNetworkStream`） | Association Abort（无成功） | `RECEIVE_GUARD_ABORTED` | 清理残留、释放预留、写 `ReceiveAborted` 事件 |
| 接收完成 | 超过 `MaxObjectSizeBytes` | `0xA700` | `MAX_OBJECT_SIZE_EXCEEDED` | 删除临时文件、释放预留、写事件 |
| 落盘/DB 失败 | IO 或事务失败 | `0x0110` Processing Failure | `SPOOL_WRITE_FAILED` / `PERSISTENCE_FAILED` | 隔离文件、释放预留、写事件 |

所有拒绝路径不返回成功、不产生 `dicom_object`/`storage_object`/`transfer_job` 记录；日志包含 `CorrelationId` 且不记录 PHI。

### 2.2.1 存储保护事件（`storage_protection_event.event_type`）

| 事件类型 | 说明 |
|---|---|
| `StateChanged` | 容量保护状态机迁移（Normal/Warning/Critical/Recovery） |
| `CapacityRejected` | 接收被容量/预留拒绝（`reason_code` 记录具体原因） |
| `ReceiveAborted` | 接收中途触及应急预留被中止 |
| `StartupConsistency` | 启动扫描一致性结果（缺失对象 `MISSING_OBJECT_FILE`、隔离的残留/孤儿文件等） |
| `CleanupDryRun` | 保留策略 dry-run 评估记录 |

### 2.2.2 路由决策与 NO_ROUTE（M3-T5）

- 规则条件字段（JSON 对象）：`sourceAeTitle`、`sopClassUid`、`modality`、`studyDescription`、`default`；匹配忽略大小写并去首尾空白，多条件按 AND 组合，元数据缺失时该条件不匹配；`default` 不可与其它条件混用。
- 决策顺序：先非默认规则（按 `Priority` 升序、同优先级按 `Id` 稳定排序），全部未命中后再按同样排序尝试 `default` 规则；命中第一条即决策，不合并多规则；非法条件规则被跳过。
- 命中写入：`transfer_job.route_rule_id` 与 `transfer_job.route_snapshot_hash`（规范化条件 JSON 的 SHA-256 大写十六进制，`varchar(128)`；规范化省略 null 值并按字段名排序）；`dicom_object.routing_status=Routed`、`dicom_object.route_rule_id`。多目标为每个目标生成独立任务。
- 无匹配时 `RoutingEngine` 返回 `NoRoute`（原因 `NO_ROUTE_RULES` 或 `NO_MATCHING_RULE`），`CStoreIngestionService` 仍持久化对象与 `storage_object`（`local_storage_status=Persisted`），`dicom_object.routing_status=NoRoute`、`route_rule_id=NULL`，不创建 `transfer_job`、不隔离文件，C-STORE 返回成功，正常写 `C_STORE_RECEIVED` 审计事件。
- 规则修改/停用只影响后续接收，既有 `transfer_job` 的 `route_rule_id` 与快照哈希保持不变。

### 2.3 投递（Delivery / Dicom SCU）

| 错误码 | 阶段 | 含义 | 可重试 | 处理 |
|---|---|---|---|---|
| `DESTINATION_UNAVAILABLE` | Delivery | 目标节点缺失、禁用或无 Host/Port | 否 | 任务置 `Failed` |
| `OBJECT_NOT_FOUND` | Delivery | 对象记录不存在 | 否 | 任务置 `Failed` |
| `INVALID_OBJECT_PATH` | Delivery | 存储相对路径非法（路径穿越/越界） | 否 | 任务置 `Failed` |
| `OBJECT_FILE_MISSING` | Delivery / SCU | Spool 文件不存在 | 否 | 任务置 `Failed` |
| `INVALID_REQUEST` | Dicom SCU | C-STORE 请求缺少必填字段 | 否 | 任务置 `Failed` |
| `ASSOCIATION_REJECTED` | Dicom SCU | 目标拒绝 Association | 否 | 任务置 `Failed` |
| `DELIVERY_TIMEOUT` | Delivery / SCU | 投递或 C-STORE 超时 | 是 | 重试直至 `MaxAttempts` |
| `DELIVERY_ERROR` | Delivery / SCU | 未预期投递异常 | 是 | 重试直至 `MaxAttempts` |
| `NO_RESPONSE` | Dicom SCU | 未收到 C-STORE 响应 | 是 | 重试直至 `MaxAttempts` |
| `ASSOCIATION_ABORTED` | Dicom SCU | Association 在收到 C-STORE 响应前被中断（无法确认目标是否接收） | 未知 | 记录尝试与 `Unknown`，按至少一次语义迁至 `RetryWait`；达上限迁至 `Failed` |
| `DELIVERY_UNKNOWN` | Delivery | 投递结果未知（无法确认目标是否已接收） | 未知 | 记录尝试与 `Unknown`，按至少一次语义迁至 `RetryWait`；达上限迁至 `Failed` |
| `DELIVERY_FAILED` | Delivery | 通用投递失败（发送结果缺失更具体错误码时归一） | 未知 | 按未知结果处理，记录 `DELIVERY_FAILED` 并进入 `RetryWait`（达上限 `Failed`） |
| `C_STORE_{StatusCode:X4}` | Dicom SCU | 目标返回非成功 DICOM 状态码，如 `C_STORE_A700`、`C_STORE_C000`、`C_STORE_0110`、`C_STORE_0213` | 见 2.4 | 可重试状态码按 Retryable 处理，其他失败状态码按 Permanent 直接 `Failed` |

### 2.3.0 错误分类与退避策略（M3-T3）

`DeliveryErrorClassifier` 将投递错误码与 DICOM 失败状态码归一为三类：

| 分类 | 错误码 / 状态码 | 流转 |
|---|---|---|
| `Permanent` | `DESTINATION_UNAVAILABLE`、`OBJECT_NOT_FOUND`、`INVALID_OBJECT_PATH`、`OBJECT_FILE_MISSING`、`INVALID_REQUEST`、`INVALID_DICOM_FILE`、`UNSUPPORTED_SOP_CLASS`、`UNSUPPORTED_TRANSFER_SYNTAX`、`ASSOCIATION_REJECTED`；`C_STORE_*` 解析出的其他失败状态码（如 `C_STORE_C000`） | `InProgress → Failed`，不进入重试等待 |
| `Retryable` | `DELIVERY_TIMEOUT`、`DELIVERY_ERROR`、`NO_RESPONSE`；`C_STORE_0110`、`C_STORE_0213`、`C_STORE_A7xx`（`0xA7xx` 资源类状态组） | 未达最大尝试次数：`InProgress → RetryWait`；达到：`InProgress → DeadLetter` |
| `Unknown` | `ASSOCIATION_ABORTED`、`DELIVERY_UNKNOWN` 及未识别/空错误码 | 记录 `Unknown` 尝试结果后经迁移服务进入 `RetryWait`（理由 `UnknownRetry`，日志记录 `SopInstanceUid` 便于排查重复投递）；达到最大尝试次数迁至 `Failed`（理由 `MaxAttemptsExceeded`，状态机无 `Unknown → DeadLetter` 迁移） |

- `RetryPolicy`：第 `attempt` 次失败后的等待时间按 `min(BaseRetryDelay × 2^(attempt-1), MaxRetryDelay) × (1 ± RetryJitterRatio)` 计算；指数上限为 30 次方，随机抖动值限制在 `[0,1]`，抖动比例为 0 时不调用随机源。
- 最大尝试次数：`Dicom:DeliveryMaxAttempts`；退避参数：`Delivery:BaseRetryDelaySeconds`（默认 5）、`Delivery:MaxRetryDelaySeconds`（默认 300）、`Delivery:RetryJitterRatio`（默认 0.2）。
- `attempts` 仅在每次实际投递尝试（含成功、永久失败、可重试失败与未知结果）时递增；`RetryWait` 到期后由队列调度器重新领取时不再额外递增，租约过期回收也不递增。
- Dead Letter 不删除源对象文件与 `dicom_object`/`storage_object` 记录，保留错误码、尝试记录与审计供人工重试/重放。
- 日志事件：`TransferDeliveryProcessor` 3301（Unknown 结果，含 `JobId`/`SopInstanceUid`/`Attempts`/`ErrorCode`）、3302（达到最大尝试次数进入 `DeadLetter`）、3303（后续迁移未成功，含 `TargetStatus`/`ReasonCode`/`Outcome`）；`DicomStoreScu` 对 Association 中断记录 Warning 日志并返回 `ASSOCIATION_ABORTED`。

### 2.3.1 C-ECHO（Dicom SCU / 节点探活 API）

| 错误码 | 阶段 | 含义 | 可重试 | 处理 |
|---|---|---|---|---|
| `INVALID_REQUEST` | Dicom SCU | C-ECHO 请求缺少 Host/Port/CallingAe/CalledAe | 否 | 返回失败 |
| `ASSOCIATION_REJECTED` | Dicom SCU | 目标拒绝 Association（如 Called AE 不识别） | 否 | 返回失败 |
| `ECHO_TIMEOUT` | Dicom SCU | C-ECHO 请求或 Association 请求超时 | 是 | 返回失败 |
| `ECHO_ERROR` | Dicom SCU | 未预期 C-ECHO 异常（如连接被拒绝） | 是 | 返回失败 |
| `NO_RESPONSE` | Dicom SCU | 未收到 C-ECHO 响应 | 是 | 返回失败 |
| `C_ECHO_{StatusCode:X4}` | Dicom SCU | 目标返回非成功 DICOM 状态码，如 `C_ECHO_0110` | 否 | 返回失败 |

C-ECHO 超时复用 `Dicom:DeliveryRequestTimeoutSeconds`（连接、Association 请求/释放与请求超时统一使用该值）。`POST /api/v1/nodes/{id}/echo` 成功返回 200 与 `NodeEchoResponse`；节点不存在返回 404 `NODE_NOT_FOUND`；节点为本地/禁用/缺少 Host 或 Port 返回 400 `VALIDATION_FAILED`；C-ECHO 失败返回 502 与统一错误响应 `ApiErrorResponse`（`code` 为上述错误码，`message`/`details` 格式见 2.3.7）。

### 2.3.2 任务状态迁移（Jobs/TransferJobStateMachine 与统一迁移服务）

`transfer_job` 的状态只能通过 `ITransferJobTransitionService` 迁移：先校验状态机矩阵，再以 `WHERE id = @id AND status = @expected` 条件更新（受影响行数 0 视为并发冲突），并在同一事务写入 `transfer_attempt`（投递场景）与 `audit_event`，刷新 `status_changed_at`。重复提交到当前状态视为幂等（不重复写尝试/审计）；非法迁移返回结构化失败，不抛未处理异常。

| 当前状态 | 允许迁移 |
|---|---|
| `Pending` | `InProgress`、`Cancelled` |
| `InProgress` | `Delivered`、`RetryWait`、`Failed`、`Unknown`、`DeadLetter`、`Pending`（租约过期回收） |
| `RetryWait` | `InProgress`、`Cancelled`、`DeadLetter` |
| `Unknown` | `RetryWait`、`Delivered`、`Failed` |
| `Failed` | `Pending`（人工重试） |
| `DeadLetter` | `Pending`（人工重放，需授权与限流） |
| `Delivered` / `Cancelled` | 终态，不可迁移 |

| 错误码 | 阶段 | 含义 | 处理 |
|---|---|---|---|
| `JOB_NOT_FOUND` | Jobs | 目标 `transfer_job` 不存在 | 返回结构化失败，不写尝试/审计 |
| `INVALID_STATE_TRANSITION` | Jobs | 当前状态到目标状态不在允许矩阵内（含终态迁移） | 返回结构化失败，不修改状态、不写尝试/审计 |
| `CONCURRENCY_CONFLICT` | Jobs | 条件更新受影响行数为 0（状态已被其他 Worker/操作并发修改） | 返回结构化失败，由调用方决定重试或放弃 |

迁移服务同时维护 `transfer_job` 字段：`status`、`status_changed_at`、`attempts`（仅投递尝试递增）、`next_retry_at`、`last_error_code`（截断至 64 字符）、`last_error_message`、清空 `lease_owner`/`lease_expires_at`；并新增 `created_at`、`route_rule_id`、`route_snapshot_hash`（路由决策快照，M3-T5 写入）。`DeadLetter` 不删除源对象。

任务级暂停不新增任务状态：暂停标记存于 `system_setting`，键为 `transfer_job.paused:{jobId:D}`、值为 `true`（`TransferJobPauseKeys`）；`TransferJobStore.ClaimNextAsync` 领取时排除已暂停任务。仅 `Pending`/`RetryWait` 任务可暂停/恢复；恢复即删除该键并写审计；重复暂停/恢复幂等返回、不重复写审计；取消成功时清理暂停键（不额外写暂停审计）；状态离开 `Pending`/`RetryWait` 或进入终态时不保留暂停语义。启动 reconciliation（`StartupReconciliationService`）仅做任务级：回收 `InProgress` 过期租约（`QUEUE_SCHEDULER`）、读取 M2 `SpoolStartupHostedService` 已生成的 `ISpoolScanReportProvider` 最近报告并汇总为 `StartupReconciliationReport`，不重复扫描/隔离、不重复标记缺失对象或写重复事件。

### 2.3.3 节点管理 API（Nodes.Registry）

| 错误码 | HTTP | 含义 |
|---|---|---|
| `VALIDATION_FAILED` | 400 | 节点字段校验失败（Name/AeTitle/Host/Port/Role） |
| `NODE_NOT_FOUND` | 404 | 节点不存在 |
| `DUPLICATE_AE_TITLE` | 409 | AE Title 已存在（大小写不敏感） |
| `LOCAL_NODE_EXISTS` | 409 | 已存在本地节点 |
| `DUPLICATE_ENDPOINT` | 409 | 远端节点 Host:Port 已存在 |
| `NODE_OPERATION_FAILED` | 400 | 节点操作失败兜底错误码 |

### 2.3.4 任务查询与人工操作 API（Jobs / ApiHost）

| 端点 | 语义 |
|---|---|
| `GET /api/v1/jobs` | 查询参数 `status`（仅枚举名称，忽略大小写，拒绝纯数字；非法 400 `JOB_QUERY_INVALID`）、`destinationId` / `objectId`（非空 GUID；非法 400 `JOB_QUERY_INVALID`）、`page`（默认 1，≥1 整数）、`pageSize`（默认 50，1–200 整数）、`sort`（`createdAt` 默认 desc、`statusChangedAt`、`id`，格式 `field[:asc|desc]`）；非法分页或排序 400 `JOB_QUERY_INVALID`；响应分页对象 `{ items, page, pageSize, total }` |
| `GET /api/v1/jobs/{id}` | 返回 `JobDetailsResponse`（含 `dicomObject`、`destination`、`routing{routeRuleId, routeSnapshotHash}`、`paused`、按 `startedAt` 升序的 `attemptHistory`）；不存在 404 `JOB_NOT_FOUND` |
| `POST /api/v1/jobs/{id}/retry` | 仅 `Failed`/`DeadLetter` → `Pending`、`Unknown` → `RetryWait`，理由 `MANUAL_RETRY`，清空 `NextRetryAt`，不立即新增 `transfer_attempt` 也不递增 `attempts`；后续实际投递生成新尝试记录；其他状态 409 `JOB_INVALID_STATE`；写入审计 `TRANSFER_JOB_RETRIED` |
| `POST /api/v1/jobs/{id}/cancel` | 仅 `Pending`/`RetryWait` → `Cancelled`，理由 `MANUAL_CANCEL`；成功或幂等后清理暂停键并返回最新详情；其他状态 409 `JOB_INVALID_STATE`；写入审计 `TRANSFER_JOB_CANCELLED` |
| `POST /api/v1/jobs/{id}/pause` | 仅 `Pending`/`RetryWait` 可暂停（写 `system_setting` 键 `transfer_job.paused:{id:D}`，不改状态）；重复暂停幂等返回 `Outcome=Idempotent` 不重复审计；写入审计 `TRANSFER_JOB_PAUSED` |
| `POST /api/v1/jobs/{id}/resume` | 仅 `Pending`/`RetryWait` 可恢复（删除暂停键）；未暂停时幂等返回 `Outcome=Idempotent` 不重复审计；写入审计 `TRANSFER_JOB_RESUMED` |

- 操作成功或幂等返回 200 `JobOperationResponse`（`{outcome: "Success"|"Idempotent", job: JobDetailsResponse}`）；任务不存在返回 404 `JOB_NOT_FOUND`；`JOB_INVALID_STATE` 与并发冲突 `JOB_OPERATION_CONFLICT` 返回 409；错误响应为统一错误体 `ApiErrorResponse`（`{ code, message, details }`，见 2.3.7）。
- 审计操作者来自当前请求主体名称（`HttpContext.User.Identity?.Name`），空白时回退 `API`，否则去除首尾空白并截断至 200 字符；空操作者抛出 `ArgumentException`。
- 暂停/恢复审计动作：`TRANSFER_JOB_PAUSED`、`TRANSFER_JOB_RESUMED`，Resource 为 `transfer_job:{JobId}`，Outcome 为 `Success`。

### 2.3.5 路由规则与对象查询 API（M3-T5 / M4-T2）

路由规则 API（`/api/v1/routes`）：

| 端点 | 语义 |
|---|---|
| `GET /api/v1/routes` | 查询参数 `page`（默认 1）、`pageSize`（默认 50，1–200）、`sort`（`priority` 默认 asc、`id`）；非法参数 400 `QUERY_INVALID`；响应分页对象 `{ items, page, pageSize, total }` |
| `GET /api/v1/routes/{id}` | 返回单条规则；不存在 404 `ROUTE_NOT_FOUND` |
| `POST /api/v1/routes` | 创建规则（`priority`、`conditions`、`destinationIds`、`enabled` 默认 true）；成功 201 并带 `Location`；校验失败 400 `VALIDATION_FAILED`；优先级被其他规则占用 409 `ROUTE_PRIORITY_CONFLICT` |
| `PATCH /api/v1/routes/{id}` | 部分更新（未提供字段保持原值）；成功 200；不存在 404 `ROUTE_NOT_FOUND`；校验失败 400 `VALIDATION_FAILED`；优先级冲突 409 `ROUTE_PRIORITY_CONFLICT` |
| `DELETE /api/v1/routes/{id}` | 成功 204；不存在 404 `ROUTE_NOT_FOUND` |

规则校验：`priority >= 0`；`destinationIds` 非空、不含空 GUID 并去重；`conditions` 必须为合法 JSON 对象且只含条件白名单字段（类型正确、非空对象、`default: true` 不可与其它条件混用）；优先级全局唯一。兜底错误码 `ROUTE_OPERATION_FAILED`（400）。
节点列表 `GET /api/v1/nodes` 同样使用 `page`/`pageSize`/`sort`（`name` 默认 asc、`id`、`aeTitle`），非法参数 400 `QUERY_INVALID`，响应 `{ items, page, pageSize, total }`。

对象查询 API（`/api/v1/objects`）：

| 端点 | 语义 |
|---|---|
| `GET /api/v1/objects` | 查询参数 `routingStatus`（`Pending`/`Routed`/`NoRoute`，忽略大小写）、`page`（默认 1）、`pageSize`（默认 50，1–200）、`sort`（`receivedAt` 默认 desc、`id`、`sizeBytes`）；非法参数 400 `OBJECT_QUERY_INVALID`；响应分页对象 `{ items, page, pageSize, total }` |
| `GET /api/v1/objects/{id}` | 返回 `ObjectSummaryResponse`（UID、Modality、大小、SHA-256、来源 AE、接收时间、`routingStatus`、`routeRuleId`、`localStorageStatus`、`archiveStatus`、`jobCount`）；不存在 404 `OBJECT_NOT_FOUND` |

错误响应统一为 `ApiErrorResponse`（`code`/`message`/`details`，见 2.3.7）。

### 2.3.6 认证、用户与令牌 API（M4-T1）

认证与用户端点（`/login`、`/logout`、`/api/v1/auth/*`）：

| 端点 | 授权 | 语义 |
|---|---|---|
| `GET /login` | 匿名 | 返回登录页面 HTML（含 `username`/`password` 表单） |
| `POST /login` | 匿名 | 表单认证；成功写会话 Cookie（`HttpOnly`、`SameSite=Strict`、HTTPS 时 `Secure`）并 302 重定向 `/`；失败（含禁用/锁定）返回 401；写入 `auth.login` 审计（`Success`/`Failure`） |
| `POST /logout` | Reader | 写 `auth.logout` 审计、清除会话 Cookie 并 302 重定向 `/login` |
| `GET /api/v1/auth/me` | Reader | 返回当前用户名、角色、认证方式（`Cookies`/`ApiKey`）、令牌 ID（API Key 时）与 `mustChangePassword` |
| `GET /api/v1/auth/users` | Admin | 返回用户分页列表（不含密码哈希）；支持 `page`/`pageSize`/`sort`（`userName` 默认 asc、`role`、`createdAt`）；非法参数 400 `AUTH_VALIDATION_FAILED` |
| `POST /api/v1/auth/users` | Admin | 创建用户，成功 201；重复 409 `AUTH_USER_EXISTS`；非法参数 400 `AUTH_VALIDATION_FAILED`；审计 `auth.user.create` |
| `POST /api/v1/auth/users/{userName}/role` | Admin | 修改角色；审计 `auth.user.role_change` |
| `POST /api/v1/auth/users/{userName}/enabled` | Admin | 启用/禁用用户；审计 `auth.user.enabled_change` |
| `POST /api/v1/auth/users/{userName}/password` | Admin | 重置密码并解除锁定；审计 `auth.user.password_reset` |
| `GET /api/v1/auth/tokens` | Admin | 返回令牌元数据分页列表（不含哈希、盐与原始令牌）；支持 `page`/`pageSize`/`sort`（`createdAt` 默认 desc、`name`、`expiresAt`）；非法参数 400 `AUTH_VALIDATION_FAILED` |
| `POST /api/v1/auth/tokens` | Admin | 创建令牌，成功 201 且仅此响应返回一次原始令牌 `ifg_<prefix8>_<secret64hex>`；校验失败 400 `AUTH_VALIDATION_FAILED`；审计 `auth.token.create` |
| `DELETE /api/v1/auth/tokens/{id}` | Admin | 吊销令牌，成功或幂等 204；不存在 404 `AUTH_TOKEN_NOT_FOUND`；审计 `auth.token.revoke` |

- 认证方式：会话 Cookie（默认名 `imagingflow.session`）或 `X-Api-Key` 请求头携带原始令牌；令牌库仅保存盐与 `SHA256(salt || secret)` 摘要。
- 未认证请求访问受保护端点返回 401（API Key 失败附带 `WWW-Authenticate: ApiKey`）；已认证但策略不满足返回 403 并写 `auth.authorization.denied` 审计（`Outcome=Denied`）。
- 角色与策略：`admin` 满足全部策略；`operator` 满足 Operator/Reader；`readonly` 满足 Reader；`auditor` 满足 Reader/Auditor（Auditor 策略允许 `admin`/`auditor`）。读端点要求 Reader，写/操作端点要求 Operator，用户与令牌管理要求 Admin。
- 密码哈希格式 `PBKDF2$SHA256$iterations$saltB64$hashB64`（默认 210000 次，可配置 10000–1000000）；连续失败达到 `Auth:LockoutMaxAttempts`（默认 5）后锁定 `Auth:LockoutMinutes`（默认 15）分钟，登录失败/锁定/禁用统一返回 401 并写 `auth.login` Failure 审计。
- 引导管理员：仅当用户表为空且配置 `Auth:BootstrapAdminUser`/`Auth:BootstrapAdminPasswordHash` 时创建，默认 `MustChangePassword=true`，审计 `auth.bootstrap`（Actor=`system`）且后续启动不重复创建。

### 2.3.7 统一 API 约定（M4-T2）

- 错误响应统一为 `ApiErrorResponse` JSON：`{ "code": "<错误码>", "message": "<描述>", "details": ["<字段错误>", ...] }`；`details` 为空时返回空数组；HTTP 状态码语义不变（400 参数/查询非法、401 未认证、403 越权、404 不存在、409 冲突、502 上游 DICOM 失败）。旧字段 `errorCode`/`errorMessage`/`errors` 已移除。
- 列表端点统一分页参数：`page`（默认 1，≥1 整数）、`pageSize`（默认 50，1–200 整数）、`sort`（`field` 或 `field:asc|desc`，字段名与方向忽略大小写，省略方向默认 `asc`，字段必须属于端点白名单）；非法 `page`/`pageSize`（非整数、越界或 `page × pageSize` 溢出 `Int32`）、未知排序字段或非法方向均返回 400 与对应错误码，`pageSize` 超限不再截断为 200。
- 列表响应统一为 `{ "items": [...], "page": 1, "pageSize": 50, "total": 123 }`，`total` 为过滤后的总条数（非当前页条数）；节点、路由、用户、令牌在内存排序分页，对象、任务、存储事件、清理任务与审计在持久化查询层排序分页。

| 端点 | 过滤参数 | `sort` 白名单（默认） | 400 错误码 |
|---|---|---|---|
| `GET /api/v1/nodes` | — | `name`（asc）、`id`、`aeTitle` | `QUERY_INVALID` |
| `GET /api/v1/routes` | — | `priority`（asc）、`id` | `QUERY_INVALID` |
| `GET /api/v1/objects` | `routingStatus`（`Pending`/`Routed`/`NoRoute`，忽略大小写） | `receivedAt`（desc）、`id`、`sizeBytes` | `OBJECT_QUERY_INVALID` |
| `GET /api/v1/jobs` | `status`（枚举名，忽略大小写，拒绝纯数字）、`destinationId`、`objectId`（GUID） | `createdAt`（desc）、`statusChangedAt`、`id` | `JOB_QUERY_INVALID` |
| `GET /api/v1/storage/events` | `from`/`to`（ISO-8601，闭区间，`from <= to`）、`eventType` | `occurredAt`（desc）、`id`、`eventType` | `STORAGE_VALIDATION_FAILED` |
| `GET /api/v1/cleanup/jobs` | — | `startedAt`（desc）、`id`、`status` | `STORAGE_VALIDATION_FAILED` |
| `GET /api/v1/auth/users` | — | `userName`（asc）、`role`、`createdAt` | `AUTH_VALIDATION_FAILED` |
| `GET /api/v1/auth/tokens` | — | `createdAt`（desc）、`name`、`expiresAt` | `AUTH_VALIDATION_FAILED` |
| `GET /api/v1/audit-events` | `from`/`to`、`actor`、`action`、`resource`（去首尾空白后精确匹配）、`outcome`（`Success`/`Failure`/`Denied`） | `timestamp`（desc）、`id`、`actor`、`action` | `AUDIT_QUERY_INVALID` |
| `GET /api/v1/alerts` | — | `triggeredAt`（desc）、`alertType`、`severity` | `QUERY_INVALID` |

- 审计查询端点 `GET /api/v1/audit-events`：要求策略 `GatewayPolicies.Auditor`（`admin`/`auditor` 可读，未认证 401，其他已认证角色 403 并写 `auth.authorization.denied` 审计）；返回 `{ items, page, pageSize, total }`，`items` 仅含元数据 `{ id, actor, action, resource, timestamp, outcome }`，不返回请求体、PHI、令牌或密码等秘密。
- 指标端点 `GET /api/v1/metrics`（M4-T4）：要求 `Reader` 策略；返回 Prometheus 文本 `Content-Type: text/plain; version=0.0.4; charset=utf-8`；可选 `format` 仅接受 `prometheus`（忽略大小写与首尾空白），其他值 400 `QUERY_INVALID`（`details` 含 `format must be 'prometheus'.`）；采集异常（如 Spool 卷快照不存在）返回 503 `METRICS_UNAVAILABLE` 并写 `ApiHost` Warning 日志；`Observability:MetricsEndpointEnabled=false` 时不映射该端点。每次请求实时采集，后台按 `Observability:MetricsRefreshIntervalSeconds` 周期刷新；指标清单、标签白名单与禁止 UID 约定见 [operations.md](./operations.md) 第 2 节。
- 告警查询端点 `GET /api/v1/alerts`（M4-T4）：要求 `Reader` 策略；支持 `page`/`pageSize` 与 `sort`（`triggeredAt` 默认 desc、`alertType`、`severity`）；非法参数 400 `QUERY_INVALID`；响应 `{ items: [{ id, alertType, dedupKey, severity, message, status, triggeredAt }], page, pageSize, total, storageCritical }`，`storageCritical` 为只读字段（`{ isCritical, status, volumeId, reasonCode, latestStateChangedAt }`，直接读取 `storage_protection_event` 最近一条 `StateChanged`，不重复写事件或告警）。
- 健康检查端点：`GET /health/live` 恒 200（`{ status: "ok", service }`）；`GET /health/ready` 聚合 `database`/`spool`/`dicom_listener`，有 `Unhealthy` 返回 503 与 `status="unhealthy"`，仅存在 `Degraded` 返回 200 与 `status="degraded"`，全部 `Healthy` 返回 200 与 `status="ready"`；各检查项错误码与超时见 [operations.md](./operations.md) 第 3 节。
- OpenAPI 文档：`GET /openapi/v1.json` 匿名可访问（OpenAPI `3.1.1`，由 `Microsoft.AspNetCore.OpenApi` 10.0.16 生成），覆盖全部 `/api/v1` 路径（含 M4-T4 新增的指标与告警端点）；契约测试校验文档可生成且包含全部端点。
- M4-T4 新增/补充 API 错误码：`METRICS_UNAVAILABLE`（503，指标采集失败）、`QUERY_INVALID`（400，指标 `format` 非法与告警分页/排序非法，复用 M4-T2 既有错误码）。
- M4-T5 端点与错误码（均要求 `Admin` 策略，非 `admin` 角色 401/403 并写 `auth.authorization.denied` 审计）：
  - `POST /api/v1/backup`：失败 `BACKUP_FAILED` / `BACKUP_PROCESS_FAILED`（500）、`BACKUP_TIMEOUT`（504）。
  - `POST /api/v1/restore`：请求体 `{ backupPath, force }`，缺少/空 `backupPath` 返回 400 `VALIDATION_FAILED`；恢复错误映射：`RESTORE_BACKUP_NOT_FOUND`（404）；`RESTORE_MANIFEST_INVALID`、`RESTORE_INTEGRITY_FAILED`（400）；`RESTORE_TARGET_NOT_EMPTY`、`RESTORE_MIGRATION_INCOMPATIBLE`、`RESTORE_SPOOL_NOT_WRITABLE`（409）；`RESTORE_TIMEOUT`（504）；`RESTORE_PROCESS_FAILED`、`RESTORE_FAILED`、`RESTORE_VERIFICATION_FAILED`（500）。
  - `GET /api/v1/config/export`：返回脱敏配置快照，不含秘密。
  - `POST /api/v1/config/import`：结构/Schema/取值校验失败返回 400 `CONFIG_INVALID`（`details` 列出错误）；成功仅返回归一化快照，不热更新运行配置。
  - 上述端点不新增审计动作；备份/恢复进程日志不记录连接密码或完整连接串。

### 2.3.8 离线 License 状态与授权边界（M4B-T3）

- 端点 `GET /api/v1/license`：要求 `Reader` 及以上（未认证 401）；响应 `{ status, inGracePeriod, issuedAt, expiresAt, gracePeriodEndsAt, features: [{ feature, enabled, accessMode, reasonCode }], reasonCode }`；`status` 为 `missing`/`valid`/`expired`/`invalid`，`accessMode` 为 `full`/`readOnly`/`disabled`；不返回客户名、客户编号、原始 payload、签名或公钥材料。配置与离线激活见 [licensing.md](./licensing.md)。
- License 状态/失败原因码（`reasonCode`）：

| 原因码 | 类别 | 含义 |
|---|---|---|
| `LICENSE_VALID` | 状态 | 验签通过且在有效期内 |
| `LICENSE_MISSING` | 状态/失败 | 未配置路径、文件不存在或路径不是普通文件 |
| `LICENSE_EXPIRED` | 状态 | 验签通过且已过期并超出宽限期（或宽限期为 0） |
| `LICENSE_EXPIRED_GRACE_PERIOD` | 状态 | 验签通过、已过期但处于宽限期内 |
| `LICENSE_FILE_READ_FAILED` | 失败 | 文件读取/路径访问异常 |
| `LICENSE_FORMAT_INVALID` | 失败 | JSON 格式、字段集合/类型/范围/长度或时间非法 |
| `LICENSE_SIGNATURE_INVALID` | 失败 | Ed25519 验签失败（含篡改）或签名格式非法 |
| `LICENSE_PUBLIC_KEY_INVALID` | 失败 | 公钥长度/编码非法或不是合法非 identity 素数阶点 |
| `CORE_CAPABILITY_PROTECTED` | 功能决策 | 核心能力始终 `enabled=true/accessMode=full`，不查询 License 服务 |
| `LICENSE_FEATURE_ENABLED` | 功能决策 | 商业功能已授权且 License 有效，`full` |
| `LICENSE_FEATURE_NOT_GRANTED` | 功能决策 | License 未授权该商业功能，`disabled` |
| `LICENSE_UNKNOWN_FEATURE` | 功能决策 | 未知功能标识，`disabled` |

- 告警类型（`alert_event.alert_type`）：`license_expired`（宽限期内 `warning`/去重键 `license_expired_grace_period`，超出宽限期 `critical`/`license_expired_disabled`，冷却后持续）；`license_invalid`（`critical`/去重键 `license_invalid`）；`missing`/`valid` 不告警。告警消息只包含原因码，不包含 payload/签名/客户信息。
- License 失效不门控核心能力（容量保护、持久化成功语义、Verified-before-Cleanup、脱敏 Fail-Closed、审计、C-ECHO/C-STORE、任务恢复、保留 dry-run）。

### 2.3.9 脱敏诊断包（M4B-T4）

- 端点 `GET /api/v1/diagnostics/bundle`：要求 `Admin` 策略（未认证 401，非 `admin` 403 并写 `auth.authorization.denied` 审计）；成功返回 `application/zip`（`diagnostics-{bundleId}.zip`）。包内文件白名单、脱敏规则、扫描类别与限制见 [diagnostics.md](./diagnostics.md)。
- 包内文件：`version.json`、`configuration.json`、`database.json`、`health.json`、`license.json`、`log-summary.json`、`metrics.json`、`manifest.json`；配置仅含白名单键 + `isSet` + 非敏感值，日志仅含时间窗/层级/安全错误码计数并使用匿名文件标识 `logs/log-NNN.log`，指标仅含聚合计数。
- 扫描类别（`findings[].category`）：`phi_pattern`（患者姓名/ID/SSN/AccessionNumber/出生日期等）、`dicom_uid`（`1.2.840.10008.*` 与 `2.25.*` 原始 UID）、`token_or_secret`（网关 API 令牌/Bearer/JWT/密码与秘密键值）、`private_key`（PEM 私钥块）、`connection_string`（ADO.NET 连接串/PostgreSQL URI）；同时扫描文本正则与 JSON 属性名，命中即阻断，正则超时按命中处理（Fail-Closed）。
- 阻断响应为 `409`，`{ code: "DIAGNOSTICS_BUNDLE_BLOCKED", message, findings: [{ file, category }] }`，仅返回匿名文件标识与类别，不回显命中原值或绝对路径；异常统一返回 `503` `DIAGNOSTICS_BUNDLE_UNAVAILABLE`，日志仅记录异常类型名。
- 诊断包导出失败日志：`ApiHost` `Error` `Diagnostics bundle export failed ({ExceptionType}).`，不输出异常消息与堆栈。

| 错误码 | HTTP | 含义 | 处理 |
|---|---|---|---|
| `DIAGNOSTICS_BUNDLE_BLOCKED` | 409 | 包内文件命中 PHI/UID/令牌/私钥/连接字符串扫描规则 | 按 `findings` 清理来源数据后重试；不返回 ZIP、不泄露原值 |
| `DIAGNOSTICS_BUNDLE_UNAVAILABLE` | 503 | 诊断包构建异常（临时目录/IO 等） | 检查服务日志与临时目录/磁盘可用性 |

### 2.3.10 存储生命周期、归档与恢复（M5）

| 错误码 | 阶段 | HTTP/场景 | 含义与处理 |
|---|---|---|---|
| `ARCHIVE_INVALID_QUERY` | API | 400 | 归档任务查询参数非法 |
| `ARCHIVE_JOB_NOT_FOUND` | API | 404 | 归档任务不存在 |
| `ARCHIVE_COPY_NOT_FOUND` | API | 404 | SOP 对应归档副本不存在，或恢复未匹配到 Verified 副本 |
| `ARCHIVE_VALIDATION_FAILED` | API | 400/503 | 副本查询 UID 非法；恢复时远端根路径未配置（503） |
| `ARCHIVE_RESTORE_REQUEST_INVALID` | API | 400 | 恢复请求缺少 Study/Series 或 UID 非法 |
| `ARCHIVE_SYNC_DISABLED` | 调度/API | 409 | `Storage:Archive:Enabled=false` 或配置禁用 |
| `ARCHIVE_OUTSIDE_WINDOW` | 调度/API | 409 | 不在本地同步窗口（或策略窗口）内 |
| `ARCHIVE_JOB_CONFLICT` | 调度/API | 409 | 已存在活动归档任务，或目标任务仍处于活动状态 |
| `ARCHIVE_NO_CANDIDATES` | 调度/API | 409 | 当前无满足条件的归档候选 |
| `ARCHIVE_JOB_RETRIED` | 审计 | — | 审计动作：人工重试已创建新归档任务 |
| `ARCHIVE_WINDOW_ENDED` | 尝试 | — | 窗口结束安全中断当前对象并记录续传偏移 |
| `ARCHIVE_SHUTDOWN` | 尝试 | — | 宿主停止导致中断，保留续传偏移 |
| `ARCHIVE_LOCAL_FILE_MISSING` / `ARCHIVE_LOCAL_SIZE_MISMATCH` | 尝试 | — | 本地 Spool 文件缺失或大小与 `storage_object` 不一致 |
| `ARCHIVE_RESUME_OFFSET_INVALID` | 尝试 | — | 续传偏移与远端/本地状态不一致 |
| `ARCHIVE_REMOTE_PROBE_FAILED` | 尝试 | — | 远端探测失败（不可达/无权限/容量不足/路径非法） |
| `ARCHIVE_STATE_CONFLICT` | 尝试 | — | 并发状态变化导致提交/更新冲突 |
| `ARCHIVE_SIZE_MISMATCH` / `ARCHIVE_CHECKSUM_MISMATCH` / `ARCHIVE_REMOTE_READ_FAILED` | 尝试 | — | 远端大小、哈希校验失败或远端读取失败；不更新为 Archived |
| `ARCHIVE_REMOTE_NOT_CONFIGURED` | 恢复 | 503 | 未配置远端根路径 |
| `ARCHIVE_RESTORE_OBJECT_MISSING` | 恢复 | — | `dicom_object`/`storage_object` 元数据缺失 |
| `ARCHIVE_RESTORE_INTEGRITY_FAILED` | 恢复 | — | 副本元数据与本地记录不一致，或恢复文件大小/哈希校验失败 |
| `ARCHIVE_RESTORE_SIZE_MISMATCH` / `ARCHIVE_RESTORE_CHECKSUM_MISMATCH` / `ARCHIVE_RESTORE_FILE_MISSING` | 恢复 | — | 临时文件大小、SHA-256 或文件存在性校验失败 |
| `ARCHIVE_RESTORE_REMOTE_FAILED` / `REMOTE_*` | 恢复 | — | 远端下载失败；`items[].errorCode` 保留远端分类错误码 |
| `ARCHIVE_RESTORE_LOCAL_FAILED` | 恢复 | — | 本地路径非法/越界或原子移动失败 |
| `ARCHIVE_RESTORE_COMMIT_FAILED` / `ARCHIVE_RESTORE_FAILED` | 恢复 | — | 状态/任务提交失败或部分对象失败（`success=false`） |
| `NO_VERIFIED_COPY` / `COPY_NOT_VERIFIED` / `ARCHIVE_NOT_VERIFIED` / `ARCHIVE_SIZE_MISMATCH` / `ARCHIVE_CHECKSUM_MISMATCH` / `ARCHIVE_COPY_MISMATCH` | 清理 | 跳过原因 | 清理前防御性门禁发现缺少或不一致的已验证归档副本 |
| `LOCAL_PATH_INVALID` / `LICENSE_RESTRICTED` / `HIGH_RISK_NOT_ALLOWED` / `VOLUME_LOCK_NOT_HELD` | 清理 | 跳过原因 | 本地路径未通过穿越校验、高风险模式 License 非 Valid、策略未允许或卷锁未持有 |
| `CLEANUP_DELETE_FAILED` / `CLEANUP_PERMISSION_DENIED` / `CLEANUP_IO_ERROR` / `CLEANUP_FILE_MISSING` | 清理 | 记录/告警 | 文件删除失败分类；保留清理记录与对象状态并告警 |

### 2.4 DICOM 状态码映射

接收侧（`GatewayCStoreScp`）将失败分类映射为 C-STORE 响应状态：

| 失败分类 | DICOM 状态 | 代码 |
|---|---|---|
| `Capacity` / `Storage` | `StorageStorageOutOfResources` | `A700` |
| `Validation` | `StorageCannotUnderstand` | `C000` |
| 其他（`Routing` / `Persistence` 等） | `ProcessingFailure` | `0110` |
| 成功 | `Success` | `0000` |

接收侧对象校验（`DicomObjectValidator`）失败映射：

| 校验错误码 | DICOM 状态 | 代码 |
|---|---|---|
| `UNSUPPORTED_SOP_CLASS` | `SOPClassNotSupported` | `0122` |
| `UNSUPPORTED_TRANSFER_SYNTAX` | `StorageCannotUnderstand` | `C000` |
| `INVALID_DICOM_FILE` / 其他 | `ProcessingFailure` | `0110` |

Association 协商阶段（`DicomAssociationNegotiator`）：

- Called AE Title 与本地 `Dicom:AeTitle` 不一致（大小写不敏感、忽略首尾空白）时返回 Association Reject（`Permanent` / `ServiceUser` / `CalledAENotRecognized`）。
- Verification（C-ECHO）上下文仅接受 Explicit VR LE 与 Implicit VR LE。
- 支持的存储 SOP Class 上下文按 `DicomTransferSyntaxSupport.SupportedTransferSyntaxes` 协商；不支持的 SOP Class 对应 Presentation Context 返回 `RejectAbstractSyntaxNotSupported`；不支持的 Transfer Syntax 返回 `RejectTransferSyntaxesNotSupported`。
- 宽容解析模式（`Dicom:Compatibility:PermissiveParsingEnabled`）默认关闭；开启后仅对 `Dicom:Compatibility:AllowedCallingAeTitles` 列出的 Calling AE Title 生效，仅扩展存储上下文可接受的 Transfer Syntax（默认补充 Deflated Explicit VR LE、JPEG Process 2-4、JPEG Process 14；可通过 `AllowedTransferSyntaxUids` 限定），不影响 Verification 上下文；每次实际使用都会写入 `PERMISSIVE_PARSING_USED` 审计事件；审计写入失败时拒绝请求（fail-closed），不会产生虚假成功。
- 无任何可接受上下文时返回 Association Reject（`Permanent` / `ServiceProviderPresentation` / `NoReasonGiven`）。
- 部分上下文被拒绝但至少一个被接受时，Association 建立，被拒绝的上下文在协商结果中明确标记，不伪装成功。

并发与资源限制：

- `Dicom:MaxClientsAllowed` 限制同时连接的 Association 数（`DicomServerOptions.MaxClientsAllowed`，由 `DicomScpOptionsFactory` 映射）。
- `Dicom:MaxConcurrentStores` 限制同时处理的 C-STORE 请求数（`DicomResourceLimiter`）；达到上限时立即返回 C-STORE Failure `A700`（`StorageStorageOutOfResources`），清理已写入的临时文件并释放预留，不产生成功记录。
- `Dicom:MaxObjectSizeBytes` 限制单个对象大小；超限时返回 `A700` 并清理临时文件。
- `Dicom:DeliveryRequestTimeoutSeconds` 同时用于 SCP 的 `DicomServiceOptions.RequestTimeout` 与 SCU 的连接/Association/请求超时。

发送侧（`DicomStoreScu`）对目标响应分类：

| 目标状态 | 代码 | 可重试 |
|---|---|---|
| `Success` / `Warning` | `0000` / `0001` 等 | 成功 |
| `StorageStorageOutOfResources`（`0xA7xx` 资源组） | `A700` | 是 |
| `ProcessingFailure` | `0110` | 是 |
| `ResourceLimitation` | `0213` | 是 |
| 其他失败状态 | 任意 | 否 |

错误注释（Error Comment）截断至 64 字符（DICOM `LO` VR 上限）。

### 2.5 重试策略

- 指数退避：`min(BaseRetryDelaySeconds × 2^(attempts-1), MaxRetryDelaySeconds) × (1 ± RetryJitterRatio)`（默认 5 秒起、上限 300 秒、抖动比例 0.2）。
- 最大尝试次数：`Dicom:DeliveryMaxAttempts`（默认 5）。
- 可重试失败未达上限进入 `RetryWait` 并设置 `NextRetryAt`；达到上限进入 `DeadLetter`；永久错误直接进入 `Failed`；未知结果记录 `Unknown` 后进入 `RetryWait`，达上限进入 `Failed`。
- 每次尝试记录 `TransferAttempt` 与审计事件；状态迁移经统一迁移服务完成并受状态机矩阵约束。
- 退避参数校验：`Delivery:BaseRetryDelaySeconds` > 0、`Delivery:MaxRetryDelaySeconds` > 0 且不小于 `BaseRetryDelaySeconds`、`Delivery:RetryJitterRatio` ∈ [0,1)。

## 3. 审计动作

| Action | 触发 | Actor | Resource |
|---|---|---|---|
| `C_STORE_RECEIVED` | 对象、存储记录与传输任务在同一事务提交 | 来源 AE Title（缺失为 `UNKNOWN`） | `dicom_object:{ObjectId}` |
| `C_STORE_DELIVERED` | 投递成功（`→ Delivered`） | `WORKER` | `transfer_job:{JobId}` |
| `C_STORE_DELIVERY_FAILED` | 投递失败、重试等待、UNKNOWN 或 Dead Letter（含尝试记录） | `WORKER` | `transfer_job:{JobId}` |
| `TRANSFER_JOB_CLAIMED` | 任务领取（`Pending/RetryWait → InProgress`） | 租约持有者 WorkerId | `transfer_job:{JobId}` |
| `TRANSFER_JOB_LEASE_EXPIRED` | 租约过期回收（`InProgress → Pending`，不增加 `attempts`） | `QUEUE_SCHEDULER` | `transfer_job:{JobId}` |
| `TRANSFER_JOB_RETRIED` | 人工重试（`Failed → Pending`） | API/主体 | `transfer_job:{JobId}` |
| `TRANSFER_JOB_REPLAYED` | 人工重放（`DeadLetter → Pending`） | API/主体 | `transfer_job:{JobId}` |
| `TRANSFER_JOB_CANCELLED` | 取消（`Pending/RetryWait → Cancelled`） | API/主体 | `transfer_job:{JobId}` |
| `TRANSFER_JOB_PAUSED` | 任务暂停（写 `system_setting` 暂停键，不改状态；幂等不重复写） | API/主体 | `transfer_job:{JobId}` |
| `TRANSFER_JOB_RESUMED` | 任务恢复（删除暂停键；幂等不重复写） | API/主体 | `transfer_job:{JobId}` |
| `TRANSFER_JOB_TRANSITIONED` | 其他合法状态迁移兜底审计动作 | 调用主体 | `transfer_job:{JobId}` |
| `PERMISSIVE_PARSING_USED` | 宽容解析模式实际接受受限 Calling AE 的补充 Transfer Syntax | Calling AE Title | `association:{CallingAe}` 或 `dicom_object:{SopInstanceUid}` |
| `STORAGE_POLICY_CHANGED` | `PUT /api/v1/storage/policies` 校验通过并持久化策略 | `API` | `storage_policy:{PolicyId}` |
| `auth.login` | 登录成功或失败（禁用/锁定按失败记录） | 登录用户名（缺失为 `anonymous`） | `user:{userName}` |
| `auth.logout` | 登出 | 当前主体名（缺失为 `anonymous`） | `user:{userName}` |
| `auth.bootstrap` | 首次启动创建引导管理员 | `system` | `user:{userName}` |
| `auth.user.create` | 创建用户 | 操作者主体名（缺失为 `anonymous`） | `user:{userName}` |
| `auth.user.role_change` | 修改用户角色 | 操作者主体名 | `user:{userName}` |
| `auth.user.enabled_change` | 启用/禁用用户 | 操作者主体名 | `user:{userName}` |
| `auth.user.password_reset` | 重置用户密码并解除锁定 | 操作者主体名 | `user:{userName}` |
| `auth.token.create` | 创建 API 令牌 | 操作者主体名 | `api_token:{TokenId}` |
| `auth.token.revoke` | 吊销 API 令牌 | 操作者主体名 | `api_token:{TokenId}` |
| `auth.authorization.denied` | 已认证主体访问策略拒绝（403） | 当前主体名（缺失为 `anonymous`） | `{Method} {Path}`（`Outcome=Denied`） |
| `ALERT_TRIGGERED` | 告警评估成功写入 `alert_event`（`database_unavailable`/`dead_letter_growth`/`license_expired`/`license_invalid`；冷却命中抑制写入时不写） | `system` | `alert:{alertType}` |
| `DIAGNOSTICS_BUNDLE_EXPORTED` | 诊断包逐文件扫描通过并成功打包返回（M4B-T4） | 当前请求主体（缺失为 `unknown`） | `diagnostics:bundle`（`Outcome=Success`） |
| `DIAGNOSTICS_BUNDLE_BLOCKED` | 诊断包任一文件扫描命中并阻断导出（M4B-T4） | 当前请求主体（缺失为 `unknown`） | `diagnostics:bundle`（`Outcome=Denied`） |
| `ARCHIVE_VERIFIED` | 远端大小与 SHA-256 校验通过并提交 Verified 副本/Archived 状态（M5） | `WORKER` | `archive_copy:{CopyId}` 或 `storage_object:{ObjectId}` |
| `ARCHIVE_FAILED` | 归档尝试失败或校验失败（M5） | `WORKER` | `storage_object:{ObjectId}` |
| `ARCHIVE_RESTORED` | 恢复对象状态与传输任务提交成功（M5） | API/操作主体（缺失 `OPERATOR`） | `storage_object:{ObjectId}` |
| `ARCHIVE_RESTORE_FAILED` | 恢复对象失败并告警（M5） | API/操作主体（缺失 `OPERATOR`） | `storage_object:{ObjectId} error={ErrorCode}` |
| `ARCHIVE_JOB_RETRIED` | 人工触发归档重试成功创建任务（M5） | API/操作主体（缺失 `OPERATOR`） | `archive_job:{JobId}` |
| `LOCAL_OBJECT_DELETED` | 受保护清理删除本地对象成功（M5） | `WORKER` | `storage_object:{ObjectId}` |
| `CLEANUP_DELETE_FAILED` | 受保护清理删除失败（M5） | `WORKER` | `storage_object:{ObjectId}` |
| `CLEANUP_SKIPPED` | 受保护清理候选被门禁跳过（M5） | `WORKER` | `storage_object:{ObjectId}` |

审计事件字段：`Actor`、`Action`、`Resource`、`Timestamp`、`Outcome`（`Success`/`Failure`）。恢复、清理、策略变更、同步目标变更等存储管理操作必须审计（后续里程碑实现）。存储 Critical 状态只读展示直接读取 `storage_protection_event` 最新 `StateChanged`，不重复写入事件、告警或审计。

存储保护状态迁移写 `storage_protection_event`（`event_type=StateChanged`，`reason_code` 为 `CAPACITY_THRESHOLD_TRANSITION` 或 `CAPACITY_PROBE_FAILED`，含 `from_status`/`to_status`、容量/剩余/预留、阈值百分比/字节与时间戳），不写 `audit_event`；后续清理执行、策略修改与恢复操作另写审计动作。健康/容量状态查询接口：
- `GET /api/v1/storage/status`：返回 `status`、`receptionAllowed`、`capacityBytes`、`freeBytes`、`freePercent`、`spoolUsedBytes`、`reservedBytes`、`lastCheckedAt`、`stateChangedAt`、阈值与预留明细（`initialReservationBytes`/`reservationIncrementBytes`/`receiveGuardChunkBytes`）以及最近一次拒绝摘要 `lastRejection`（`eventType`、`reasonCode`、`reasonMessage`、`occurredAt`、`sopInstanceUid`）。
- `GET /api/v1/storage/events`：支持 `from`/`to`（ISO-8601 时间范围，闭区间，`from` 不得晚于 `to`）、`eventType`（`StateChanged`/`CapacityRejected`/`ReceiveAborted`/`StartupConsistency`/`CleanupDryRun`，忽略大小写）、`page`（默认 1）、`pageSize`（默认 50，1–200）、`sort`（`occurredAt` 默认 desc、`id`、`eventType`）；响应分页对象 `{ items, page, pageSize, total }`。
- `GET /api/v1/storage/policies`：读取或按 `Storage` 配置默认值播种单行策略；`PUT /api/v1/storage/policies`：校验 `retentionDays >= 1`、同步窗口成对且开始早于结束；`allowCleanupWithoutArchive=true` 必须携带 `confirmHighRisk=true`（否则 `400` `HIGH_RISK_CONFIRMATION_REQUIRED`），成功写入审计 `STORAGE_POLICY_CHANGED`。
- 查询参数非法返回 `400` `STORAGE_VALIDATION_FAILED`；策略校验失败返回 `400` `STORAGE_VALIDATION_FAILED`。
- `POST /api/v1/cleanup/dry-run`：只评估保留与清理红线，写 `cleanup_job(mode=DryRun, status=Completed, deleted_count=0)` 与 `storage_protection_event(CleanupDryRun, reason_code=CLEANUP_DRY_RUN)`，不删除文件；`GET /api/v1/cleanup/jobs` 返回清理任务分页列表，支持 `page`/`pageSize`/`sort`（`startedAt` 默认 desc、`id`、`status`），响应 `{ items, page, pageSize, total }`。

## 4. 配置校验错误

启动时配置校验失败直接抛出 `InvalidOperationException` 并终止启动，错误信息格式：

- `Invalid Gateway configuration: Gateway:InstanceName must not be empty.` 等。
- `Invalid Database configuration: Database:ConnectionString must not be empty.`
- `Invalid Dicom configuration: Dicom:ListenPort must be between 1 and 65535.` 等。
- `Invalid Storage configuration: Storage:WarningFreePercent must be greater than CriticalFreePercent.` 等。
- `Invalid Delivery configuration: Delivery:LeaseRenewSeconds must be less than Delivery:LeaseDurationSeconds.` 等。
- `Invalid Observability configuration: Observability:<Field> must be ... .` 等。
- `Invalid Backup configuration: Backup:<Field> must be ... .`（`BackupRootPath`/`PgDumpExecutablePath`/`PgRestoreExecutablePath` 非空，`ProcessTimeoutSeconds` > 0）。
- `Invalid Licensing configuration: Licensing:<Field> must be ... .`（`GracePeriodDays` 0..365；`PublicKey` 非空时必须为 Base64 编码的 32 字节 Ed25519 公钥）。

校验项：`Gateway:InstanceName`/`EnvironmentName`/`DataRootPath` 非空；`Database:ConnectionString` 非空；`Dicom:ListenIpAddress` 非空、`ListenPort` 1–65535、`AeTitle` 非空且 ≤16 字符、`MaxObjectSizeBytes`/`MaxClientsAllowed`/`MaxConcurrentStores`/`DeliveryPollIntervalSeconds`/`DeliveryMaxAttempts`/`DeliveryRequestTimeoutSeconds` > 0；`Dicom:Compatibility` 非空、启用宽容解析时 `AllowedCallingAeTitles` 至少包含一个非空且 ≤16 字符的 AE Title、`AllowedTransferSyntaxUids` 中每个 UID 合法；`Storage:MonitorIntervalSeconds` > 0、`WarningFreePercent`/`CriticalFreePercent` ∈ (0,100] 且 `Warning > Critical`、`RecoveryHysteresisPercent` ≥ 0 且 `Critical + 滞回 < 100`、`MinimumFreeSpaceBytes`/`EmergencyReserveBytes`/`RecoveryBufferBytes` ≥ 0、`InitialReservationBytes`/`ReservationIncrementBytes`/`ReceiveGuardChunkBytes` > 0、`RetentionDays` ≥ 1；`Delivery:WorkerCount` ∈ [1,16]、`LeaseDurationSeconds` > 0、`LeaseRenewSeconds` > 0 且小于 `LeaseDurationSeconds`、`BaseRetryDelaySeconds` > 0、`MaxRetryDelaySeconds` > 0 且不小于 `BaseRetryDelaySeconds`、`RetryJitterRatio` ∈ [0,1)；`Observability:MetricsRefreshIntervalSeconds`/`AlertEvaluationIntervalSeconds`/`DeadLetterGrowthThreshold`/`DeadLetterGrowthWindowMinutes`/`DicomListenerHeartbeatIntervalSeconds`/`DicomListenerHeartbeatTimeoutSeconds`/`HealthCheckTimeoutSeconds` > 0、`AlertCooldownSeconds` ≥ 0（`MetricsEndpointEnabled` 为布尔）；`Licensing:GracePeriodDays` ∈ [0,365]、`PublicKey` 非空时为 32 字节 Base64 公钥。 `Storage:Archive`：`WindowStart`/`WindowEnd` 为合法 `HH:mm`/`H:mm` 且不相等；`Enabled=true` 时 `RemoteRootPath` 为非空绝对路径；`ChunkSizeBytes`/`OperationTimeoutSeconds`/`PollIntervalSeconds`/`MaxObjectsPerBatch`/`MaxBytesPerBatch` > 0；`MaxAttemptsPerObject` ≥ 1；`RetryBaseDelaySeconds`/`RetryMaxDelaySeconds` ≥ 0 且上限不小于基准；`MinObjectAgeDays` ≥ 0；`RestoreJobRoutingMode` 为枚举定义值。调度器另校验 `PollInterval` > 0（取自 `Dicom:DeliveryPollIntervalSeconds`）。可观测性配置默认值与运维说明见 [operations.md](./operations.md) 第 1 节，License 配置见 [licensing.md](./licensing.md)。


## 5. 科研匿名化与导出错误码/审计动作（M6）

### 5.1 错误码

| 错误码 | 阶段 | 含义 |
|---|---|---|
| `RESEARCH_FILTER_INVALID` | 筛选 | 筛选条件格式/值非法 |
| `RESEARCH_QUERY_NOT_FOUND` | 筛选 | 查询快照不存在 |
| `RESEARCH_QUERY_LIMIT_OBJECTS` / `RESEARCH_QUERY_LIMIT_BYTES` / `RESEARCH_QUERY_EMPTY` | 筛选冻结 | 超过数量/字节上限或匹配为空 |
| `PROFILE_VALIDATION_FAILED` / `PROFILE_NOT_FOUND` / `PROFILE_UNKNOWN_RULE_TABLE` / `PROFILE_INVALID_OPTIONS` / `PROFILE_INVALID_DATE_SHIFT` | Profile | Profile 校验/不存在/规则表未知/选项或偏移非法 |
| `DEID_MISSING_DECLARATION` / `DEID_RESIDUAL_TAG` / `DEID_CANARY_HIT` / `DEID_INVALID_UID` / `DEID_BURNED_IN_BLOCKED` / `DEID_FILE_INVALID` | Fail-Closed 校验 | 6 项校验失败；不写入交付物 |
| `DEID_FILE_INVALID` / `DEID_SOURCE_MUTATED` | 匿名化流水线 | 源文件无法解析或处理期间被修改 |
| `MAPPING_KEY_UNAVAILABLE` / `MAPPING_KEY_PERMISSION_INSECURE` / `MAPPING_ACCESS_DENIED` | 映射 | 密钥不可用/权限不安全/访问拒绝 |
| `REIDENTIFY_DISABLED` / `REIDENTIFY_NOT_FOUND` | 重标识 | 默认禁用或映射未找到 |
| `EXPORT_JOB_NOT_FOUND` / `EXPORT_INVALID_STATE` / `EXPORT_MANIFEST_NOT_READY` / `EXPORT_REPORT_NOT_READY` / `EXPORT_PACKAGE_NOT_READY` | 导出 | 任务不存在、状态不允许或交付物未就绪 |
| `EXPORT_STORAGE_CRITICAL` / `EXPORT_CAPACITY_INSUFFICIENT` / `EXPORT_PAUSED_BY_STORAGE_PROTECTION` | 导出容量 | 存储保护导致暂停或容量不足 |
| `EXPORT_SOURCE_OBJECT_MISSING` / `EXPORT_SOURCE_FILE_MISSING` / `EXPORT_PHI_SCAN_FAILED` / `EXPORT_IO_FAILED` | 导出处理 | 源对象/文件缺失、PHI 扫描命中或 IO 失败 |
| `EXPORT_BURNED_IN_OVERRIDE_REQUIRED` / `EXPORT_BURNED_IN_OVERRIDE_NOT_ALLOWED` / `EXPORT_BURNED_IN_OVERRIDE_NOT_NEEDED` | 像素烧录 | 需显式放行、禁止放行或无需放行 |
| `EXPORT_PROFILE_NOT_FOUND` / `EXPORT_PROFILE_INVALID` / `EXPORT_QUERY_NOT_FOUND` / `EXPORT_FAILED` / `EXPORT_CANCELLED` | 导出 | Profile/查询不存在、无效、通用失败或已取消 |

### 5.2 审计动作

`DEIDENT_MAPPING_ACCESS`、`REIDENTIFY_REQUESTED`、`EXPORT_CREATED`、`EXPORT_COMPLETED`、`EXPORT_CANCELLED`、`EXPORT_MANIFEST_DOWNLOADED`、`EXPORT_REPORT_DOWNLOADED`、`EXPORT_PACKAGE_DOWNLOADED`、`DEID_BURNED_IN_OVERRIDE`、`EXPORT_CLEANUP_EXECUTED`。

日志不得记录原始患者标识、映射明文、密钥内容或完整导出文件内容；审计 Resource 使用任务/导出 ID 或匿名标识。
