# 部署手册

本文档面向部署与运维人员，说明 ImagingFlow Gateway 的 systemd 部署、Docker Compose 部署、升级与回滚顺序、备份恢复接口与配置导入导出。运维脚本位于 `scripts/ops/`，systemd 单元位于 `deployment/systemd/`。备份/恢复的业务语义与错误码见 [operations.md](./operations.md)、[logging-and-error-codes.md](./logging-and-error-codes.md)，排障见 [troubleshooting.md](./troubleshooting.md)。

## 1. 部署前提

- 运行时：Docker 镜像内置 .NET 10 ASP.NET Runtime；V1.0 自包含原生包（`api/ImagingFlow.Gateway.ApiHost`、`worker/ImagingFlow.Gateway.WorkerHost` apphost）**不再要求目标主机预装 .NET Runtime**；仅从源码构建/开发时需要 .NET 10 SDK。
- 数据库：PostgreSQL 16，启用所需迁移 `GatewayDbContext`。
- 备份/恢复：系统需提供 `pg_dump`、`pg_restore`，并在 API 服务账号 `PATH` 中可执行（或通过 `Backup:PgDumpExecutablePath`、`Backup:PgRestoreExecutablePath` 指定绝对路径）。Docker API 镜像已内置 `postgresql-client`。
- 升级/回滚：自包含原生包可直接执行当前版本目录下 `api/ImagingFlow.Gateway.ApiHost --migrate`（`upgrade.sh` 优先检测 `IMAGINGFLOW_RELEASE_LINK/current/api/ImagingFlow.Gateway.ApiHost`）；旧的源码发布方式仍可回退到 `dotnet ef`（需 `dotnet-ef` 10.0.x）或通过 `IMAGINGFLOW_MIGRATIONS_CMD` 覆盖迁移命令。升级/回滚脚本不依赖 `source` 环境文件，只按键读取，要求 env 文件中存在 `Api__ListenUrl`、`Database__ConnectionString`（或外部提供 `GATEWAY_DB_CONNECTION`）与 `IMAGINGFLOW_ADMIN_API_KEY`。
- 目录布局（systemd）：
  - 发布目录 `/opt/imagingflow/releases/<版本>/`，当前链接 `/opt/imagingflow/current`（`api/` 与 `worker/` 子目录）。
  - 数据根 `/var/lib/imagingflow`（Spool：`<DataRoot>/spool`；DataProtection 密钥环位于 `<DataRoot>/dataprotection`，由 `Auth:KeyRingRelativePath` 决定）。
  - 备份根 `/var/backups/imagingflow`。
  - 环境文件 `/etc/imagingflow/imagingflow.env`（权限 `0600`，属主 `root:imagingflow` 或 `imagingflow:imagingflow`）。

## 2. systemd 部署

1. 创建系统用户：`useradd --system --home /var/lib/imagingflow --shell /usr/sbin/nologin imagingflow`。
2. 创建目录并授权：

   ```bash
   install -d -o imagingflow -g imagingflow -m 0750 /var/lib/imagingflow /var/backups/imagingflow
   install -d -o imagingflow -g imagingflow -m 0750 /var/backups/imagingflow/upgrade
   install -d -o root -g imagingflow -m 0750 /etc/imagingflow
   ```

3. 使用 V1.0 自包含原生发布包与 `install.sh` 安装（推荐，替代手工复制发布目录）：见 §11.1；脚本会解包到 `releases/<版本>/` 并原子切换 `current` 链接、生成/保留 `0600` 环境文件，systemd 模式自动安装单元并启动。

   ```bash
   sha256sum -c imagingflow-gateway-1.0.0-linux-x64.tar.gz.sha256
   tar -xzf imagingflow-gateway-1.0.0-linux-x64.tar.gz -C /tmp/ifgw-release
   sudo bash /tmp/ifgw-release/install.sh --config-dir /etc/imagingflow \
     --data-dir /var/lib/imagingflow --backup-dir /var/backups/imagingflow
   ```

   首次安装会在 `/etc/imagingflow/imagingflow.env` 生成 `0600` 模板，需按下一项补全后重启服务；升级安装检测到既有 env 文件时保留不覆盖。现有手工部署目标主机也可继续按本节步骤直接放置 `api/` 与 `worker/` 目录。
4. 编写 `/etc/imagingflow/imagingflow.env`，至少包含：
   - `Gateway__DataRootPath=/var/lib/imagingflow`
   - `Api__ListenUrl=http://127.0.0.1:5080`（或实际监听地址）
   - `Database__ConnectionString=Host=...;Port=5432;Database=...;Username=...;Password=...`
   - `Backup__BackupRootPath=/var/backups/imagingflow`
   - `Backup__PgDumpExecutablePath=/usr/bin/pg_dump`、`Backup__PgRestoreExecutablePath=/usr/bin/pg_restore`
   - `Auth__BootstrapAdminUser`/`Auth__BootstrapAdminPasswordHash`（首次引导，完成后移除或改为安全值）
   - `IMAGINGFLOW_ADMIN_API_KEY=<admin 角色 API Key>`（仅升级/回滚/ops 脚本使用）
5. 安装单元并启动：

   ```bash
   cp deployment/systemd/imagingflow-api.service deployment/systemd/imagingflow-worker.service /etc/systemd/system/
   systemctl daemon-reload
   systemctl enable --now imagingflow-api.service imagingflow-worker.service
   ```

单元要点：

| 项 | `imagingflow-api.service` | `imagingflow-worker.service` |
|---|---|---|
| 启动命令 | `/opt/imagingflow/current/api/ImagingFlow.Gateway.ApiHost` | `/opt/imagingflow/current/worker/ImagingFlow.Gateway.WorkerHost` |
| 环境文件 | `/etc/imagingflow/imagingflow.env` | 同左 |
| 可写路径 | `/var/lib/imagingflow /var/backups/imagingflow` | `/var/lib/imagingflow` |
| 加固 | `NoNewPrivileges`、`ProtectSystem=strict`、`ProtectHome`、`PrivateTmp`、`PrivateDevices`、`ProtectKernel*`、`RestrictSUIDSGID`、`LockPersonality` | 同左 |
| 重启 | `Restart=on-failure`、`RestartSec=5`、`TimeoutStopSec=30` | 同左 |

> 注意：`ProtectSystem=strict` 使仅 `ReadWritePaths` 内路径可写；迁移时新增数据目录或副本路径必须同步加入 `ReadWritePaths`，否则备份/恢复会因路径不可写失败。Worker 只写 `/var/lib/imagingflow`，不授予备份目录权限。

验证：

```bash
systemctl status imagingflow-api.service imagingflow-worker.service
curl -fsS http://127.0.0.1:5080/health/live
curl -fsS http://127.0.0.1:5080/health/ready
```

## 3. Docker Compose 部署

1. `cp .env.example .env` 并设置 `POSTGRES_PASSWORD`、`BACKUP_*`、可观测性变量等；不要提交 `.env`。
2. 构建并启动：`docker compose up -d --build`。Compose 包含一次性的 `migrate` 服务（与 API 共用镜像，命令 `--migrate`，按 `Database__ConnectionString` 执行 `Database.MigrateAsync()`）；`api` 与 `worker` 通过 `depends_on` 等待 `migrate` 成功退出（`service_completed_successfully`）后再启动，空卷环境无需手工先迁移。
3. API 镜像基于 `mcr.microsoft.com/dotnet/aspnet:10.0`，安装 `postgresql-client`，以非 root 用户 `APP_UID` 运行，并创建 `/var/lib/imagingflow`、`/var/backups/imagingflow`。
4. 卷：
   - `postgres-data`：PostgreSQL 数据。
   - `gateway-data`：挂载到 api/worker 的 `/var/lib/imagingflow`（Spool 与密钥环）。
   - `backup-data`：挂载到 api 的 `/var/backups/imagingflow`（备份产物）。
5. API 环境变量映射 `Backup__BackupRootPath`、`Backup__PgDumpExecutablePath`、`Backup__PgRestoreExecutablePath`、`Backup__ProcessTimeoutSeconds`；worker 不挂载备份卷。
6. 健康检查：`postgres` 使用 `pg_isready`；`api` 探测 `/health/live`；`worker` 使用 `pgrep -f ImagingFlow.Gateway.WorkerHost.dll`；`migrate` 为一次性任务，预期状态 `Exited (0)`。
7. 干净环境演练可在空卷上执行 `docker compose down -v && docker compose up -d --build`，随后通过 `/api/v1/backup` 与 `/api/v1/restore` 验证 OPS-001。也可直接运行 `./scripts/dev/verify-docker.sh` 校验 Compose 启动链路与健康检查。

## 4. 升级（OPS-002）

升级脚本 `scripts/ops/upgrade.sh` 的安全顺序：

1. 校验配置并读取 `Api__ListenUrl`、`Database__ConnectionString`、`IMAGINGFLOW_ADMIN_API_KEY`；将监听地址中的 `0.0.0.0` 归一为 `127.0.0.1` 用于本地调用。
2. 未指定 `--skip-backup` 时调用 `scripts/ops/backup.sh` 创建升级前备份，并把响应写入 `/var/backups/imagingflow/upgrade/pre-upgrade-<UTC 时间>.json`（权限 `0600`）。
3. `systemctl stop` 停止 API 与 Worker，标记 `SERVICES_STOPPED`，由 `EXIT` trap 在失败时提示回滚。
4. 校验连接串后执行迁移：V1.0 自包含原生包默认检测 `IMAGINGFLOW_RELEASE_LINK`（默认 `/opt/imagingflow/current`）下的 `api/ImagingFlow.Gateway.ApiHost`，以 `GATEWAY_DB_CONNECTION` 调用 `--migrate`；否则回退 `dotnet ef database update --project <Persistence> --startup-project <ApiHost> --configuration Release --no-build`；可用 `IMAGINGFLOW_MIGRATIONS_CMD` 覆盖。
5. 启动 API 与 Worker，轮询 `/health/ready`（最多 60 次、间隔 2 秒）。失败时服务保持停止并提示执行回滚。
6. 推荐使用 `install.sh` 在停服窗口完成版本安装与 `current` 原子切换（保留旧 `releases/<旧版本>` 供回滚），再执行迁移与启动；手工部署时发布目录切换（`current` 链接）应在脚本执行前或停服窗口完成，确保旧程序集可用于回滚。

选项与环境变量：

| 变量 | 默认值 | 作用 |
|---|---|---|
| `IMAGINGFLOW_ENV_FILE` | `/etc/imagingflow/imagingflow.env` | 读取配置键 |
| `IMAGINGFLOW_API_SERVICE` / `IMAGINGFLOW_WORKER_SERVICE` | `imagingflow-api.service` / `imagingflow-worker.service` | systemd 单元名 |
| `IMAGINGFLOW_UPGRADE_BACKUP_DIR` | `/var/backups/imagingflow/upgrade` | 升级前备份响应记录目录 |
| `IMAGINGFLOW_MIGRATIONS_CMD` | — | 覆盖迁移命令 |
| `--skip-backup` | 关闭 | 跳过升级前备份（仅在已有备份时使用） |

## 5. 回滚

`scripts/ops/rollback.sh <backupPath> [--release-dir <上一个发布目录>]`：

1. 读取备份 `manifest.json` 的 `migrationVersion` 作为目标迁移版本；缺失则拒绝。
2. 停止 API 与 Worker。
3. 回退数据库迁移到目标版本：默认优先调用包内 `api/ImagingFlow.Gateway.ApiHost --migrate`/目标迁移命令；旧方式为 `dotnet ef database update "$TARGET_MIGRATION" --configuration Release --no-build`，可用 `IMAGINGFLOW_ROLLBACK_MIGRATIONS_CMD` 覆盖，脚本提供 `IMAGINGFLOW_DB_CONNECTION` 与 `IMAGINGFLOW_ROLLBACK_TARGET`。
4. 启动 API 并等待 `/health/ready`。
5. 调用 `scripts/ops/restore.sh <backupPath> --force` 强制恢复数据库备份（此时目标迁移版本等于备份版本，兼容检查通过）。
6. 如指定 `--release-dir`，先停 API、更新 `/opt/imagingflow/current` 链接（`IMAGINGFLOW_RELEASE_LINK` 可覆盖），再启动 API 与 Worker 并等待就绪；原生包可先执行 `install.sh --rollback <上一版本> --no-systemd`（仅切链）或由脚本完成切链。

> 回滚依赖旧版本程序集与可用的 `dotnet-ef`；若迁移回退或恢复失败，服务保持停止状态，需人工介入并保留日志与备份目录。`restore --force` 仅覆盖目标库，不删除或不匹配任何 Spool 文件，恢复响应中的 `missingFiles`/`extraFiles`/`checksumMismatches` 必须为运维人工核对项。

## 6. 备份与恢复运维脚本

| 脚本 | 用法 | 说明 |
|---|---|---|
| `scripts/ops/backup.sh` | `IMAGINGFLOW_ADMIN_API_KEY=<key> scripts/ops/backup.sh` | `POST /api/v1/backup`，输出 JSON 响应（含 `backupId`、`backupPath`） |
| `scripts/ops/restore.sh` | `restore.sh <backupPath> [--force]` | `POST /api/v1/restore`，输出恢复报告 JSON |
| `scripts/ops/upgrade.sh` | `upgrade.sh [--skip-backup]` | 升级前备份、停服、迁移、启动并等待就绪 |
| `scripts/ops/rollback.sh` | `rollback.sh <backupPath> [--release-dir <dir>]` | 迁移回退、强制恢复与发布切换 |

要求运行中的 API 与 `admin` 角色 API Key（`X-Api-Key`）。脚本仅在本机或受控运维跳板机执行；不要将 API Key 写入命令历史或日志。

## 7. 配置导入导出

- `GET /api/v1/config/export`（Admin）：返回脱敏配置快照 `GatewayConfigurationSnapshot`，仅包含允许导出的配置字段与环境变量存在性标记（`environmentVariables`），不包含密码、连接串凭据、密钥环、令牌或任何 secret。
- `POST /api/v1/config/import`（Admin）：请求体为配置快照 JSON；严格校验 Schema 版本、`Api:ListenUrl`、各配置节范围与枚举、环境变量存在性标记。校验失败返回 `400 CONFIG_INVALID` 且 `details` 为错误列表；成功返回 `{ valid: true, errors: [], snapshot }` 归一化快照。
- 导入仅执行校验与归一化，**不会**热更新运行中进程配置；应用变更需按新快照更新 env/appsettings 后重启服务。

## 8. 备份布局与排除项

备份目录 `<BackupRootPath>/<yyyymmddTHHmmssZ>-<shortguid>/` 包含：

| 文件 | 内容 |
|---|---|
| `database.dump` | `pg_dump --format=custom --no-owner --no-privileges --no-password --exclude-table-data=public.deident_mapping` |
| `config.json` | 脱敏配置快照（与配置导出同结构） |
| `manifest.json` | 清单：格式 `imagingflow.backup.v1`、清单/Schema 版本、`createdAt`、`applicationVersion`、`migrationVersion`、文件名、每个文件的 SHA-256 与字节数、排除项列表 |

排除项：`dataprotection_key_ring`（DataProtection 密钥环不在数据库备份内，也未随备份打包）、`deident_mapping_data`（`public.deident_mapping` 仅保留表结构，不导出数据）。`pg_dump`/`pg_restore` 连接凭据仅通过环境变量传递，不进入命令行参数或日志。

恢复前置检查顺序：路径存在 → 严格解析清单 → 校验清单结构与固定文件名/排除项 → 校验文件存在、大小与 SHA-256 → 检查目标库状态 → 非空且未 `force` 拒绝 → 目标迁移版本高于备份版本拒绝（即使 `force`）→ Spool `<DataRoot>/spool` 存在且可写 → 执行 `pg_restore --clean --if-exists --no-owner --no-privileges --exit-on-error --dbname <db> <dump>` → 对照 `DicomObjects` 索引与 `<DataRoot>/spool/objects` 文件生成 `missingFiles`/`extraFiles`/`checksumMismatches` 报告，不静默删除任何文件。

## 9. 管理 API HTTPS 与证书管理

### 9.1 默认监听与公网暴露风险

- 未设置 `Api__ListenUrl` 时，API Host 默认仅绑定本机回环 `http://127.0.0.1:5080/`，不会监听 `0.0.0.0` 或外部网卡。
- 启用 HTTPS 时显式配置 `Api__ListenUrl=https://<host>:<port>`；监听主机仅接受 `localhost`、`*`、`+` 或 IP 地址（其余主机名启动失败）。
- 公网暴露风险：配置 `https://0.0.0.0:<port>` 或 `https://+:<port>` 会把管理 API 暴露到所有网卡。必须同时通过主机防火墙/安全组限制来源、启用受信 CA 签发证书、使用强管理员口令与最小权限角色/API Key，并禁止暴露数据库端口。管理 API 不建议直接面向公网，推荐仅绑定回环并通过受控反向代理、VPN 或运维跳板接入。

### 9.2 配置项（`Security:Https`）

| 配置键（环境变量） | 默认值 | 说明 |
|---|---|---|
| `Api__ListenUrl` | `http://127.0.0.1:5080/` | Scheme 为 `https` 时启用 Kestrel HTTPS；为 `http` 时保持明文 HTTP |
| `Security__Https__CertificatePath` | 空 | 证书文件路径（支持单个 PEM 文件同时包含证书与私钥，或 PKCS#12/PFX）；HTTPS 监听必填，HTTP 监听时禁止配置 |
| `Security__Https__CertificatePassword` | 空 | PFX/PKCS#12 证书密码，仅通过环境变量或密钥管理注入，不写入日志或配置快照 |
| `Security__Https__RequireHttps` | `false` | 为 `true` 时，在 HTTPS 监听 IP 上额外绑定 HTTP 重定向端口，将明文请求 `307` 跳转到 HTTPS；要求 `Api__ListenUrl` 为 `https` |
| `Security__Https__HstsEnabled` | `true` | 为 HTTPS 响应及 HTTP 重定向响应添加 `Strict-Transport-Security: max-age=31536000`；HTTPS 未启用时不输出 |
| `Security__Https__HttpRedirectPort` | `5080`（仅 `RequireHttps=true` 生效） | HTTP 到 HTTPS 重定向监听端口，范围为 `1..65535`，不得与 `Api__ListenUrl` 的 HTTPS 端口相同 |

说明：

- Kestrel 同一端口不能同时提供 TLS 与明文 HTTP，因此 `RequireHttps` 使用独立 HTTP 重定向端口（默认 `5080`），需确保防火墙/端口规划允许该端口或被外部跳转规则替代。
- 重定向返回 `307 Temporary Redirect`，保留请求方法、路径与查询字符串；`Location` 使用原请求主机名与配置的 HTTPS 端口。
- `RequireHttps` 不配置独立端口且使用默认 `5080`；如 HTTPS 监听已占用 `5080`，启动会给出配置校验错误。
- 若由反向代理终止 TLS 并计划启用 `RequireHttps`，需由代理完成 HTTP 到 HTTPS 跳转，并始终通过 HTTPS 访问管理 API，避免代理以明文 HTTP 访问并触发重定向循环（Kestrel 默认不信任 `X-Forwarded-Proto`）。

### 9.3 证书准备、校验与轮换

1. 证书由受信 CA 签发（生产环境禁止使用自签名证书替代信任链），服务端证书需包含实际访问使用的 DNS/IP SAN，私钥与证书匹配。
2. PFX/PKCS#12 文件可设置密码；PEM 文件包含 `BEGIN CERTIFICATE` 块与私钥。推荐使用绝对路径，文件权限限制为服务运行用户只读（例如 `chown imagingflow:imagingflow`、`chmod 640`），禁止提交到版本库或放入备份/配置快照目录。
3. 启动时执行严格校验：文件缺失、密码错误/加载失败、缺少私钥、私钥不匹配、尚未生效、已过期、本地回环 TLS 握手失败等均会终止启动，错误格式为 `Invalid Security HTTPS configuration: certificate validation failed (<失败码>): <原因>`，并返回非零退出码；错误输出不包含证书密码。
4. 系统不提供“跳过证书校验”开关；不得通过修改代码或 TLS 代理绕过校验。
5. 证书轮换：先写入临时文件并校验权限，再原子替换目标文件（`mv`），随后重启 API 服务使新的 HTTPS 绑定生效；重启前建议备份旧证书与私钥访问权限。DICOM TLS 热轮换属于 `Security:Tls` 配置（见 M4B-T1），管理 API HTTPS 证书在进程启动时绑定。
6. 验证示例：
   - HTTPS 健康检查：`curl --cacert ca.crt --resolve localhost:<https-port>:127.0.0.1 https://localhost:<https-port>/health/live`
   - 协议与证书链：`openssl s_client -connect 127.0.0.1:<https-port> -servername localhost -CAfile ca.crt -verify_return_error -brief`
   - HTTP 跳转：`curl -sS -D - -o /dev/null http://127.0.0.1:<http-port>/api/v1/nodes?probe=1`，应返回 `307 Temporary Redirect`、`Location: https://<host>:<https-port>/...` 与 `Strict-Transport-Security: max-age=31536000`（HSTS 启用时）
7. 安全策略与威胁边界见 [security.md](security.md)；M4B-T2 实现与验证证据见 [m4b-t2-https.md](verification/m4b-t2-https.md)。

## 10. 离线 License 部署与激活（M4B-T3）

### 10.1 配置项（`Licensing`）

| 配置键（环境变量） | 默认值 | 说明 |
|---|---|---|
| `Licensing:LicenseFilePath`（`Licensing__LicenseFilePath`） | 空 | License JSON 文件绝对路径；空白、文件不存在或目录状态为 `Missing`（核心能力照常，商业功能关闭） |
| `Licensing:PublicKey`（`Licensing__PublicKey`） | 空（使用内置发布公钥） | 可选 Base64 32 字节 Ed25519 公钥覆盖，仅用于受控部署或自动化测试；配置格式非法时启动失败，密码学非法时 License 判定无效 |
| `Licensing:GracePeriodDays`（`Licensing__GracePeriodDays`） | `30` | 默认宽限期天数，范围 `0..365`；License 载荷 `grace_period_days` 优先 |

说明：

- ApiHost 与 WorkerHost 均绑定并校验 `Licensing` 配置；启动校验失败输出 `Invalid Licensing configuration: ...` 可读错误，不输出 License 内容或秘密。
- Docker Compose 部署需在 `api` 与 `worker` 服务中显式映射 `Licensing__LicenseFilePath` 与只读卷挂载 License 文件，并保持 `Licensing__GracePeriodDays` 一致（如设置）。

### 10.2 文件权限与离线激活

1. 由离线签发端生成 Ed25519 密钥对并妥善保管私钥（HSM/离线机）；仓库仅内置公钥。公钥轮换需通过发布版本更新内置公钥，受控覆盖仅作临时手段。
2. 签发端按 [licensing.md](licensing.md) 第 2 节生成 `{ "payload": {...}, "signature": "..." }` 文件；**签名针对 `payload` 原始 JSON 字节**，请勿重新格式化文件后部署。
3. 将文件复制到目标主机受控目录（如 `/etc/imagingflow-gateway/license.json`），属主为服务用户并限制为只读（例如 `chown root:imagingflow`、`chmod 440`，或服务用户专属 `0400`）。不要放入 `/var/lib/imagingflow` 数据根、备份目录、配置导出目录或版本库。
4. 配置 `Licensing__LicenseFilePath` 后重启服务首次加载；后续续期/换证先写同目录临时文件并设置权限，再原子 `mv` 覆盖目标文件，无需重启即可在下一次查询/告警评估时重载并按当前时钟重算到期状态。
5. 验证：
   - 登录后 `GET /api/v1/license` 应返回 `status`（`valid`/`expired`/`invalid`/`missing`）、`inGracePeriod`、时间字段、商业功能 `accessMode` 与 `reasonCode`，不包含客户/编号/payload/签名。
   - 过期或无效时检查 `/api/v1/alerts` 中 `license_expired`（宽限期 `warning`、超期 `critical`）或 `license_invalid`（`critical`）以及 `ALERT_TRIGGERED` 审计（`alert:license_expired`/`alert:license_invalid`）。
   - 核心能力（接收/存储、容量保护、C-ECHO/C-STORE、保留 dry-run 等）在 License 失效时保持既有行为；不要通过修改代码或伪造配置绕过验签。
6. 到期处理：宽限期内商业功能只读，应尽快离线续期替换；宽限期结束后商业功能全部关闭并持续告警；核心安全能力不受影响。详见 [licensing.md](licensing.md)、[security.md](security.md) 与 [m4b-t3-license.md](verification/m4b-t3-license.md)。

## 11. V1.0 发布包、安装升级与 M8-T3 演练

### 11.1 生成 V1.0 发布包（自包含原生包）

```bash
bash scripts/ops/package-native-release.sh --version 1.0.0
```

- 产出（默认 `artifacts/release/`）：
  - `imagingflow-gateway-1.0.0-linux-x64.tar.gz`
  - `imagingflow-gateway-1.0.0-linux-x64.tar.gz.sha256`
  - `sbom-1.0.0.json`（CycloneDX 1.5，与依赖许可证清单一致）
  - 证据：`artifacts/verification/m8-t2-native-package.json`、`artifacts/verification/m8-sbom-check.json`。
- 包内容：`api/ImagingFlow.Gateway.ApiHost` 与 `worker/ImagingFlow.Gateway.WorkerHost` 自包含可执行文件（含 .NET 10 运行时，无需目标机安装 dotnet）、`deployment/systemd/`、`install.sh`、`scripts/ops/`、关键文档、`docker-compose.yml`、`.env.example`、`sbom-<版本>.json`、`manifest.json`（格式 `imagingflow.release-package.v1`，逐条目大小与 SHA-256，`selfContained=true`）。
- 确定性构建：`dotnet publish` 启用 `Deterministic=true`、`ContinuousIntegrationBuild=true`、`DebugType=None`、`DebugSymbols=false`，tar 固定文件排序/mtime/属主并使用 `gzip -n -9`；同源二次打包 SHA-256 一致（验证见 [m8-t2-security.md](verification/m8-t2-security.md) §4）。
- Docker 镜像由 `bash scripts/ops/build-release-images.sh --version 1.0.0` 构建（非 root、版本标签、健康检查），与原生包并行作为 V1.0 交付物；Compose 部署仍从仓库构建镜像（`docker compose up -d --build` 或 `scripts/dev/verify-docker.sh`），离线主机可 `docker save` 分发。

**校验与解包：**

```bash
cd artifacts/release
sha256sum -c imagingflow-gateway-1.0.0-linux-x64.tar.gz.sha256
tar -tzf imagingflow-gateway-1.0.0-linux-x64.tar.gz | head -30
tar -xzf imagingflow-gateway-1.0.0-linux-x64.tar.gz -C /tmp/ifgw-release
python3 - <<'PY'
import hashlib, json, os
root = "/tmp/ifgw-release"
manifest = json.load(open(os.path.join(root, "manifest.json"), encoding="utf-8"))
for entry in manifest["entries"]:
    path = os.path.join(root, entry["path"])
    assert os.path.getsize(path) == entry["sizeBytes"], entry["path"]
    assert hashlib.sha256(open(path, "rb").read()).hexdigest() == entry["sha256"], entry["path"]
print("manifest ok:", manifest["version"], manifest["selfContained"], len(manifest["entries"]), "entries")
PY
```

### 11.2 安装与升级（`install.sh`，默认自动检测到继续使用既有服务配置）

- 选项：`--prefix`（默认 `/opt/imagingflow`）、`--config-dir`（`/etc/imagingflow`）、`--data-dir`（`/var/lib/imagingflow`）、`--backup-dir`（`/var/backups/imagingflow`）、`--user`（`imagingflow`）、`--no-systemd`、`--skip-user`、`--skip-start`、`--rollback <版本>`。
- 首次安装（runs systemd 时自动创建 `imagingflow` 用户/目录、安装单元、启用并重启服务，轮询 `/health/ready`）：
  ```bash
  sudo bash /tmp/ifgw-release/install.sh
  # 若尚未配置 env，编辑 /etc/imagingflow/imagingflow.env（0600）后：
  sudo systemctl restart imagingflow-api.service imagingflow-worker.service
  ```
- 升级（保留旧 `releases/<旧版本>` 与既有 env 文件；先备份，再停服/安装/迁移/启动）：
  ```bash
  IMAGINGFLOW_ADMIN_API_KEY=<admin-key> sudo -E bash scripts/ops/upgrade.sh
  ```
- 回滚切链：`sudo bash /tmp/ifgw-rc1/install.sh --rollback <旧版本> --no-systemd`（仅切 `current`），再按 [operations.md](operations.md) §8 / `rollback.sh` 处理迁移与备份恢复；完整步骤与边界见 [migration-guide.md](migration-guide.md)。
- systemd 单元要点：`ExecStart` 直接指向 `/opt/imagingflow/current/api/ImagingFlow.Gateway.ApiHost` 与 `/opt/imagingflow/current/worker/ImagingFlow.Gateway.WorkerHost`；`ProtectSystem=strict` 下 `ReadWritePaths` 仅保留数据/备份目录，安装脚本按目标目录替换单元路径。

### 11.3 M8-T3 干净环境演练与容量规划验证

```bash
# 受限主机无 root/systemd 权限：临时前缀 staged 安装 + Docker PostgreSQL + DCMTK
bash scripts/test/m8-release-rehearsal.sh
# 保留临时目录排障（默认成功后自动清理）
bash scripts/test/m8-release-rehearsal.sh --keep-work
```

- 结果证据：`artifacts/verification/m8-t3-rehearsal.json`；详细步骤与结论见 [m8-t3-release-rehearsal.md](verification/m8-t3-release-rehearsal.md)。
- 演练内容：干净安装 `1.0.0-rc.1` → 节点/C-ECHO/路由/合成 CT 端到端（C-STORE Success、对象入库、任务 `Delivered`、接收端落盘）→ 备份 → 升级 `1.0.0`（保留配置、迁移 9 项不变、旧对象可查、新对象照常投递）→ 回滚 `rc.1` 并强制恢复升级前备份（`extraFiles` 如实报出升级后新增 Spool 文件）→ 全新数据库/数据目录空环境强制恢复并验证对象索引与 Spool 一致（非 `force` 返回 `409 RESTORE_TARGET_NOT_EMPTY`）→ 容量阈值、dry-run 不删除与非法阈值拒绝校验。
- 容量规划口径与默认值见 [storage-capacity-planning.md](storage-capacity-planning.md)。
- M7 部署体验验证（Compose 干净卷与 systemd 静态校验）仍可执行：
  ```bash
  DOTNET_SDK_IMAGE=mcr.m.daocloud.io/dotnet/sdk:10.0 DOTNET_ASPNET_IMAGE=mcr.m.daocloud.io/dotnet/aspnet:10.0 \
    bash scripts/test/m7-deployment.sh
  bash scripts/test/m7-deployment.sh --skip-docker
  ```
  记录见 `artifacts/verification/m7-t3-deployment-results.json` 与 [verification/m7-t3-deployment.md](verification/m7-t3-deployment.md)。
- **平台边界：** Linux x64 容器与原生自包含包已验证；Windows 原生主机未实测，优先 Docker Desktop/WSL2，按 [known-issues.md](known-issues.md) `M7-OBS-003` 跟踪；客户现场 systemd 主机升级与 24h/72h 长稳按 [known-issues.md](known-issues.md) 至 V1.1 现场记录。

