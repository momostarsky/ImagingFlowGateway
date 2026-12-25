# 运维手册：可观测性

本文档面向部署与运维人员，说明 ImagingFlow Gateway M4-T4 可观测性能力的配置、指标、健康检查、DICOM 监听心跳、告警与日志。错误码与审计动作的完整清单见 [logging-and-error-codes.md](./logging-and-error-codes.md)，API 契约变更见 [api-changelog.md](./api-changelog.md)。

## 1. 配置

可观测性配置位于 `Observability` 配置节（`ObservabilityOptions`），ApiHost 与 WorkerHost 启动时绑定并校验；校验失败抛出 `InvalidOperationException("Invalid Observability configuration: ...")` 并终止启动。

| 配置键 | 默认值 | 校验规则 | 说明 |
|---|---|---|---|
| `Observability:MetricsEndpointEnabled` | `true` | 布尔 | 是否映射 `GET /api/v1/metrics`；`false` 时该端点不注册（404） |
| `Observability:MetricsRefreshIntervalSeconds` | `15` | > 0 | 数据库聚合指标后台刷新周期（秒） |
| `Observability:AlertEvaluationIntervalSeconds` | `30` | > 0 | 告警评估后台任务周期（秒） |
| `Observability:AlertCooldownSeconds` | `300` | ≥ 0 | 同一去重键告警的冷却时间（秒）；`0` 表示不抑制 |
| `Observability:DeadLetterGrowthThreshold` | `10` | > 0 | 窗口内进入 Dead Letter 的任务数**超过**该阈值时告警 |
| `Observability:DeadLetterGrowthWindowMinutes` | `15` | > 0 | Dead Letter 增长统计窗口（分钟） |
| `Observability:DicomListenerHeartbeatIntervalSeconds` | `10` | > 0 | WorkerHost 写入 DICOM 监听心跳的周期（秒） |
| `Observability:DicomListenerHeartbeatTimeoutSeconds` | `30` | > 0 | 心跳超时阈值（秒），超过后 `/health/ready` 的 `dicom_listener` 降级 |
| `Observability:HealthCheckTimeoutSeconds` | `5` | > 0 | 单个健康检查（DB/Spool/心跳读取）的超时时间（秒） |

`appsettings.json` 示例：

```json
{
  "Observability": {
    "MetricsEndpointEnabled": true,
    "MetricsRefreshIntervalSeconds": 15,
    "AlertEvaluationIntervalSeconds": 30,
    "AlertCooldownSeconds": 300,
    "DeadLetterGrowthThreshold": 10,
    "DeadLetterGrowthWindowMinutes": 15,
    "DicomListenerHeartbeatIntervalSeconds": 10,
    "DicomListenerHeartbeatTimeoutSeconds": 30,
    "HealthCheckTimeoutSeconds": 5
  }
}
```

.NET 配置可直接通过环境变量覆盖（双下划线分隔层级），例如：

```bash
Observability__MetricsEndpointEnabled=false
Observability__MetricsRefreshIntervalSeconds=30
Observability__AlertCooldownSeconds=600
Observability__DicomListenerHeartbeatTimeoutSeconds=45
```

> 使用仓库自带 `docker-compose.yml` 时，需在对应服务的 `environment` 中显式映射后才会注入容器；`.env.example` 中的 `Observability__*` 示例适用于直接运行宿主进程、systemd 或 Kubernetes 等环境。

## 2. 指标

### 2.1 指标端点 `GET /api/v1/metrics`

- **授权**：要求 `Reader` 策略（`admin`/`operator`/`readonly`/`auditor` 均可读）；未认证返回 401，无权限返回 403 并写 `auth.authorization.denied` 审计。
- **响应**：`Content-Type: text/plain; version=0.0.4; charset=utf-8`，Prometheus 文本格式（`# HELP`/`# TYPE` + 样本）。
- **查询参数 `format`**：可省略或传 `prometheus`（忽略大小写与首尾空白）；其他值返回 `400 QUERY_INVALID`，`details` 为 `["format must be 'prometheus'."]`。
- **采集失败**：返回 `503 METRICS_UNAVAILABLE`（统一错误体 `{ code, message, details }`），并记录 `ApiHost` Warning 日志 `Metrics collection failed.`。典型原因是 WorkerHost 尚未写入 Spool 卷快照（见 2.3）。
- **关闭端点**：设置 `Observability:MetricsEndpointEnabled=false` 后不注册该路由（请求得到 404），不产生采集开销；后台刷新服务仍按周期运行，但抓取始终读取实时状态。

### 2.2 指标采集机制

- **后台周期刷新**：`MetricsCollectionService` 按 `MetricsRefreshIntervalSeconds` 周期调用 `MetricsCollector.CollectAsync` 刷新 `IMetricsCollector.Latest`；失败仅记录 Warning 日志 `Periodic metrics refresh failed; the next scrape still reads live state.`，不影响后续抓取。
- **抓取实时采集**：每次 `GET /api/v1/metrics` 都会同步执行一次 `CollectAsync`，读取数据库聚合结果、Spool 存储卷快照与清理候选数，因此指标反映抓取时刻的实时状态，而非上一次后台刷新结果。
- **数据库聚合**：`ObservabilityMetricsStore` 聚合 `transfer_job` 各状态计数、`transfer_attempt` 的尝试总数/失败或未知数/耗时、`storage_protection_event` 中 `CapacityRejected`/`ReceiveAborted` 等的拒绝原因计数（大小写与空白归一）。该查询按抓取/刷新周期执行，高频抓取时注意数据库负载，可扩大 `MetricsRefreshIntervalSeconds` 并避免过短抓取间隔。
- **清理候选数**：`CleanupCandidateMetricsProvider` 复用 `CleanupCandidateCalculator` 与存储策略，统计当前符合条件可清理的存储对象数量（不区分高风险候选）。
- **存储卷快照前提**：`gateway_storage_*` 指标读取 WorkerHost `StorageMonitorService`（周期 `Storage:MonitorIntervalSeconds`，默认 10 秒）写入的 `storage_volume` 中 Spool 路径最新快照（`free_bytes`/`spool_used_bytes`/`reserved_bytes`）。若快照不存在或路径不匹配，`CollectAsync` 抛出 `Spool storage volume snapshot is unavailable.`，指标端点返回 `503 METRICS_UNAVAILABLE`。排查时确认 WorkerHost 正在运行、`Gateway:DataRootPath` 与 ApiHost 一致且已至少完成一次存储监控周期。

### 2.3 指标清单

所有标签值仅取有限枚举，禁止直接使用 UID、AE Title、路径等高基数字符串，避免标签基数爆炸与 PHI 泄漏。

| 指标名 | 类型 | HELP | 标签（白名单） |
|---|---|---|---|
| `gateway_jobs_by_status` | gauge | Current transfer jobs grouped by finite status label. | `status`：`TransferJobStatus` 枚举名（`Pending`/`InProgress`/`Delivered`/`RetryWait`/`Unknown`/`Failed`/`DeadLetter`/`Cancelled`，每个状态均输出，非负） |
| `gateway_delivery_total` | counter | Total number of DICOM delivery attempts. | 无 |
| `gateway_delivery_failures_total` | counter | Total number of failed or unknown DICOM delivery attempts. | 无（钳制在 `[0, gateway_delivery_total]`） |
| `gateway_delivery_success_rate` | gauge | Share of delivery attempts that succeeded (0-1). | 无（`total <= 0` 时为 `0`，否则 `(total - failed) / total`） |
| `gateway_delivery_duration_seconds` | histogram | Delivery attempt duration histogram in seconds. | `le`：`0.05`、`0.1`、`0.25`、`0.5`、`1`、`2`、`5`、`10`、`30`、`60`、`+Inf`；另输出 `_sum` 与 `_count`。仅统计有限且非负的耗时 |
| `gateway_delivery_duration_seconds_quantile` | gauge | Delivery attempt duration quantiles in seconds. | `quantile`：`0.5`、`0.95`、`0.99`（线性插值，无样本时为 `0`） |
| `gateway_storage_free_bytes` | gauge | Free bytes reported by the spool storage volume snapshot. | 无（非负） |
| `gateway_storage_used_bytes` | gauge | Used spool bytes reported by the spool storage volume snapshot. | 无（非负） |
| `gateway_storage_reserved_bytes` | gauge | Reserved bytes reported by the spool storage volume snapshot. | 无（非负） |
| `gateway_reception_rejected_total` | counter | DICOM reception rejections grouped by finite reason label. | `reason`：`STORAGE_PROTECTION_CRITICAL`、`CAPACITY_RESERVATION_FAILED`、`CAPACITY_EXHAUSTED`、`CAPACITY_PROBE_FAILED`、`other`；空白或未知原因归入 `other`，5 个标签值始终全部输出 |
| `gateway_cleanup_candidates` | gauge | Number of storage objects currently eligible for cleanup. | 无（非负） |

### 2.4 Prometheus 抓取示例

```yaml
scrape_configs:
  - job_name: imagingflow-gateway
    metrics_path: /api/v1/metrics
    scheme: http
    authorization:
      type: Bearer
      credentials: <Reader 或更高权限的 API Key>
    static_configs:
      - targets: ['gateway-api:5080']
```

> 认证方式与其余管理 API 一致：Cookie 会话或 `X-Api-Key` 请求头；抓取通常使用只读/管理员令牌并通过请求头注入。

## 3. 健康检查

健康检查端点匿名可访问，供负载均衡、Compose/Kubernetes 探针使用。

| 端点 | 状态码 | 响应 | 说明 |
|---|---|---|---|
| `GET /health/live` | 恒 `200` | `{ "status": "ok", "service": "<ServiceName>" }` | 存活探针：仅表示 ApiHost 进程可响应，不依赖数据库、磁盘或 WorkerHost |
| `GET /health/ready` | `503` 或 `200` | `{ "status": "ready"\|"degraded"\|"unhealthy", "service": "...", "checks": { "database": "...", "spool": "...", "dicom_listener": "..." } }` | 就绪探针：聚合 `database`、`spool`、`dicom_listener` 三项检查 |

就绪状态汇总规则：

- 任一检查 `Unhealthy` → 响应 `status = "unhealthy"`，HTTP `503`（Kubernetes/负载均衡摘除流量）。
- 无 `Unhealthy` 但存在 `Degraded` → `status = "degraded"`，HTTP `200`（保持服务，但需运维关注）。
- 全部 `Healthy` → `status = "ready"`，HTTP `200`。

`checks` 中各键值为对应检查状态的英文小写（`healthy`/`degraded`/`unhealthy`）。各检查项明细：

| 检查键 | 正常 | 降级（Degraded） | 不健康（Unhealthy） | `data.errorCode` |
|---|---|---|---|---|
| `database` | 可连接且迁移无待应用项 | 可连接但存在待应用迁移：`Database has pending migrations.` | 不可达：`Database is unreachable.`；超时：`Database health probe timed out.`；其他异常：`Database health probe failed.` | `MIGRATIONS_PENDING`；`DATABASE_UNREACHABLE`；`DATABASE_PROBE_TIMEOUT`；`DATABASE_PROBE_FAILED` |
| `spool` | 向 `<spool>/temp` 写入并删除探针文件成功：`Spool directory is writable.` | — | 超时：`Spool write probe timed out.`；其他（IO/权限）：`Spool directory is not writable.` | `SPOOL_PROBE_TIMEOUT`；`SPOOL_UNWRITABLE` |
| `dicom_listener` | 心跳存在、可解析、状态为 `listening` 且未超时：`DICOM listener is listening.` | 心跳缺失、非法、非 `listening`、过期或读取超时/失败（见 4 节） | — | `DICOM_LISTENER_HEARTBEAT_MISSING`、`DICOM_LISTENER_HEARTBEAT_INVALID`、`DICOM_LISTENER_NOT_LISTENING`、`DICOM_LISTENER_HEARTBEAT_STALE`、`DICOM_LISTENER_HEARTBEAT_TIMEOUT`、`DICOM_LISTENER_HEARTBEAT_UNAVAILABLE` |

超时：`database`、`spool`、`dicom_listener` 均使用 `Observability:HealthCheckTimeoutSeconds`（默认 5 秒）作为单次检查超时。`spool` 检查会在 `<spool>/temp` 创建并删除 `.ready-probe-<guid>` 临时文件（2 字节），需确保该目录可写且不遗留探针文件。

> 典型降级场景：WorkerHost 停止运行后，`dicom_listener` 心跳超过 `DicomListenerHeartbeatTimeoutSeconds` 变为 `Degraded`（`/health/ready` 返回 `200` 且 `status = "degraded"`），提醒运维恢复 Worker；数据库不可达或 Spool 不可写直接返回 `503`。

## 4. DICOM 监听心跳

- **写入方**：WorkerHost 的 `DicomListenerHeartbeatService`，随 `DicomScpHostedService` 启停接线。
- **存储位置**：`system_setting` 表，键为 `worker.dicom_listener`（`DicomListenerHeartbeat.SettingKey`）。
- **值格式（JSON）**：`{ "status": "listening"|"stopped", "listenIpAddress": "<ip>", "port": 11112, "aeTitle": "<AE>", "updatedAt": "<ISO-8601 UTC>" }`。
- **写入时机**：监听器启动后写入 `listening`；监听停止/异常退出后写入 `stopped`；运行期间按 `Observability:DicomListenerHeartbeatIntervalSeconds`（默认 10 秒）周期刷新 `updatedAt`。
- **读取与判定**：ApiHost 的 `DicomListenerHealthCheck` 读取该键，若心跳缺失、无法解析、`status` 非 `listening`（忽略大小写）、`now - updatedAt` 超过 `DicomListenerHeartbeatTimeoutSeconds`（默认 30 秒）或读取超时/异常，则 `dicom_listener` 为 `Degraded`，不导致 `Unhealthy`。
- **写入失败**：仅记录 Warning 日志，不中断监听；心跳持续失败会表现为 `dicom_listener` 降级。
- **日志**：`DicomListenerHeartbeatService` 写入失败时记录 `Failed to persist DICOM listener heartbeat {SettingKey}: {Reason}`（超时，`Reason=timeout`）或 `Failed to persist DICOM listener heartbeat {SettingKey}.`（异常，附异常对象）。

排查命令示例：

```bash
psql "$DATABASE_URL" -c "SELECT setting_key, setting_value, updated_at FROM system_setting WHERE setting_key = 'worker.dicom_listener';"
```

## 5. 告警

### 5.1 告警类型与触发条件

告警由 ApiHost 的后台服务 `AlertEvaluationService` 按 `Observability:AlertEvaluationIntervalSeconds`（默认 30 秒）周期触发 `AlertEvaluator.EvaluateAsync` 评估，持久化到 `alert_event` 表（字段：`id`、`alert_type`、`dedup_key`、`severity`、`message`、`status`、`triggered_at`）。

| 告警类型（`alert_type`） | 去重键（`dedup_key`） | 严重级别 | 触发条件 | 说明 |
|---|---|---|---|---|
| `database_unavailable` | `database_unavailable` | `critical` | `IDatabaseHealthProbe.CheckAsync` 返回 `CanConnect = false`（或探针抛非取消异常，按不可达处理） | 触发后本轮评估直接返回，不执行 Dead Letter 统计查询 |
| `dead_letter_growth` | `dead_letter_growth` | `warning` | 数据库可达且 `CountDeadLettersSinceAsync(now - DeadLetterGrowthWindowMinutes)` **大于** `DeadLetterGrowthThreshold` | 消息格式：`{count} jobs entered dead-letter within {window} minutes (threshold {threshold}).` |

- 告警初始状态为 `open`（`status = "open"`）。
- 评估步骤失败（数据库探针、Dead Letter 统计或告警写入）仅记录 Warning 日志 `Alert evaluation step {Step} failed; evaluation continues on the next tick.`，并在下一个周期重试；后台循环外层异常记录 `Alert evaluation loop failed; retrying on the next tick.`。
- 告警触发时记录 Warning 日志 `Alert triggered AlertType={AlertType} Severity={Severity} Message={Message}`。

### 5.2 去重与冷却

- `AlertStore.TryWriteAsync` 按 `dedup_key` 检查最近一条告警的 `triggered_at`：若 `now - 最近 triggered_at < AlertCooldownSeconds`，抑制本次写入并返回 `null`，不写审计；冷却为 `0` 时不抑制。
- 冷却命中时日志与审计均不产生，避免告警风暴；冷却结束后若条件仍满足会再次写入新记录。

### 5.3 审计 `ALERT_TRIGGERED`

告警成功写入后写审计事件：`Actor = system`、`Action = ALERT_TRIGGERED`、`Resource = alert:{alertType}`、`Timestamp = TriggeredAt`、`Outcome = Success`。冷却命中并未写入告警时不写审计；审计写入失败仅记录日志、不影响已写入的告警。审计动作清单见 [logging-and-error-codes.md](./logging-and-error-codes.md) 第 3 节。

### 5.4 存储 Critical 只读

`/api/v1/alerts` 响应中的 `storageCritical` 直接读取 M2 `storage_protection_event` 中最近一条 `StateChanged` 事件，**不重复写入**新的状态变化事件、告警事件或审计事件（存储保护状态迁移本身只写 `storage_protection_event`，见 `logging-and-error-codes.md`）：

- 最新 `StateChanged` 事件的 `to_status` 为 `Critical` → `{ "isCritical": true, "status": "critical", "volumeId": ..., "reasonCode": ..., "latestStateChangedAt": ... }`。
- 最新 `StateChanged` 事件的 `to_status` 为其他非 `Critical` 状态 → `{ "isCritical": false, "status": "normal", ... }`；`to_status` 为空 → `status = "unknown"`。
- 不存在 `StateChanged` 事件 → `{ "isCritical": false, "status": "unknown", "volumeId": null, "reasonCode": null, "latestStateChangedAt": null }`。

存储 Critical 期间接收侧保持只读/拒绝语义，运维应通过 `/api/v1/storage/status`、`/api/v1/storage/events` 定位原因并恢复容量。

### 5.5 告警查询端点 `GET /api/v1/alerts`

- **授权**：要求 `Reader` 策略（未认证 401，无权限 403 并写 `auth.authorization.denied` 审计）。
- **查询参数**：
  - `page`（默认 `1`，≥ 1 整数）、`pageSize`（默认 `50`，1–200 整数）。
  - `sort`：格式 `field[:asc|desc]`，字段名与方向忽略大小写；白名单 `triggeredAt`（默认 `desc`）、`alertType`、`severity`。
  - 非法分页、未知排序字段或非法方向返回 `400 QUERY_INVALID`（`message = "Alert query parameters are invalid."`，`details` 列出具体字段错误）。
- **响应**：HTTP 200：

```json
{
  "items": [
    {
      "id": "0f8b...",
      "alertType": "dead_letter_growth",
      "dedupKey": "dead_letter_growth",
      "severity": "warning",
      "message": "12 jobs entered dead-letter within 15 minutes (threshold 10).",
      "status": "open",
      "triggeredAt": "2026-12-22T08:00:00+00:00"
    }
  ],
  "page": 1,
  "pageSize": 50,
  "total": 1,
  "storageCritical": {
    "isCritical": false,
    "status": "unknown",
    "volumeId": null,
    "reasonCode": null,
    "latestStateChangedAt": null
  }
}
```

### 5.6 告警相关配置示例

```json
{
  "Observability": {
    "AlertEvaluationIntervalSeconds": 30,
    "AlertCooldownSeconds": 300,
    "DeadLetterGrowthThreshold": 10,
    "DeadLetterGrowthWindowMinutes": 15
  }
}
```

## 6. 日志事件

新增结构化日志事件（`[LoggerMessage]`）如下，完整约定见 [logging-and-error-codes.md](./logging-and-error-codes.md) 第 1.4 节：

| 组件 | 级别 | 消息模板 |
|---|---|---|
| `ApiHost` | Warning | `Metrics collection failed.` |
| `MetricsCollectionService` | Warning | `Periodic metrics refresh failed; the next scrape still reads live state.` |
| `AlertEvaluator` | Warning | `Alert evaluation step {Step} failed; evaluation continues on the next tick.` / `Alert triggered AlertType={AlertType} Severity={Severity} Message={Message}` |
| `AlertEvaluationService` | Warning | `Alert evaluation loop failed; retrying on the next tick.` |
| `DicomListenerHeartbeatService` | Warning | `Failed to persist DICOM listener heartbeat {SettingKey}: {Reason}` / `Failed to persist DICOM listener heartbeat {SettingKey}.` |

日志遵循既有 PHI 与秘密脱敏规则：不记录患者标识、完整 DICOM 数据集、令牌或密码。

## 7. 故障排查

| 现象 | 可能原因 | 处理 |
|---|---|---|
| `/api/v1/metrics` 返回 `503 METRICS_UNAVAILABLE` | WorkerHost 未运行或尚未写入 Spool 卷快照；数据源异常 | 查看 `Metrics collection failed.` 日志；确认 WorkerHost 存活、`Gateway:DataRootPath` 一致、`Storage:MonitorIntervalSeconds` 正常刷新；确认数据库可连接 |
| `/api/v1/metrics` 返回 `400 QUERY_INVALID` | `format` 非 `prometheus` | 去掉 `format` 参数或改为 `format=prometheus` |
| `/api/v1/metrics` 返回 `401`/`403` | 未携带有效凭证或角色不足 | 使用 `Reader` 及以上角色登录 Cookie 或 `X-Api-Key` |
| `/api/v1/metrics` 返回 `404` | `Observability:MetricsEndpointEnabled=false` | 如需抓取，改为 `true` 并重启 ApiHost |
| `/health/ready` 返回 `503` | `database` 不可达/探针超时/失败，或 `spool` 不可写 | 检查数据库连接与迁移状态、Spool 路径权限与磁盘；查看 `data.errorCode` 对应项 |
| `/health/ready` 返回 `200` 且 `status=degraded` | 数据库存在待应用迁移，或 `dicom_listener` 心跳缺失/非 listening/过期/读取失败 | 执行迁移；检查 WorkerHost 与 DICOM SCP 监听日志及 `worker.dicom_listener` 心跳记录 |
| `/health/live` 正常但 `/health/ready` 降级 | ApiHost 存活但依赖项异常 | 按 `checks` 逐项排查 |
| 告警未按预期产生 | 冷却窗口命中、阈值未超过（条件为 `>`）、评估周期未到、数据库不可达时只跳过 Dead Letter 评估 | 对照 5.1/5.2 条件与日志；必要时调整 `AlertCooldownSeconds`、阈值与窗口 |
| 告警重复写入 | 冷却到期后条件持续满足，或并发/多 ApiHost 实例未共享最近记录（当前依赖数据库最近记录判定） | 结合冷却与单实例部署约束评估；核对 `triggered_at` |
| `dicom_listener` 持续降级 | WorkerHost 未启动、监听器启动失败或心跳写入失败（数据库不可写/超时） | 查看 WorkerHost 日志中的心跳写入失败事件与 DICOM SCP 监听日志 |
| 指标标签出现预期之外的 `reason="other"` | 拒绝原因不在白名单或为空 | 检查 `storage_protection_event.reason_code`；白名单见 2.3 |

常用验证命令：

```bash
curl -s http://127.0.0.1:5080/health/live
curl -s -i http://127.0.0.1:5080/health/ready
curl -s -H "X-Api-Key: <reader-or-admin-key>" http://127.0.0.1:5080/api/v1/metrics | head -n 30
curl -s -H "X-Api-Key: <reader-or-admin-key>" "http://127.0.0.1:5080/api/v1/alerts?page=1&pageSize=20&sort=triggeredAt:desc"
```

## 8. 备份恢复、配置导入导出与运维脚本（M4-T5）

部署方式、systemd 单元说明与升级/回滚顺序见 [deployment.md](./deployment.md)；故障排查见 [troubleshooting.md](./troubleshooting.md)。

### 8.1 备份

- 端点：`POST /api/v1/backup`（策略 `Admin`，需 `admin` 角色凭证）。
- 目录：`<Backup:BackupRootPath>/<yyyymmddTHHmmssZ>-<shortguid>/`（默认根目录 `./backups`；systemd 为 `/var/backups/imagingflow`；Compose 为卷 `backup-data`）。
- 文件：`database.dump`（`pg_dump --format=custom --no-owner --no-privileges --no-password --exclude-table-data=public.deident_mapping`）、`config.json`（脱敏配置快照）、`manifest.json`（格式 `imagingflow.backup.v1`、清单版本 1、Schema 版本 1、`createdAt`、`applicationVersion`、`migrationVersion`、文件 `fileName`/`sha256`/`sizeBytes`、`excludedItems`）。
- 排除项：`dataprotection_key_ring`（DataProtection 密钥环不在备份内）、`deident_mapping_data`（`public.deident_mapping` 仅保留结构、不导出数据）。
- 失败清理：`pg_dump` 启动/执行失败或超时会清理未完成的备份目录；进程超时由 `Backup:ProcessTimeoutSeconds`（默认 600 秒）控制。
- 日志事件：4100 启动失败（Error）、4101 执行失败（Error）、4102 完成（Information）、4103 创建失败（Error）、4104 清理残留失败（Warning）；不记录连接密码或完整连接串。

### 8.2 恢复

- 端点：`POST /api/v1/restore`，请求体 `{ "backupPath": "<目录>", "force": false }`；策略 `Admin`。
- 前置检查顺序：
  1. 路径存在；
  2. 严格解析 `manifest.json` 并校验清单结构、格式/版本、固定文件名、文件条目哈希/大小与排除项声明；
  3. 校验 `database.dump`/`config.json` 存在、大小与 SHA-256；
  4. 读取目标库状态（是否为空、当前迁移版本）；
  5. 目标库非空且 `force=false` 拒绝（`RESTORE_TARGET_NOT_EMPTY`）；
  6. 目标迁移版本高于备份 `migrationVersion` 时拒绝，即使 `force=true`（`RESTORE_MIGRATION_INCOMPATIBLE`）；
  7. `<Gateway:DataRootPath>/spool` 存在且写入探针成功（失败 `RESTORE_SPOOL_NOT_WRITABLE`）；
  8. 执行 `pg_restore --clean --if-exists --no-owner --no-privileges --exit-on-error --dbname <db> <dump>`。
- `pg_dump`/`pg_restore` 连接参数仅通过 `PGHOST/PGPORT/PGDATABASE/PGUSER/PGPASSWORD/PGCONNECT_TIMEOUT` 等环境变量传递，不出现在命令行参数与日志中。
- 恢复后一致性报告：读取 `DicomObjects` 索引对照 `<DataRoot>/spool/objects` 文件，返回 `missingFiles`、`extraFiles`、`checksumMismatches`；**不静默删除任何 Spool 文件**，差异需运维人工核对。
- 日志事件：4110 前置检查读取目标库失败（Error）、4111 `pg_restore` 失败（Error）、4112 启动失败（Error）、4113 恢复完成及差异计数（Information）、4114 恢复后读取对象索引失败（Error）。
- 错误码与 HTTP 映射：`RESTORE_BACKUP_NOT_FOUND` 404；`RESTORE_MANIFEST_INVALID`、`RESTORE_INTEGRITY_FAILED` 400；`RESTORE_TARGET_NOT_EMPTY`、`RESTORE_MIGRATION_INCOMPATIBLE`、`RESTORE_SPOOL_NOT_WRITABLE` 409；`RESTORE_TIMEOUT` 504；`RESTORE_PROCESS_FAILED`、`RESTORE_FAILED`、`RESTORE_VERIFICATION_FAILED` 500。

### 8.3 配置导入导出

- `GET /api/v1/config/export`（Admin）：导出脱敏快照（`schemaVersion`、`apiListenUrl`、各配置节白名单字段、`environmentVariables` 存在性标记），不包含密码、连接串凭据或密钥。
- `POST /api/v1/config/import`（Admin）：请求体为配置快照 JSON；严格校验 JSON 结构、`schemaVersion`、`apiListenUrl`、各配置节取值范围与环境变量标记。失败返回 HTTP 400 `CONFIG_INVALID`、`details` 为错误列表；成功返回 `{ valid: true, errors: [], snapshot }`。
- 导入**仅校验与归一化**，不做运行期热更新；应用变更需更新配置并重启服务。

### 8.4 运维脚本

| 脚本 | 说明 |
|---|---|
| `scripts/ops/backup.sh` | 调用 `POST /api/v1/backup`，要求 `IMAGINGFLOW_ADMIN_API_KEY`；`IMAGINGFLOW_API_URL` 默认 `http://127.0.0.1:5080` |
| `scripts/ops/restore.sh <backupPath> [--force]` | 调用 `POST /api/v1/restore` |
| `scripts/ops/upgrade.sh [--skip-backup]` | 升级前备份并记录响应、停服、执行迁移、启动并轮询 `/health/ready`；失败提示回滚；V1.0 优先使用 `IMAGINGFLOW_RELEASE_LINK`（默认 `/opt/imagingflow/current`）下包内 `api/ImagingFlow.Gateway.ApiHost --migrate` |
| `scripts/ops/rollback.sh <backupPath> [--release-dir <dir>]` | 读取备份迁移版本，停服回退迁移，恢复备份（`--force`），可选切换发布链接并重启服务；V1.0 优先使用发布包内 apphost 执行迁移回退 |

升级/回滚脚本通过按行读取 env 文件键获取配置（不 `source` 执行文件），支持 `IMAGINGFLOW_ENV_FILE`、`IMAGINGFLOW_RELEASE_LINK`、`IMAGINGFLOW_API_SERVICE`、`IMAGINGFLOW_WORKER_SERVICE`、`IMAGINGFLOW_MIGRATIONS_CMD`/`IMAGINGFLOW_ROLLBACK_MIGRATIONS_CMD` 等覆盖变量；完整变量表见 [deployment.md](./deployment.md)。

### 8.5 `Backup` 配置项

| 配置键 | 默认值 | 校验规则 | 说明 |
|---|---|---|---|
| `Backup:BackupRootPath` | `./backups` | 非空 | 备份根目录 |
| `Backup:PgDumpExecutablePath` | `pg_dump` | 非空 | `pg_dump` 可执行文件 |
| `Backup:PgRestoreExecutablePath` | `pg_restore` | 非空 | `pg_restore` 可执行文件 |
| `Backup:ProcessTimeoutSeconds` | `600` | > 0 | `pg_dump`/`pg_restore` 超时（秒） |

`Backup` 配置校验失败抛出 `InvalidOperationException("Invalid Backup configuration: ...")` 并终止启动。

## 9. 存储生命周期与远程归档（M5）

存储生命周期配置、运维流程与故障排查详见 [storage-lifecycle.md](./storage-lifecycle.md)；远端挂载、权限、容量与错误码详见 [remote-storage.md](./remote-storage.md)。本节列出运维必须关注的关键点。

### 9.1 配置与默认值

- `Storage:Archive:Enabled=false`、`Storage:CleanupEnabled=false`、`Storage:AllowCleanupWithoutArchive=false` 默认全部关闭；启用同步时 `Storage:Archive:RemoteRootPath` 必须为绝对路径挂载点。
- 同步窗口按 Gateway 本地时区计算（`WindowStart` 左闭、`WindowEnd` 右开，支持跨日）；存储策略中的窗口可覆盖配置。
- 完整配置项与示例见 [remote-storage.md](./remote-storage.md) 第 2 节；ApiHost 与 WorkerHost 均需能访问同一远端挂载路径（ApiHost 用于恢复，WorkerHost 用于同步）。
- `.env.example` 提供 `Storage__Archive__*` 示例；Compose 需显式映射环境变量并挂载远端共享卷。

### 9.2 运行时行为

- `StorageSyncWorker`：按 `PollIntervalSeconds` 轮询，仅窗口内启动任务；窗口结束完成当前块后中断并记录续传偏移；默认关闭，异常不终止服务。
- 归档成功条件：远端大小与 SHA-256 均与本地一致后才写 `Verified` 副本与 `Archived` 状态；失败/中断保留本地文件并写告警，下个窗口重试。
- `CleanupWorker`：先持久化 `cleanup_job` 与 `cleanup_record`，事务提交后再删除文件；删除前复核 Verified 副本/大小/哈希、保留期、转发状态、路径穿越、卷锁与 License（高风险无归档模式要求 `Valid`）。
- 恢复：下载到 `spool/restore/<job>/` 临时区，校验大小/SHA-256 后原子移动至 `spool/objects/...`，提交状态并按 `RestoreJobRoutingMode` 重建任务；失败不改变原对象状态。

### 9.3 新增 API 与页面

- `GET /api/v1/archive/jobs`、`GET /api/v1/archive/jobs/{id}`、`POST /api/v1/archive/jobs/{id}/retry`、`GET /api/v1/archive/copies/{sopInstanceUid}`、`POST /api/v1/archive/restore`、`GET /api/v1/cleanup/jobs`、`GET /api/v1/cleanup/jobs/{id}/records`；权限矩阵见 [storage-lifecycle.md](./storage-lifecycle.md) 第 5 节。
- 管理界面 `/Archive` 展示归档任务、尝试记录、副本查询、清理任务/记录与恢复表单；`readonly`/`auditor` 只读，`admin`/`operator` 可恢复与重试。

### 9.4 新增告警与审计

- 告警类型：`archive_sync_failed`、`archive_sync_interrupted`、`archive_restore_failed`、`cleanup_delete_failed`（去重键包含对象标识，冷却由 `AlertStore` 控制）。
- 审计动作：`ARCHIVE_VERIFIED`、`ARCHIVE_FAILED`、`ARCHIVE_RESTORED`、`ARCHIVE_RESTORE_FAILED`、`ARCHIVE_JOB_RETRIED`、`LOCAL_OBJECT_DELETED`、`CLEANUP_DELETE_FAILED`、`CLEANUP_SKIPPED`。
- 错误码、原因码与配置校验补充见 [logging-and-error-codes.md](./logging-and-error-codes.md)。

### 9.5 常见问题定位

```bash
curl -s -H "X-Api-Key: <reader-key>" "http://127.0.0.1:5080/api/v1/archive/jobs?page=1&pageSize=20"
curl -s -H "X-Api-Key: <reader-key>" "http://127.0.0.1:5080/api/v1/cleanup/jobs?page=1&pageSize=20"
curl -s -H "X-Api-Key: <reader-key>" "http://127.0.0.1:5080/api/v1/alerts?page=1&pageSize=20&sort=triggeredAt:desc"
```

- 不生成归档任务：检查 `Storage:Archive:Enabled`、窗口/策略窗口、候选是否全部 `Delivered` 且无 Verified 副本、是否有活动任务。
- 归档反复失败：按 `archive_attempt.error_code` 区分远端不可达/权限/空间/超时/校验不符；先按 [remote-storage.md](./remote-storage.md) 排查挂载，再检查本地文件是否变化。
- 本地文件未删除：查看 `cleanup_record` 或跳过原因码；`LICENSE_RESTRICTED`/`HIGH_RISK_NOT_ALLOWED`/`COPY_NOT_VERIFIED`/`ARCHIVE_SIZE_MISMATCH`/`ARCHIVE_CHECKSUM_MISMATCH` 均表示安全门禁拦截。
- 恢复失败：查看响应 `items[].errorCode` 与 `archive_restore_failed` 告警；确认副本 `status=Verified` 且远端挂载可读。



## 10. 科研筛选与匿名化导出（M6）

配置、Profile 模式差异、烧录放行与清理运维详见 [anonymization-and-research-export.md](./anonymization-and-research-export.md)，合规边界见 [compliance-boundary.md](./compliance-boundary.md)。

### 10.1 关键配置

- `Research:MappingKeyPath`：32 字节映射密钥 Base64 文件（权限 0400）；空值或不可读时导出失败关闭，错误码 `MAPPING_KEY_UNAVAILABLE`/`MAPPING_KEY_PERMISSION_INSECURE`。密钥文件不进入普通备份。
- `Research:ExportRelativePath`（默认 `export`）、`Research:ExportCleanupEnabled`（默认 `false`）、`Research:ExportCleanupRetentionDays`（默认 `30`）。
- `Research:MaxQueryObjects`（默认 50000）、`Research:MaxQueryBytes`（默认 2 TiB）。
- `Research:MappingAccessRoles`（默认 `admin`）、`Research:ReidentificationEnabled`（默认 `false`）、`Research:BurnedInOverrideEnabled`（默认 `true`）。

### 10.2 导出区与缓存保护

- 导出写入 `<DataRootPath>/export/jobs/<jobId>/`，使用容量预留与临时文件 + rename；导出区不足或存储保护 Critical/Unavailable 时任务 `PausedByStorageProtection`，不阻塞 Spool 接收。
- `ExportCleanupService` 默认关闭；启用后仅清理超过保留期且未处于活动/待下载/被引用状态的导出目录，先写 `export_cleanup_record` 再删除。
- 下载/交付需要 `research_exporter` 或 `admin`；映射表默认仅 `admin` 可访问；重标识默认禁用。
- 备份排除：`BackupLayout.ExcludedItems` 包含 `data_protection_key_ring`、`deident_mapping_data`、`research_mapping_key`；恢复前检查必须包含这三项。

### 10.3 故障排查

- `EXPORT_STORAGE_CRITICAL` / `EXPORT_CAPACITY_INSUFFICIENT`：释放导出区空间或检查存储保护状态后重试任务。
- `EXPORT_PHI_SCAN_FAILED`：导出产物 PHI 扫描命中，交付目录已删除且已导出项置失败；纠正数据或规则后重试。
- `DEID_BURNED_IN_BLOCKED`：像素烧录风险，需授权用户显式放行（审计 `DEID_BURNED_IN_OVERRIDE`）或从源头处理。
- `MAPPING_KEY_UNAVAILABLE` / `MAPPING_KEY_PERMISSION_INSECURE`：检查 `Research:MappingKeyPath` 路径、内容长度与 `0400` 权限。

## 11. M7 部署、长稳与证据运维（试用期）

- **部署快速验证：** `scripts/dev/verify-docker.sh` 用于本地 Docker 健康检查；完整干净卷/包/静态校验执行 `bash scripts/test/m7-deployment.sh`（镜像地址适配见 [deployment.md](deployment.md) §11.3）。
- **V1.0 发布包与安装：** 自包含原生包由 `scripts/ops/package-native-release.sh --version <版本>` 生成（默认输出 `artifacts/release/`，含 `manifest.json`、`.sha256`、`sbom-<版本>.json`）；安装/升级使用包内 `deployment/install.sh`（保留既有 env，旧版本保留在 `releases/<旧版本>` 供回滚）。镜像由 `scripts/ops/build-release-images.sh --version <版本>` 构建（非 root 用户、版本标签）；可复现性与 SBOM 证据见 [verification/m8-t2-security.md](verification/m8-t2-security.md)。
- **V1.0 干净环境与容量验证：** `bash scripts/test/m8-release-rehearsal.sh`（受限主机 staged 模式，临时目录 + Docker PostgreSQL + DCMTK）覆盖干净安装、`rc.1 → 1.0.0` 升级、回滚切链+恢复升级前备份、OPS-001 空环境恢复与容量阈值校验；结果 `artifacts/verification/m8-t3-rehearsal.json`，步骤见 [verification/m8-t3-release-rehearsal.md](verification/m8-t3-release-rehearsal.md)。容量公式、默认阈值与预检命令见 [storage-capacity-planning.md](storage-capacity-planning.md)。
- **候选/既有包校验：** 升级前对发布物执行 `sha256sum -c <package>.sha256` 并核对 `manifest.json` 条目大小与哈希；校验失败禁止上线。
- **M8 合规与契约门禁：** 发布归档前执行 `bash scripts/test/m8-compliance.sh`（合规边界终稿、脱敏证据、敏感键与措辞）、`bash scripts/ci/check-contracts.sh`（静态快照）与 `ApiContractSnapshotIntegrationTests`（OpenAPI），证据位于 `artifacts/verification/m8-*.json`；详见 [api-contract-freeze.md](api-contract-freeze.md)、[m8-t1-contract-freeze.md](verification/m8-t1-contract-freeze.md)、[m8-t2-security.md](verification/m8-t2-security.md)。
- **长稳与故障回归：**
  ```bash
  # 快速（15s 负载 + 19 条故障演练）
  bash scripts/test/m7-stability.sh
  # 24h / 72h 长稳（预生产或试用窗口执行）
  bash scripts/test/m7-stability.sh --duration-seconds 86400
  bash scripts/test/m7-stability.sh --duration-seconds 259200
  ```
  长稳观察项：Worker 是否存活、发送失败数、`Delivered` 与发送数一致、无失败/死信异常增长、工作集内存趋势平稳、目标 SCP 落盘数一致；发现系统性缺陷按 [known-issues.md](known-issues.md) 流程回归修复。
- **互操作回归：** `bash scripts/test/m7-interop.sh`（需 Docker + DCMTK 3.6.x + 独立 fo-dicom 对端构建）；矩阵与现场清单见 [compatibility-matrix.md](compatibility-matrix.md)。
- **脱敏证据与措辞检查：** 发布/归档前执行 `bash scripts/test/m7-compliance.sh`，生成 `artifacts/verification/m7-t4-compliance-summary.json`；禁止归档 `.env`、密钥、证书私钥、映射数据或原始 PHI。归档材料不得使用绝对合规声明（见 [compliance-boundary.md](compliance-boundary.md) §10）。
- **日志与告警关注：** 投递故障关注任务 `LastErrorCode`、`TransferAttempt` 与 `failed`/`dead_letter` 告警；队列吞吐异常时检查 Worker 日志是否出现 `Queue worker lost job lease` 或长时间无新 claim（M7-DEF-001 已修复，若再现按缺陷处理）。

