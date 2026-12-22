# API 变更记录

本文档记录 ImagingFlow Gateway HTTP 管理 API（版本前缀 `/api/v1`）的契约变更、破坏性变更与迁移说明。破坏性变更必须在合并前登记于此，并与 `docs/logging-and-error-codes.md` 的错误码/错误响应规范保持同步。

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
