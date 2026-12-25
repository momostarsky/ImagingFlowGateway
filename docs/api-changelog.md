# API 变更记录

本文档记录 ImagingFlow Gateway HTTP 管理 API（版本前缀 `/api/v1`）的契约变更、破坏性变更与迁移说明。破坏性变更必须在合并前登记于此，并与 `docs/logging-and-error-codes.md` 的错误码/错误响应规范保持同步。

## 1.0.0（M8-T1，2026-12-25）

### 契约冻结

- **无新增或破坏性 API 变更**：冻结 `/api/v1` 端点、OpenAPI 3.1.1 文档、错误码、审计动作、配置键、迁移链与导出文件字段；机器基线见 `contracts/`，导读见 [api-contract-freeze.md](api-contract-freeze.md)。
- CI 增加契约快照比对：`scripts/ci/check-contracts.sh`（错误码 182 / 审计动作 45 / 端点 68 / 配置键 101）与 `ApiContractSnapshotIntegrationTests`（OpenAPI 快照）。
- 后续 V1.0.x 仅允许修复与非破坏性新增；破坏性变更进入 V1.1 并按本文档登记。
- 版本标记：发布版本 `1.0.0`，Git tag `v1.0.0`（候选 `v1.0.0-rc.N`）；构建注入 `AssemblyInformationalVersion` 与 Git SHA。

## 0.9.0-dev（M6，2026-12-25）

### 新增

- **科研筛选**：`POST /api/v1/research/query`（策略 `ResearchExporter`），请求体含 `filter` 与可选 `name`；成功返回 Study/Series/Object 计数、预估字节、排除摘要与匹配对象摘要（无原始 PHI）。筛选字段非法返回 400 `RESEARCH_FILTER_INVALID`；超上限返回 400 `RESEARCH_QUERY_LIMIT_*`，空集按筛选校验返回 400 `RESEARCH_QUERY_EMPTY`。
- **Profile**：`GET /api/v1/deidentification/profiles`、`POST /api/v1/deidentification/profiles`（策略 `ResearchExporter`；创建仅 `admin` 可用，非 `admin` 返回 403）；请求 `profileType` 接受 `StrictSafeHarbor`/`LongitudinalShift`/`Custom`（忽略大小写），非法角色/参数返回 400 `PROFILE_VALIDATION_FAILED`/`PROFILE_INVALID_DATE_SHIFT`。
- **导出任务**：`POST /api/v1/research/exports`、`GET /api/v1/research/exports`、`GET /api/v1/research/exports/{id}`、`POST .../cancel`、`POST .../retry`、`POST .../burned-in/override`（策略 `ResearchExporter`，放行仅 `admin`）；导出状态/Profile 类型对外均为字符串枚举。创建返回 201 与 `Location`；任务不存在 404 `EXPORT_JOB_NOT_FOUND`；非法状态 409 `EXPORT_INVALID_STATE`。
- **交付下载**：`GET /api/v1/research/exports/{id}/manifest`、`.../report`、`.../package`（策略 `ResearchExporter`）；未完成返回 409 `EXPORT_*_NOT_READY`；下载写审计。
- **映射与重标识**：`GET /api/v1/deidentification/mappings`（需 `MappingAccessRoles` 权限，默认 `admin`）、`POST /api/v1/deidentification/reidentify`（默认禁用返回 403 `REIDENTIFY_DISABLED`；需独立授权）。响应不返回原始患者标识；数据库映射值均为 `v1:` 密文。
- **UI**：新增 `/Research` 页面（`research_exporter`/`admin` 可见），支持筛选预览、Profile 选择、创建/查看/取消/重试导出、下载与放行，三语资源 zh-CN/en/es。
- **迁移**：新增 `M6ResearchSchema`（`research_query`、`deidentification_profile`、`deident_mapping`、`export_job`、`export_item`、`export_cleanup_record`）。

### 兼容性说明

- 均为非破坏性新增；既有认证方式、错误体结构 `{ code, message, details }` 与角色策略保持不变。
- 新增角色策略 `research_exporter`；既有 `admin`/`operator`/`readonly`/`auditor` 权限默认不变。
- OpenAPI `GET /openapi/v1.json` 自动覆盖新增路径；`Research:ReidentificationEnabled=false` 与 `Research:BurnedInOverrideEnabled=true` 为默认值。

## 1.1.0-dev（M5，2026-12-25）

### 新增

- **`GET /api/v1/archive/jobs`**：分页查询归档任务，授权策略 `Reader`。支持 `status`（`ArchiveJobStatus` 枚举名，忽略大小写）、`page`（默认 1）、`pageSize`（默认 50，1–200）、`sort`（`startedAt` 默认 desc、`id`、`status`）；非法参数返回 400 `ARCHIVE_QUERY_INVALID`，响应 `{ items, page, pageSize, total }`。
- **`GET /api/v1/archive/jobs/{id}`**：归档任务详情与 `attempts` 尝试记录，授权策略 `Reader`；不存在返回 404 `ARCHIVE_JOB_NOT_FOUND`。
- **`POST /api/v1/archive/jobs/{id}/retry`**：人工触发同步重试，授权策略 `Operator`；受同步窗口、活动任务与候选约束，错误码 `ARCHIVE_JOB_NOT_FOUND`（404）、`ARCHIVE_SYNC_DISABLED`/`ARCHIVE_OUTSIDE_WINDOW`/`ARCHIVE_JOB_CONFLICT`/`ARCHIVE_NO_CANDIDATES`（409）。
- **`GET /api/v1/archive/copies/{sopInstanceUid}`**：查询对象远程副本与校验状态，授权策略 `Reader`；UID 空/超长/含斜杠返回 400 `ARCHIVE_VALIDATION_FAILED`，不存在返回 404 `ARCHIVE_COPY_NOT_FOUND`。
- **`POST /api/v1/archive/restore`**：按 `studyInstanceUid` 和/或 `seriesInstanceUid` 恢复已验证归档副本，授权策略 `Operator`；至少提供一个合法 DICOM UID（否则 400 `ARCHIVE_RESTORE_REQUEST_INVALID`），未配置远端根路径返回 503 `ARCHIVE_VALIDATION_FAILED`，无匹配副本返回 404 `ARCHIVE_COPY_NOT_FOUND`；其余情况返回 200 与 `ArchiveRestoreResponse`（`success`、`total`、`restoredCount`、`failedCount`、`items`、`errorCode`、`errorMessage`），部分/全部对象失败通过 `items[].errorCode` 与 `success=false` 表达。
- **`GET /api/v1/cleanup/jobs/{id}/records`**：查询指定清理任务逐对象清理记录（含 `outcome`、`verifiedCopyId`、`reason`、`deletedAt`、`errorCode`、`errorMessage`），授权策略 `Reader`。
- **`GET /api/v1/cleanup/jobs`**、`POST /api/v1/cleanup/dry-run` 保持既有契约并兼容 M5 `cleanup_record`/`VerifiedCleanup`/`HighRiskNoArchive` 数据。
- **管理界面 `/Archive`**：归档任务/尝试、副本状态、人工重试、Study/Series 恢复表单及清理任务/逐对象记录；`Reader` 可读，重试/恢复仅 `admin`/`operator`。页面支持 zh-CN/en/es。

### 兼容性说明

- 均为非破坏性新增：既有端点路径、认证方式、错误响应体结构 `{ code, message, details }` 与角色策略名称保持不变。
- 新增迁移 `AddStorageLifecycleSchema` 仅新增列、表与索引，不删除既有列/表/索引。
- OpenAPI `GET /openapi/v1.json` 自动覆盖新增归档与清理记录路径。
- 归档同步与清理默认关闭；未启用时既有数据保持 `NotArchived`/本地持久化状态，不触发自动删除。

## 0.7.0-dev（M4B-T4，2026-12-23）

### 新增

- **`GET /api/v1/diagnostics/bundle`**：生成并下载脱敏诊断包 ZIP，授权策略 `Admin`（未认证 401，非 `admin` 403 并写 `auth.authorization.denied` 审计）。
  - 成功响应：`200 OK`，`Content-Type: application/zip`，`Content-Disposition` 文件名为 `diagnostics-{bundleId}.zip`；ZIP 顶层仅含 `configuration.json`、`database.json`、`health.json`、`license.json`、`log-summary.json`、`metrics.json`、`version.json` 与 `manifest.json`（清单记录 7 个内容文件的 `path`/`sizeBytes`/`sha256`）。
  - 扫描阻断：包内任一文件命中 PHI、DICOM UID、令牌/秘密、私钥或连接字符串规则时返回 `409 Conflict`，响应体 `{ code: "DIAGNOSTICS_BUNDLE_BLOCKED", message, findings: [{ file, category }] }`；`findings` 仅含匿名文件标识与类别，不回显原始值，不返回 ZIP，并写 `DIAGNOSTICS_BUNDLE_BLOCKED`（`Denied`）审计。
  - 导出成功写 `DIAGNOSTICS_BUNDLE_EXPORTED`（`Success`）审计，Resource 为 `diagnostics:bundle`；构建异常返回 `503 Service Unavailable` `DIAGNOSTICS_BUNDLE_UNAVAILABLE`，不输出异常详情。
  - 诊断包内容白名单、扫描类别与限制见 `docs/diagnostics.md`。

### 兼容性说明

- 为非破坏性新增：既有端点路径、认证方式、错误响应体结构 `{ code, message, details }` 与角色策略名称保持不变。
- OpenAPI 文档 `GET /openapi/v1.json` 自动覆盖新增 `/api/v1/diagnostics/bundle` 路径。
- 诊断包不包含 PHI、原始 UID、令牌、私钥、连接凭据、原始日志/配置文本或敏感指标明细。

## 0.6.0-dev（M4-T5，2026-12-23）

### 新增

- **`POST /api/v1/backup`**：创建备份目录（`database.dump`/`config.json`/`manifest.json`），授权策略 `Admin`（未认证 401，非 `admin` 403 并写 `auth.authorization.denied` 审计）。
  - 响应：`{ backupId, backupPath, createdAt, applicationVersion, migrationVersion, files: [{ fileName, sha256, sizeBytes }], excludedItems }`。
  - 排除项声明固定包含 `dataprotection_key_ring` 与 `deident_mapping_data`；`public.deident_mapping` 仅保留表结构不导出数据。
  - 错误：`BACKUP_FAILED`、`BACKUP_PROCESS_FAILED`（500）；`BACKUP_TIMEOUT`（504）。
- **`POST /api/v1/restore`**：从备份目录恢复，授权策略 `Admin`。
  - 请求体：`{ "backupPath": "<目录>", "force": false }`；缺少或空 `backupPath` 返回 400 `VALIDATION_FAILED`。
  - 响应：`{ backupPath, backupId, backupMigrationVersion, targetMigrationBefore, force, missingFiles, extraFiles, checksumMismatches }`；一致性报告对照 `DicomObjects` 索引与 `<DataRoot>/spool/objects`，不静默删除任何文件。
  - 前置检查：清单/Hash 校验 → 目标库空或 `force` → 目标迁移版本不得高于备份版本（`force` 也拒绝）→ Spool 可写 → `pg_restore --clean --if-exists --no-owner --no-privileges --exit-on-error`。
  - 错误：`RESTORE_BACKUP_NOT_FOUND`（404）；`RESTORE_MANIFEST_INVALID`、`RESTORE_INTEGRITY_FAILED`（400）；`RESTORE_TARGET_NOT_EMPTY`、`RESTORE_MIGRATION_INCOMPATIBLE`、`RESTORE_SPOOL_NOT_WRITABLE`（409）；`RESTORE_TIMEOUT`（504）；`RESTORE_PROCESS_FAILED`、`RESTORE_FAILED`、`RESTORE_VERIFICATION_FAILED`（500）。
- **`GET /api/v1/config/export`**：导出脱敏配置快照（含 `schemaVersion`、`apiListenUrl`、各配置节白名单字段与 `environmentVariables` 存在性标记），不包含密码、连接串凭据或密钥；授权策略 `Admin`。
- **`POST /api/v1/config/import`**：请求体为配置快照 JSON；严格校验失败返回 400 `CONFIG_INVALID` 且 `details` 列出错误；成功返回 `{ valid: true, errors: [], snapshot }`。仅校验与归一化，不热更新运行期配置；授权策略 `Admin`。
- **`Backup` 配置节**：`BackupRootPath`（默认 `./backups`）、`PgDumpExecutablePath`（默认 `pg_dump`）、`PgRestoreExecutablePath`（默认 `pg_restore`）、`ProcessTimeoutSeconds`（默认 `600`，> 0），启动校验失败抛出 `InvalidOperationException("Invalid Backup configuration: ...")`。
- **部署与运维**：新增 `docs/deployment.md`、`docs/troubleshooting.md`、systemd 单元 `deployment/systemd/imagingflow-{api,worker}.service` 与 `scripts/ops/{backup,restore,upgrade,rollback}.sh`；API Docker 镜像安装 `postgresql-client` 并挂载 `backup-data` 卷。

### 兼容性说明

- 均为非破坏性新增：既有端点路径、认证方式、错误响应体结构 `{ code, message, details }` 与角色策略名称保持不变。
- OpenAPI 文档 `GET /openapi/v1.json` 自动覆盖新增的 4 个 `/api/v1` 路径。
- 备份/恢复进程连接凭据仅通过 `PG*` 环境变量传递，不进入命令行参数或日志；配置导出/备份不包含 DataProtection 密钥环与脱敏映射数据。
- 升级/回滚脚本依赖 `dotnet-ef`（或通过 `IMAGINGFLOW_MIGRATIONS_CMD`/`IMAGINGFLOW_ROLLBACK_MIGRATIONS_CMD` 覆盖）与已发布程序集，操作顺序见 `docs/deployment.md`。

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
