# 1.0.0 迁移与升级指南

- **适用版本：** 从 V1.0 发布候选（`1.0.0-rc.N`）或更早的 M7 试用候选（`0.9.0-m7-candidate`，若现场部署过）升级到 `1.0.0`
- **关联文档：** [release-notes-1.0.md](release-notes-1.0.md)、[deployment.md](deployment.md)、[operations.md](operations.md)、[api-contract-freeze.md](api-contract-freeze.md)、[backup-and-restore](#4-备份与回滚边界)
- **原则：** 备份先行、迁移只向前、失败回滚以恢复备份为准；升级窗口内停止接收/转发。

---

## 1. 升级前检查清单

| 项 | 操作 | 验证 |
|---|---|---|
| 版本确认 | 记录当前版本与 Git SHA（发布包 `manifest.json`、镜像标签/OCI labels、`IMAGINGFLOW_VERSION`/`IMAGINGFLOW_GIT_SHA`）；确认目标为 `1.0.0` | `GET /health/ready` 返回 200；核对包/镜像版本标识 |
| 备份 | 执行 `bash scripts/ops/backup.sh`（或 API `POST /api/v1/backup`），校验备份目录 `manifest.json` 与文件条目 | 备份文件可读、`manifest.json` 中各文件大小/SHA-256 校验通过并含 `migrationVersion` |
| 队列与任务 | 等待传输/导出/清理任务空闲或记录可恢复状态；禁止在迁移过程中写入 | 列表无运行中任务或已接受中断恢复策略 |
| 配置快照 | 导出配置（管理 API `/api/v1/config/export` 或复制 `appsettings.json` + 环境变量清单），核对配置键未废弃 | 与 [api-contract-freeze.md](api-contract-freeze.md) §6 对照，无未知键导致启动失败 |
| 外部依赖 | PostgreSQL 16+ 可用、磁盘空间满足容量阈值、DCMTK 仅测试端需要、TLS 证书未过期 | `pg_isready`、`df -h`、证书有效期检查 |
| License | 若启用商业功能，确认 `Security:Licensing` 配置与私钥绑定主机指纹可验签 | 查看 License 状态接口/日志；失效不阻断核心临床功能 |
| 停机窗口 | 通知使用方与上游 PACS/设备切换维护窗口 | 变更单与时间窗口确认 |

---

## 2. 配置迁移说明

### 2.1 配置来源与优先级

1. 环境变量（`__` 映射层级，例如 `Storage__Archive__Enabled=true`）覆盖
2. `appsettings.Production.json` / `appsettings.json`
3. 内置默认值

配置契约以 `contracts/config-keys.snapshot.txt` 冻结（101 键）。升级时请仅保留已声明键；未知键默认被忽略或按启动严格校验策略报错，需清理拼写错误。

### 2.2 V1.0 相对早期候选的配置变化

| 类别 | 键（节:属性） | 默认值/行为 | 迁移动作 |
|---|---|---|---|
| 存储生命周期 | `Storage:Archive:*`（见快照） | `Enabled=false`；关闭时保留本地对象、清理仅按保留策略判定 | 需要远程归档时按 [storage-lifecycle.md](storage-lifecycle.md)、[remote-storage.md](remote-storage.md) 配置并先验证远端只读/写权限 |
| 清理策略 | `Storage:CleanupEnabled`、`Storage:AllowCleanupWithoutArchive` 及批量/轮询键 | 默认 `CleanupEnabled=false`、`AllowCleanupWithoutArchive=false`（不清理） | 升级后先调用 `POST /api/v1/cleanup/dry-run` 观察候选（`cleanup_job.mode=DryRun`，不删文件），确认后再启用清理策略；清理模式见 [storage-lifecycle.md](storage-lifecycle.md) |
| 科研导出 | `Research:ReidentificationEnabled`、`Research:BurnedInOverrideEnabled`、`Research:ExportCleanupEnabled`、`Research:MappingAccessRoles` 等 | 重标识与导出清理默认关闭；烧录放行开关默认开启且仅授权角色可显式操作；映射访问仅最小权限角色 | 按 [anonymization-and-research-export.md](anonymization-and-research-export.md) 启用并配置角色白名单；开启重标识需书面审批与审计 |
| 安全 TLS/HTTPS | `Security:Tls:*`、`Security:Https:*` | 默认 HTTP 仅用于受控内网；生产强制建议 TLS | 按 [security.md](security.md) 与 [deployment.md](deployment.md) 配置证书路径与轮换周期后启用 |
| 诊断包 | 无独立配置节；通过管理 API/界面生成，默认脱敏 | 不包含凭据/私钥/映射明文 | 沿用；升级后执行一次脱敏扫描验证（见 [diagnostics.md](diagnostics.md)） |
| License | `Licensing:*` | 未配置时核心功能可用，商业功能不可用 | 配置 Ed25519 公钥与 License；验证失效仅影响商业功能 |

> 完整 101 项键名与类型见 [api-contract-freeze.md](api-contract-freeze.md) 附录 C。任何新增可选键均保持既有默认行为；自定义脚本不要依赖未冻结键名。

### 2.3 Docker 环境变量示例（升级前后保持）

```bash
Database__ConnectionString="Host=postgres;Port=5432;Database=imagingflow;Username=imagingflow;Password=<secret>"
Storage__RootPath="/var/lib/imagingflow/storage"
Storage__Archive__Enabled="false"
Dicom__DeliveryMaxAttempts="8"
Research__ReidentificationEnabled="false"
Security__Tls__Enabled="true"
Security__Tls__CertificatePath="/etc/imagingflow/tls/server.pfx"
Security__Https__CertificatePath="/etc/imagingflow/tls/server.pfx"
```

---

## 3. 数据库迁移

1. 停止写入：停止 api/worker（Docker Compose `docker compose stop api worker`；systemd 停止 `imagingflow-api`、`imagingflow-worker`）。
2. 执行备份（见 §4）。
3. 运行迁移（二选一）：
   - V1.0 自包含发布包（推荐）：`/opt/imagingflow/current/api/ImagingFlow.Gateway.ApiHost --migrate`（`upgrade.sh` 默认检测该路径并传入连接串；受限 staged 模式直接运行 `releases/<版本>/api/ImagingFlow.Gateway.ApiHost --migrate`）；
   - 源码/兼容方式：`dotnet ef database update --configuration Release --no-build`（需 `dotnet-ef` 10.0.x，`upgrade.sh` 在未检测到包内 apphost 时回退此命令，可用 `IMAGINGFLOW_MIGRATIONS_CMD` 覆盖）。
4. 迁移链（与 [api-contract-freeze.md](api-contract-freeze.md) §7 一致）：
   - `20261220053914_InitialCreate` → `20261222004705_AddStorageProtectionSchema` → `20261222020047_AddTransferJobStateMachine` → `20261222072546_AddRoutingDecisionPersistence` → `20261222104456_AddAuthPersistence` → `20261222144350_AddAlertEvents` → `20261223072042_AddDicomNodeUseTls` → `20261225025451_AddStorageLifecycleSchema` → `20261225053759_M6ResearchSchema`
5. 校验：查询 `__EFMigrationsHistory`（或 `dotnet ef migrations list --no-build`）应显示 9 条且末项为 `20261225053759_M6ResearchSchema` 无待迁移；备份 `manifest.json` 的 `migrationVersion` 与目标库一致。
6. 启动 api/worker，等待 `GET /health/ready` 200；检查任务队列、对象索引与转发恢复。

> 迁移只向前：V1.0 不支持通过旧二进制回退数据库 schema；回滚到旧版本必须恢复升级前备份并切换回旧发布包（见 §5）。

---

## 4. 备份与回滚边界

- **升级前备份（必须）：** `bash scripts/ops/backup.sh` 调用 API 在服务端 `Backup:BackupRootPath` 下生成 `<time>-<id>/`，包含 `database.dump`、`config.json` 与 `manifest.json`（含 `migrationVersion`、`applicationVersion`、文件 `sha256`/`sizeBytes` 与 `excludedItems`）；对象 Spool 文件位于数据目录 `spool/`，**不在备份目录内**，升级前应按现场方案单独快照或确保从备份时点起保留 Spool（见 [operations.md](operations.md) §8）。
- **升级失败处理：**
  1. 停止新版本服务；
  2. 恢复旧版本发布包（镜像标签回退 / `install.sh --rollback <旧版本> --no-systemd` 或更新 `current` 指向旧发布）；
  3. 如已执行迁移或写入不兼容数据，执行 `bash scripts/ops/restore.sh <备份目录> --force` 覆盖恢复（对非空库必须显式 `--force`；目标迁移版本高于备份时先回退迁移）；如 Spool 需要回到备份时点，按快照/备份目录人工补齐，系统不会静默删除 `extraFiles`；
  4. 启动旧版本并校验 `/health/ready`、对象索引、任务与转发。
- **备份恢复验证：** 恢复仅允许到空库或 `force=true` 覆盖的目标；目标迁移版本高于备份版本时即使 `force` 也拒绝（`RESTORE_MIGRATION_INCOMPATIBLE`）。恢复后核对响应 `missingFiles`/`extraFiles`/`checksumMismatches`。详见 [operations.md](operations.md) §8、[m8-t3-release-rehearsal.md](verification/m8-t3-release-rehearsal.md)。

---

## 5. 部署方式迁移步骤

### 5.1 Docker Compose（推荐）

```bash
# 1. 备份与停机（备份写入服务端 Backup:BackupRootPath，例如卷 backup-data）
IMAGINGFLOW_ADMIN_API_KEY=<admin-key> bash scripts/ops/backup.sh
docker compose stop api worker
# 2. 构建/替换 1.0.0 镜像（离线环境先 docker load/导入）
docker compose build api worker   # 或更新镜像后 up
# 3. 迁移
docker compose run --rm --entrypoint dotnet api ImagingFlow.Gateway.ApiHost.dll --migrate
# 4. 启动并健康检查
docker compose up -d api worker
curl -fsS http://127.0.0.1:5080/health/ready   # 映射端口由 GATEWAY_API_PORT 控制，默认 5080
```

### 5.2 Linux 自包含原生包 + systemd

```bash
# 产物：artifacts/release/imagingflow-gateway-1.0.0-linux-x64.tar.gz + .sha256
sha256sum -c imagingflow-gateway-1.0.0-linux-x64.tar.gz.sha256
sudo mkdir -p /opt/imagingflow-pkg-1.0.0
sudo tar -xzf imagingflow-gateway-1.0.0-linux-x64.tar.gz -C /opt/imagingflow-pkg-1.0.0
# 1) 先按运维流程停服并执行升级前备份；2) 安装新版（自动保留既有 env 与旧 releases）
sudo bash /opt/imagingflow-pkg-1.0.0/install.sh --prefix /opt/imagingflow --user imagingflow --skip-start
# 3) 迁移（自包含 apphost）
sudo -u imagingflow /opt/imagingflow/current/api/ImagingFlow.Gateway.ApiHost --migrate
# 4) 启动并验证
sudo systemctl start imagingflow-api.service imagingflow-worker.service
curl -fsS http://127.0.0.1:5080/health/ready
```

- 原生包为 `linux-x64` 自包含发布（运行时随包，不依赖宿主机 .NET SDK/运行时）；其他架构在发布流水线扩展构建。
- 首次安装时 `install.sh` 未检测到既有 `/etc/imagingflow/imagingflow.env` 会生成 `0600` 模板，须先补全并重启；升级时保留既有配置不覆盖。
- 若环境不具备 systemd（容器/受限主机），使用 `install.sh --no-systemd --skip-user --skip-start` 配合直启 `api/ImagingFlow.Gateway.ApiHost` 与 `worker/ImagingFlow.Gateway.WorkerHost`，演练方式见 `scripts/test/m8-release-rehearsal.sh`；生产建议 systemd 管理。

### 5.3 回滚到上一版本

```bash
# systemd 原生包：先停服，切换回旧发布；如已迁移/需回到备份时点，再强制恢复备份
sudo systemctl stop imagingflow-api.service imagingflow-worker.service
sudo bash /opt/imagingflow-pkg-rc1/install.sh --rollback 1.0.0-rc.1 --prefix /opt/imagingflow --no-systemd
# 1.0.0 未新增迁移时无需降级迁移；若曾执行不兼容迁移，先恢复备份（目标库迁移版本须与备份一致）
IMAGINGFLOW_ADMIN_API_KEY=<admin-key> bash scripts/ops/restore.sh <备份目录> --force
# 恢复后核对 Spool 与对象索引；系统不删除 extraFiles，按报告人工处理
sudo systemctl start imagingflow-api.service imagingflow-worker.service
curl -fsS http://127.0.0.1:5080/health/ready
```

```bash
# Docker Compose：停服后切回旧镜像 tag（使用旧版本 compose 覆盖文件），如需恢复备份再 up
docker compose stop api worker
docker compose up -d api worker   # 镜像 tag 指向旧版本；恢复备份时按需调用 restore.sh
```

> 数据库迁移只能向前：如果 `1.0.0` 未新增 schema 变更（从 `1.0.0-rc.N` 升级），可直接切回旧二进制；从更早候选升级且执行了迁移时，回滚必须恢复备份。以升级前备份的 `migrationVersion` 为准。演练结果见 [m8-t3-release-rehearsal.md](verification/m8-t3-release-rehearsal.md)。

---

## 6. 行为与契约兼容性

- `/api/v1` 端点、请求/响应 schema、错误响应 `{ code, message, details }`、配置键、审计动作、导出字段均冻结，见 [api-contract-freeze.md](api-contract-freeze.md)。`1.0.0` 相对 `0.9.0-dev` 无破坏性变更与新增功能。
- 管理 API 调用方需处理统一错误响应与分页字段（`items/page/pageSize/total`）；对 4xx/5xx 不应依赖 `message` 文本做逻辑判断，应使用 `code`。
- 脱敏导出包使用 Profile 版本与规则表快照哈希；升级不会自动改变既有 Profile，但重新导出前应核对 `rule_table_version`/`rule_snapshot_hash` 与审批记录一致。
- 升级后首次启动若配置含未知键或类型错误，服务将 fail-fast 退出并输出明确错误；按 §2 清理后重启。

---

## 7. 升级后验证清单

| 检查 | 期望 |
|---|---|
| `GET /health/live`、`GET /health/ready` | 200，数据库/存储检查通过 |
| `GET /api/v1/version`（如存在）或包/镜像版本标识 | `1.0.0` 与对应 Git SHA（`IMAGINGFLOW_VERSION`/`IMAGINGFLOW_GIT_SHA` 或包 `manifest.json`） |
| 对象索引与存储文件 | 数量与备份时一致；抽样 `sha256` 匹配 |
| 任务/队列 | 无异常丢失；中断任务按策略恢复或失败可见 |
| 转发验证 | 合成 DICOM 对象 C-ECHO + C-STORE 到目标成功，无重复投递 |
| 审计与日志 | 无 PHI/凭据泄露；升级后操作正常写入审计 |
| 备份一致性 | 升级后立即执行一次备份，核对 `manifest.json` 文件大小/SHA-256 与 `migrationVersion` |
