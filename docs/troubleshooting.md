# 故障排查

本文档汇总部署、升级、备份恢复、配置导入导出与可观测性相关故障的排查方法。部署步骤见 [deployment.md](./deployment.md)，可观测性运维见 [operations.md](./operations.md)，错误码与日志事件见 [logging-and-error-codes.md](./logging-and-error-codes.md)。

## 1. 启动与部署

| 现象 | 可能原因 | 处理 |
|---|---|---|
| 服务启动即退出，日志出现 `InvalidOperationException: Invalid ... configuration` | 配置节校验失败（`Gateway`/`Database`/`Dicom`/`Storage`/`Auth`/`Delivery`/`Observability`/`Backup`） | 按错误消息修正 `/etc/imagingflow/imagingflow.env` 或 Compose 环境变量；完整校验规则见 `logging-and-error-codes.md` 第 4 节 |
| systemd 状态 `failed`，`journalctl -u imagingflow-api` 提示 `Permission denied` | `ProtectSystem=strict` 下路径不在 `ReadWritePaths`，或目录属主不是 `imagingflow` | 核对 `/var/lib/imagingflow`、`/var/backups/imagingflow` 权限并更新单元 `ReadWritePaths` 后 `systemctl daemon-reload` |
| 修改 env 文件后配置未生效 | 未重启服务 | `systemctl restart imagingflow-api.service imagingflow-worker.service`；配置仅在启动时绑定 |
| Compose 中 api/worker 正常但无法访问 `http://localhost:5080` | 端口映射或监听地址不一致 | 检查 `.env` 的 `GATEWAY_API_PORT` 与 `Api__ListenUrl`，`docker compose ps` 与 `docker compose logs api` |
| `/health/ready` 返回 503 | `database` 不可达或存在待应用迁移，或 `spool` 不可写 | 按响应 `checks` 与 `errorCode` 逐项处理：执行迁移、检查数据库连接串与网络、检查 Spool 权限与磁盘 |
| `/health/ready` 返回 `degraded` | 数据库存在待应用迁移，或 `dicom_listener` 心跳缺失/过期/非 `listening` | 执行迁移；确认 WorkerHost 运行、`worker.dicom_listener` 心跳在超时窗口内更新 |
| 升级脚本失败后服务未自动恢复 | 迁移或启动失败时脚本保持服务停止并提示回滚 | 查看 `journalctl` 与迁移输出，修复后用 `scripts/ops/rollback.sh <backupPath> [--release-dir <旧目录>]` 回滚 |

## 2. 备份与恢复

| 现象 | 可能原因 | 处理 |
|---|---|---|
| `POST /api/v1/backup` 返回 `BACKUP_FAILED` | 备份根目录不可写、连接串无效或 `pg_dump` 无法启动 | 检查 `Backup:BackupRootPath` 权限/磁盘、`Database:ConnectionString`、`pg_dump` 可执行路径与版本；查看事件 4100/4103 |
| `POST /api/v1/backup` 返回 `BACKUP_PROCESS_FAILED` | `pg_dump` 退出码非 0 | 查看事件 4101 的退出码与 stderr；常见为连接失败、认证失败、权限不足或数据库不存在 |
| `POST /api/v1/backup` 返回 `BACKUP_TIMEOUT` | `pg_dump` 超过 `Backup:ProcessTimeoutSeconds` | 检查数据库负载与网络，必要时调大超时并重试；失败时已清理部分备份目录 |
| 备份目录仅残留空目录或临时文件 | 备份过程异常中断 | 检查事件 4104（清理失败）；确认无残留后手工删除残留目录 |
| `POST /api/v1/restore` 返回 `RESTORE_BACKUP_NOT_FOUND` | `backupPath` 为空、非法或目录不存在 | 传入备份绝对路径并确认目录存在 |
| `RESTORE_MANIFEST_INVALID` | `manifest.json` 缺失、非法 JSON/未知字段、格式/版本/Schema 不支持、文件名不符或缺少排除项声明 | 使用由本系统生成的完整备份目录，勿手工修改清单；校验清单与 `BackupLayout` 约定一致 |
| `RESTORE_INTEGRITY_FAILED` | `database.dump`/`config.json` 缺失、大小不符或 SHA-256 不匹配 | 备份文件被移动或篡改；重新创建备份并校验文件完整性 |
| `RESTORE_TARGET_NOT_EMPTY` | 目标库非空且未传 `force` | 确认是否可覆盖；确认后使用 `force: true` 或 `restore.sh <path> --force` |
| `RESTORE_MIGRATION_INCOMPATIBLE` | 目标库迁移版本高于备份 `migrationVersion`（即使 `force` 也拒绝） | 先回退迁移版本（`rollback.sh` 或 `dotnet ef database update <备份迁移版本>`）再恢复 |
| `RESTORE_SPOOL_NOT_WRITABLE` | `<DataRoot>/spool` 不存在或不可写 | 创建并授权 Spool 目录，确认 API 服务账号可写入；检查磁盘只读/满 |
| `RESTORE_PROCESS_FAILED` | `pg_restore` 退出码非 0 | 查看事件 4111 的退出码与 stderr；常见为目标库被占用、数据库名错误、权限不足或 `pg_restore` 缺失 |
| `RESTORE_TIMEOUT` | `pg_restore` 超过 `Backup:ProcessTimeoutSeconds` | 检查数据库负载与锁，必要时调大超时后重试 |
| `RESTORE_VERIFICATION_FAILED` | 恢复后无法读取对象索引或一致性校验异常 | 查看事件 4114；确认数据库可读与 `DicomObjects` 表存在 |
| 恢复成功但 `missingFiles`/`extraFiles`/`checksumMismatches` 非空 | 数据库索引与 Spool 文件不一致（如恢复了不同环境的备份或文件被改动） | 按报告人工核对或补齐 Spool 文件；系统不会静默删除任何文件 |
| 备份/恢复接口返回 403 | API Key 不是 `admin` 角色或未携带 `X-Api-Key` | 使用 `admin` 角色凭证；非 Admin 越权会写 `auth.authorization.denied` 审计 |

## 3. 配置导入导出

| 现象 | 可能原因 | 处理 |
|---|---|---|
| `POST /api/v1/config/import` 返回 `400 CONFIG_INVALID` | JSON 非法、Schema 版本不符、缺少配置节、字段超出校验范围 | 按响应 `details` 逐项修正；可先用 `GET /api/v1/config/export` 获取合法结构作为模板 |
| 导入成功但运行配置未变化 | 导入仅校验与归一化，不热更新运行期配置 | 将返回的归一化快照写入 env/appsettings 并重启服务 |
| 导出结果不含连接串密码/密钥 | 设计如此：导出为脱敏快照 | 秘密需在部署环境中单独管理，不通过配置导出传递 |

## 4. 可观测性与告警

| 现象 | 可能原因 | 处理 |
|---|---|---|
| `/api/v1/metrics` 返回 `503 METRICS_UNAVAILABLE` | 指标采集失败（如 Spool 卷快照不存在、数据源异常） | 查看 `Metrics collection failed.` 日志；确认 WorkerHost 运行并成功写入 Spool 卷快照 |
| `/api/v1/alerts` 返回 `400 QUERY_INVALID` | 分页或排序参数非法 | 使用 `page>=1`、`1<=pageSize<=200`，`sort` 仅 `triggeredAt`/`alertType`/`severity` 加可选 `:asc|:desc` |
| 告警未产生或重复产生 | 阈值未超过（条件为严格大于）、冷却窗口命中、后台周期未到、数据库不可达跳过评估 | 对照 `docs/operations.md` 第 5 节与 Warning 日志；核对 `AlertCooldownSeconds` 与最近 `alert_event.triggered_at` |
| `dicom_listener` 持续降级 | WorkerHost 未运行、监听器启动失败或心跳写入失败 | 检查 WorkerHost 日志与 DICOM SCP 监听日志；确认 `system_setting` 中 `worker.dicom_listener` 可读取且未过期 |

## 5. 常用诊断命令

```bash
# 服务状态与日志
systemctl status imagingflow-api.service imagingflow-worker.service
journalctl -u imagingflow-api.service -n 200 --no-pager
journalctl -u imagingflow-worker.service -n 200 --no-pager

# 健康检查
curl -i http://127.0.0.1:5080/health/live
curl -i http://127.0.0.1:5080/health/ready

# 备份与恢复
IMAGINGFLOW_ADMIN_API_KEY=<admin-key> scripts/ops/backup.sh
IMAGINGFLOW_ADMIN_API_KEY=<admin-key> scripts/ops/restore.sh /var/backups/imagingflow/<backup-id>
sha256sum /var/backups/imagingflow/<backup-id>/database.dump /var/backups/imagingflow/<backup-id>/config.json

# 数据库与对象索引
psql "$DATABASE_CONNECTION" -c "SELECT * FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\" DESC LIMIT 5;"
psql "$DATABASE_CONNECTION" -c "SELECT count(*) FROM public.dicom_object;"

# Docker Compose
docker compose ps
docker compose logs --tail=200 api worker postgres
docker compose config --quiet
```

## 6. M7 试用期常见问题

### 6.1 Docker 构建卡在拉取基础镜像

- 现象：`docker compose up --build` 长时间停在 `FROM mcr.microsoft.com/dotnet/sdk:10.0`，或日志出现连接重置/超时。
- 处理：在可访问的镜像仓库环境重试，或通过 `DOTNET_SDK_IMAGE` / `DOTNET_ASPNET_IMAGE` 指定同一主版本的内部镜像/已缓存镜像，例如：
  ```bash
  DOTNET_SDK_IMAGE=<registry>/dotnet/sdk:10.0 DOTNET_ASPNET_IMAGE=<registry>/dotnet/aspnet:10.0 \
    bash scripts/dev/verify-docker.sh
  ```
- 离线 Docker 主机：在可构建主机 `docker save` api/worker 镜像后传输导入，或将部署切换为 systemd 候选包。

### 6.2 长稳/负载下投递吞吐异常偏低

- 现象：接收仍成功但 `Delivered` 长时间不增长；Worker 日志出现 `Queue worker lost job lease` 或每个对象完成后约 20 秒无新任务 claim。
- 处理：确认版本包含 M7-DEF-001 修复（`QueueSchedulerHostedService.RunHeartbeatAsync` 使用任务级租约取消令牌）；同时检查目标 `storescp` 是否健康、是否因并发/单连接限制导致失败重试退避。清理方法见 [known-issues.md](known-issues.md)。
- 排查命令：查询 `transfer_job` 状态分组与最近 `last_error_code`；查看 `transfer_attempt`；对目标端口执行 C-ECHO（`echoscu -aec <AE> <host> <port>`）。

### 6.3 发布包校验失败或部署启动失败

- 原生包必须执行 `sha256sum -c imagingflow-gateway-1.0.0-linux-x64.tar.gz.sha256`；改动/损坏包应重新生成，禁止上线。
- V1.0 自包含原生包不再依赖 `/usr/bin/dotnet`：systemd `ExecStart` 应为 `/opt/imagingflow/current/api/ImagingFlow.Gateway.ApiHost` 与 `/opt/imagingflow/current/worker/ImagingFlow.Gateway.WorkerHost`；若报 `ExecStart` 路径不存在，确认解包到 `releases/<版本>`、由 `install.sh` 切换 `current` 并按目标前缀重新执行 `install.sh`（其会替换单元内前缀）后 `systemctl daemon-reload`。
- 启动报数据目录/备份目录权限错误：确认 `imagingflow` 服务用户对 `/var/lib/imagingflow`、API 对 `/var/backups/imagingflow` 有读写权限；Worker 不应持有备份目录写权限（`ProtectSystem=strict` 与 `ReadWritePaths` 最小权限）。
- 健康检查失败：按 [operations.md](operations.md) §3 检查 `/health/live` 与 `/health/ready`；`/health/ready` 包含 database/spool/dicom_listener 检查原因。
- 仅启动 API 未启动 Worker 时 `/health/ready` 返回 `degraded`（`dicom_listener=degraded`）是预期状态；启动 Worker 后心跳与 DICOM 端口正常应转为 `ready`。
- 原生包升级/回滚中迁移失败：确认 `IMAGINGFLOW_RELEASE_LINK` 指向已切换的 `current`，备份目录与 `pg_dump`/`pg_restore` 可执行；按 [deployment.md](deployment.md) §4/§5 与 [migration-guide.md](migration-guide.md) 执行回滚或恢复升级前备份。

### 6.3.1 M8-T3 演练与容量问题

- 复现干净环境演练：`bash scripts/test/m8-release-rehearsal.sh`，需要 Docker（本地 `postgres:16-alpine`）、DCMTK（`dump2dcm`/`storescu`/`storescp`）与 Python 3；失败证据见 `artifacts/verification/m8-t3-rehearsal.json` 的 `failure` 与 `steps`。
- 容量告警/拒绝接收：核对 `Storage:WarningFreePercent=20`（> `CriticalFreePercent=10`）、`Storage:EmergencyReserveBytes=268435456` 与卷实际剩余；`/api/v1/storage/status` 的 `receptionAllowed=false` 时先扩容或清理（清理默认关闭，先试用 `/api/v1/cleanup/dry-run`）。非法阈值（如 Warning ≤ Critical）启动即退出并报 `Invalid Storage configuration`，详见 [storage-capacity-planning.md](storage-capacity-planning.md)。

### 6.4 互操作/合规脚本失败

- `m7-interop.sh` 报缺少 `echoscu/storescu/storescp`：安装 DCMTK 3.6.x；报 Docker 不可用：确保 Docker daemon 可访问（Testcontainers 需要）。
- `m7-compliance.sh` 报敏感键命中：从证据 JSON 移除 `password`、`secret`、`connectionString`、`apiKey`、`token`、`privateKey` 等字段；不要将 `.env` 或原始日志放入 `artifacts/verification/`。
- 文档/对外材料被指绝对合规措辞：按 [compliance-boundary.md](compliance-boundary.md) §10 改为客观描述技术控制与验证范围，删除认证式或绝对保证类表述。

