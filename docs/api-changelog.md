# API 变更记录

本文档记录 ImagingFlow Gateway HTTP 管理 API（版本前缀 `/api/v1`）的契约变更、破坏性变更与迁移说明。破坏性变更必须在合并前登记于此，并与 `docs/logging-and-error-codes.md` 的错误码/错误响应规范保持同步。

## 0.5.0-dev（M4-T4，2026-12-22）

### 新增

- **`GET /api/v1/metrics`**：Prometheus 文本指标端点（`Content-Type: text/plain; version=0.0.4; charset=utf-8`），授权策略 `Reader`（未认证 401，无权限 403 并写 `auth.authorization.denied` 审计）。
  - 可选查询参数 `format`：仅接受 `prometheus`（忽略大小写与首尾空白），其他值返回 HTTP 400 `QUERY_INVALID`，`details` 为 `["format must be 'prometheus'."]`。
  - 每次请求实时采集数据库聚合、Spool 存储卷快照与清理候选数；采集失败（如 Spool 卷快照不存在）返回 HTTP 503 `METRICS_UNAVAILABLE`。
  - 配置 `Observability:MetricsEndpointEnabled=false` 时不映射该端点（请求 404）。
  - 指标清单（`gateway_jobs_by_status`、`gateway_delivery_total`、`gateway_delivery_failures_total`、`gateway_delivery_success_rate`、`gateway_delivery_duration_seconds`、`gateway_delivery_duration_seconds_quantile`、`gateway_storage_free_bytes`、`gateway_storage_used_bytes`、`gateway_storage_reserved_bytes`、`gateway_reception_rejected_total`、`gateway_cleanup_candidates`）、标签白名单与禁止 UID/PHI 约定见 `docs/operations.md`。
- **`GET /api/v1/alerts`**：告警事件分页查询与只读存储 Critical 状态，授权策略 `Reader`（未认证 401，无权限 403 并写审计）。
  - 查询参数：`page`（默认 1，≥1 整数）、`pageSize`（默认 50，1–200 整数）、`sort`（`triggeredAt` 默认 desc、`alertType`、`severity`，格式 `field[:asc|desc]`）；非法参数返回 HTTP 400 `QUERY_INVALID`。
  - 响应：`{ items: [{ id, alertType, dedupKey, severity, message, status, triggeredAt }], page, pageSize, total, storageCritical: { isCritical, status, volumeId, reasonCode, latestStateChangedAt } }`；`storageCritical` 直接读取 `storage_protection_event` 最新 `StateChanged` 事件（无事件时为 `status: "unknown"`），不重复写事件或告警。
- **健康检查端点**：匿名可访问 `GET /health/live`（恒 200，`{ status: "ok", service }`）与 `GET /health/ready`（聚合 `database`/`spool`/`dicom_listener`；存在 `Unhealthy` 返回 503 且 `status: "unhealthy"`，仅存在 `Degraded` 返回 200 且 `status: "degraded"`，全部健康返回 200 且 `status: "ready"`）。
- **告警评估与审计**：ApiHost 后台按 `Observability:AlertEvaluationIntervalSeconds` 评估 `database_unavailable`（`critical`）与 `dead_letter_growth`（`warning`，窗口内数量超过 `Observability:DeadLetterGrowthThreshold`），按去重键与冷却 `Observability:AlertCooldownSeconds` 写入 `alert_event`，成功写入时写审计 `ALERT_TRIGGERED`（Actor=`system`，Resource=`alert:{alertType}`）。存储 Critical 只读状态不重复写事件/告警/审计。
- **DICOM 监听心跳**：WorkerHost 向 `system_setting` 键 `worker.dicom_listener` 写入 `{ status, listenIpAddress, port, aeTitle, updatedAt }`；`/health/ready` 的 `dicom_listener` 在心跳缺失、非法、非 `listening` 或超过 `Observability:DicomListenerHeartbeatTimeoutSeconds` 时降级（Degraded，不导致 503）。
- **可观测性配置**：新增 `Observability` 配置节（`MetricsEndpointEnabled`、`MetricsRefreshIntervalSeconds`、`AlertEvaluationIntervalSeconds`、`AlertCooldownSeconds`、`DeadLetterGrowthThreshold`、`DeadLetterGrowthWindowMinutes`、`DicomListenerHeartbeatIntervalSeconds`、`DicomListenerHeartbeatTimeoutSeconds`、`HealthCheckTimeoutSeconds`），默认值与校验规则见 `docs/operations.md` 与 `docs/logging-and-error-codes.md` 第 4 节。
- **新错误码**：`METRICS_UNAVAILABLE`（503，指标采集失败）；指标 `format` 与告警查询参数复用既有 `QUERY_INVALID`（400）。

### 兼容性说明

- 均为非破坏性新增：既有端点路径、认证方式、错误体结构与响应字段保持不变。
- `/api/v1/metrics` 将 M4-T2 预留的指标契约占位（`MetricsApiContract`、`MetricsQuery`、`MetricSampleResponse`、`METRICS_UNAVAILABLE`）落为实际端点。
- OpenAPI 文档 `GET /openapi/v1.json` 自动覆盖新增的 `/api/v1/metrics` 与 `/api/v1/alerts` 路径；健康检查端点位于 `/health/*`，不在 `/api/v1` 前缀下。
- `Observability` 配置项均有默认值，未配置时行为与默认一致。

## 0.4.0-dev（M4-T2，2026-12-22）

### 破坏性变更

1. **统一错误响应体字段**
   - 旧：`{ "errorCode": "...", "errorMessage": "...", "errors": [] }`
   - 新：`{ "code": "...", "message": "...", "details": [] }`
   - 影响范围：全部管理 API 的 4xx/5xx 错误响应（节点、路由、对象、任务、存储、清理、认证与用户/令牌、审计）。
   - 迁移：客户端改读 `code`/`message`/`details`，`details` 始终为字符串数组（可为空）。

2. **列表端点分页参数与响应结构**
   - 旧：`limit`/`offset` 查询参数，响应 `{ "items": [...], "total": N, "limit": 50, "offset": 0 }`（对象、任务列表）或裸数组（节点、路由、用户、令牌）。
   - 新：`page`/`pageSize` 查询参数，响应 `{ "items": [...], "page": 1, "pageSize": 50, "total": N }`。
   - `page` 默认 `1`、必须为 ≥1 整数；`pageSize` 默认 `50`、范围 `1–200` 整数；非法值（含 `pageSize > 200`、`page × pageSize` 溢出 `Int32`）统一返回 HTTP 400 与错误体，不再把超限 `pageSize` 截断为 200。
   - 影响端点：`GET /api/v1/nodes`、`GET /api/v1/routes`、`GET /api/v1/objects`、`GET /api/v1/jobs`、`GET /api/v1/storage/events`、`GET /api/v1/cleanup/jobs`、`GET /api/v1/auth/users`、`GET /api/v1/auth/tokens`。
   - 迁移：`limit=50&offset=0` → `page=1&pageSize=50`；`offset=50&limit=50` → `page=2&pageSize=50`；响应读取 `page`/`pageSize`/`total`。

3. **新增 `sort` 查询参数（白名单校验）**
   - 语法：`sort=field` 或 `sort=field:asc|desc`，字段名与方向忽略大小写，省略方向默认 `asc`。
   - 未知字段、非法方向或非法格式返回 HTTP 400 与对应错误码；不传时使用各端点默认排序。
   - 白名单与默认值：

| 端点 | `sort` 字段（默认） | 400 错误码 |
|---|---|---|
| `GET /api/v1/nodes` | `name`（asc）、`id`、`aeTitle` | `QUERY_INVALID` |
| `GET /api/v1/routes` | `priority`（asc）、`id` | `QUERY_INVALID` |
| `GET /api/v1/objects` | `receivedAt`（desc）、`id`、`sizeBytes` | `OBJECT_QUERY_INVALID` |
| `GET /api/v1/jobs` | `createdAt`（desc）、`statusChangedAt`、`id` | `JOB_QUERY_INVALID` |
| `GET /api/v1/storage/events` | `occurredAt`（desc）、`id`、`eventType` | `STORAGE_VALIDATION_FAILED` |
| `GET /api/v1/cleanup/jobs` | `startedAt`（desc）、`id`、`status` | `STORAGE_VALIDATION_FAILED` |
| `GET /api/v1/auth/users` | `userName`（asc）、`role`、`createdAt` | `AUTH_VALIDATION_FAILED` |
| `GET /api/v1/auth/tokens` | `createdAt`（desc）、`name`、`expiresAt` | `AUTH_VALIDATION_FAILED` |
| `GET /api/v1/audit-events` | `timestamp`（desc）、`id`、`actor`、`action` | `AUDIT_QUERY_INVALID` |

### 新增

- **`GET /api/v1/audit-events`**：审计事件分页查询，授权策略 `Auditor`（`admin`/`auditor` 可读；未认证 401，其他角色 403 并写审计）。
  - 过滤参数：`from`/`to`（ISO-8601 时间，闭区间，`from` 不得晚于 `to`）、`actor`、`action`、`resource`（去首尾空白后精确匹配）、`outcome`（`Success`/`Failure`/`Denied`）。
  - 响应：`{ "items": [ { "id", "actor", "action", "resource", "timestamp", "outcome" } ], "page", "pageSize", "total" }`；仅元数据，不返回请求体、PHI、令牌或密码等秘密。
  - 非法参数：HTTP 400 `AUDIT_QUERY_INVALID`。
- **OpenAPI 文档**：新增匿名可访问 `GET /openapi/v1.json`（OpenAPI `3.1.1`，`Microsoft.AspNetCore.OpenApi` 10.0.16），覆盖全部 26 个 `/api/v1` 路径。
- **指标契约占位**：新增 `MetricsApiContract`、`MetricsQuery`、`MetricSampleResponse` 与错误码 `METRICS_UNAVAILABLE`，实际 `GET /api/v1/metrics` 端点在 M4-T4 实现。
- **新错误码**：`QUERY_INVALID`（列表分页/排序非法，节点/路由）、`AUDIT_QUERY_INVALID`（审计查询非法）；对象/任务/存储/清理/认证沿用各自查询错误码。

### 兼容性说明

- 认证方式（Cookie 会话、`X-Api-Key`）、角色策略名称（`Admin`/`Operator`/`Reader`/`Auditor`）与既有路径前缀 `/api/v1` 保持不变。
- 对象/任务查询的过滤参数名（`routingStatus`、`status`、`destinationId`、`objectId`）与存储事件过滤参数（`from`、`to`、`eventType`）保持不变。
- 详情、创建、更新、操作类端点路径与成功响应结构不变；仅错误响应字段统一为 `{ code, message, details }`。
