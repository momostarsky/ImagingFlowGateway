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
| `TransferDeliveryHostedService` | Information | `Transfer delivery worker started. PollInterval={PollInterval}` / `Transfer delivery worker stopped.` |
| `TransferDeliveryHostedService` | Error | `Transfer delivery iteration failed.` |
| `GatewayCStoreScp` | Information | `Accepted association from CallingAE={CallingAe} CalledAE={CalledAe}` / `Received C-ECHO request` / `C-STORE accepted SopInstanceUid={SopInstanceUid} SizeBytes={SizeBytes} Jobs={JobCount}` |
| `GatewayCStoreScp` | Warning | `Rejected association from CallingAE={CallingAe} CalledAE={CalledAe}: expected CalledAE={ExpectedAe}` / `Rejected association from CallingAE={CallingAe}: no supported presentation context was proposed` / `Received DICOM abort from {Source} with reason {Reason}` / `C-STORE rejected SopInstanceUid={SopInstanceUid} FailureKind={FailureKind} ErrorCode={ErrorCode} ErrorMessage={ErrorMessage}` / `Failed to parse a received C-STORE dataset TempFile={TempFile}` / `Failed to quarantine unparsable C-STORE temp file {TempFile}` |
| `GatewayCStoreScp` | Error | `DICOM connection closed with an error` / `C-STORE request failed with an unexpected error` |
| `DicomStoreScu` | Warning | `C-STORE to {Host}:{Port} failed with status {StatusCode} ({StatusDescription}) Retryable={Retryable}` / `Association to {Host}:{Port} was rejected Result={Result} Source={Source} Reason={Reason}` / `C-STORE to {Host}:{Port} was cancelled by timeout` / `C-STORE to {Host}:{Port} failed with an error` |

## 2. 错误码规范

### 2.1 约定

- 错误码为大写 `SNAKE_CASE` 字符串，稳定、可检索、可映射到 UI 与告警。
- 错误码表示**失败原因分类**，不包含 PHI 或动态值。
- 失败时不得返回成功响应；持久化失败、路由失败、存储失败均返回 DICOM 失败状态并隔离对象。
- 重试策略由错误码/状态码的可重试性决定（见 2.4）。

### 2.2 接收与入库（Ingestion / Storage / Routing / Persistence）

| 错误码 | 阶段 | 含义 | 可重试 | 处理 |
|---|---|---|---|---|
| `VALIDATION_FAILED` | Ingestion | 请求字段或 UID 校验失败 | 否 | 隔离临时文件，返回失败 |
| `SPOOL_WRITE_FAILED` | Storage | Spool 原子写入失败（IO/权限） | 否 | 隔离临时文件，返回失败 |
| `ROUTING_FAILED` | Routing | 路由引擎异常 | 否 | 隔离对象，返回失败 |
| `NO_ROUTE` | Routing | 无匹配路由或目标节点不可用 | 否 | 隔离对象，返回失败 |
| `NO_ROUTE_RULES` | Routing | 未配置任何启用路由规则（`RoutingDecision.Reason`） | 否 | 作为 `NO_ROUTE` 原因记录 |
| `NO_MATCHING_RULE` | Routing | 规则存在但无匹配（`RoutingDecision.Reason`） | 否 | 作为 `NO_ROUTE` 原因记录 |
| `PERSISTENCE_FAILED` | Persistence | 数据库事务失败 | 否 | 隔离对象，返回失败 |
| `DUPLICATE_SOP_INSTANCE` | Persistence | SOP Instance UID 已存在 | 否 | 隔离对象，返回失败 |
| `C_STORE_PARSE_FAILED` | Dicom | 接收的 DICOM 数据集解析失败 | 否 | 隔离临时文件，返回 `ProcessingFailure` |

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
| `DELIVERY_FAILED` | Delivery | 通用投递失败（无更具体错误码时） | 视来源 | 任务置 `Failed` |
| `C_STORE_{StatusCode:X4}` | Dicom SCU | 目标返回非成功 DICOM 状态码，如 `C_STORE_A700`、`C_STORE_C000`、`C_STORE_0110`、`C_STORE_0213` | 见 2.4 | 可重试则 `RetryWait`，否则 `Failed` |

### 2.4 DICOM 状态码映射

接收侧（`GatewayCStoreScp`）将失败分类映射为 C-STORE 响应状态：

| 失败分类 | DICOM 状态 | 代码 |
|---|---|---|
| `Capacity` / `Storage` | `StorageStorageOutOfResources` | `A700` |
| `Validation` | `StorageCannotUnderstand` | `C000` |
| 其他（`Routing` / `Persistence` 等） | `ProcessingFailure` | `0110` |
| 成功 | `Success` | `0000` |

发送侧（`DicomStoreScu`）对目标响应分类：

| 目标状态 | 代码 | 可重试 |
|---|---|---|
| `Success` / `Warning` | `0000` / `0001` 等 | 成功 |
| `StorageStorageOutOfResources` | `A700` | 是 |
| `ProcessingFailure` | `0110` | 是 |
| `ResourceLimitation` | `0213` | 是 |
| 其他失败状态 | 任意 | 否 |

错误注释（Error Comment）截断至 64 字符（DICOM `LO` VR 上限）。

### 2.5 重试策略

- 指数退避：`BaseRetryDelay * 2^(attempts-1)`，上限 `MaxRetryDelay`（默认 5 秒起，上限 5 分钟）。
- 最大尝试次数：`Dicom:DeliveryMaxAttempts`（默认 5）。
- 可重试失败进入 `RetryWait` 并设置 `NextRetryAt`；不可重试或达到上限进入 `Failed`。
- 每次尝试记录 `TransferAttempt` 与审计事件。

## 3. 审计动作

| Action | 触发 | Actor | Resource |
|---|---|---|---|
| `C_STORE_RECEIVED` | 对象、存储记录与传输任务在同一事务提交 | 来源 AE Title（缺失为 `UNKNOWN`） | `dicom_object:{ObjectId}` |
| `C_STORE_DELIVERED` | 投递成功 | `WORKER` | `transfer_job:{JobId}` |
| `C_STORE_DELIVERY_FAILED` | 投递失败或重试等待 | `WORKER` | `transfer_job:{JobId}` |

审计事件字段：`Actor`、`Action`、`Resource`、`Timestamp`、`Outcome`（`Success`/`Failure`）。恢复、清理、策略变更、同步目标变更等存储管理操作必须审计（后续里程碑实现）。

## 4. 配置校验错误

启动时配置校验失败直接抛出 `InvalidOperationException` 并终止启动，错误信息格式：

- `Invalid Gateway configuration: Gateway:InstanceName must not be empty.` 等。
- `Invalid Database configuration: Database:ConnectionString must not be empty.`
- `Invalid Dicom configuration: Dicom:ListenPort must be between 1 and 65535.` 等。

校验项：`Gateway:InstanceName`/`EnvironmentName`/`DataRootPath` 非空；`Database:ConnectionString` 非空；`Dicom:ListenIpAddress` 非空、`ListenPort` 1–65535、`AeTitle` 非空且 ≤16 字符、`MaxObjectSizeBytes`/`MaxClientsAllowed`/`DeliveryPollIntervalSeconds`/`DeliveryMaxAttempts`/`DeliveryRequestTimeoutSeconds` > 0。
