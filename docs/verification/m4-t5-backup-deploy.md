# M4-T5 配置导入导出、备份恢复与 systemd 部署验证记录

- **里程碑：** M4（管理运维与可观测性）
- **任务：** M4-T5 配置导入导出、备份恢复与 systemd 部署
- **状态：** 已完成
- **开始日期：** 2026-12-23
- **依据：** [技术方案](../ImagingFlowGatway技术方案.md)（7.1、8.1、9.2、10 M4）、[M4 里程碑开发任务计划](../M4里程碑开发任务计划.md)（4.5、6）

## 1. 子任务分解与进度

| 子任务 | 内容 | 状态 |
|---|---|---|
| T5-1 | 配置导入导出契约、脱敏快照、导入校验与单元测试 | 已完成（`Backup` 模块、`BackupOptions` 校验、`ConfigExportService`/`ConfigImportService`、单元测试通过） |
| T5-2 | 备份/恢复服务、清单与 SHA-256、恢复前置检查与单元测试 | 已完成（`BackupProcessRunner`、`BackupManifest`/`BackupFileHasher`、`BackupService`、`RestoreService`、`BackupDatabaseProbe`、`BackupOperationContracts`；单元测试覆盖清单/哈希/脱敏/清理、超时、前置检查顺序、非空拒绝、force、迁移兼容、Spool 缺失、篡改与一致性报告） |
| T5-3 | 备份/恢复/配置 API 端点、权限与错误码/契约测试 | 已完成（`Program.cs` 映射 `POST /api/v1/backup`、`POST /api/v1/restore`、`GET /api/v1/config/export`、`POST /api/v1/config/import`，均 `Admin` 策略；`BackupApiModels` 与错误映射；`ApiHost` 编译通过） |
| T5-4 | systemd 单元、`scripts/ops` 运维脚本、Docker/Compose 部署调整 | 已完成（`deployment/systemd/imagingflow-api.service`、`imagingflow-worker.service`；`scripts/ops/{backup,restore,upgrade,rollback}.sh`；Dockerfile 安装 `postgresql-client` 与备份目录；Compose 挂载 `backup-data` 与 Backup 环境变量；`.env.example`；`bash -n` 与 `docker compose config --quiet` 通过） |
| T5-5 | 文档同步：`docs/deployment.md`、`docs/operations.md`、`docs/troubleshooting.md`、错误码与变更记录 | 已完成（新增 `docs/deployment.md`、`docs/troubleshooting.md`；更新 `docs/operations.md` 第 8 节、`docs/logging-and-error-codes.md` 1.4/2.3.7/4、`docs/api-changelog.md` 0.6.0-dev） |
| T5-6 | 集成测试与干净环境演练（OPS-001、OPS-002、Compose 空卷） | 已完成（`BackupApiIntegrationTests` 2/2、`ApiContractIntegrationTests` 2/2、`GatewayMigrationTests` 7/7；真实 `pg_dump`/`pg_restore` 备份恢复闭环、Admin 权限、错误码、一致性报告均通过；Compose 新增一次性 `migrate` 服务解决空卷未迁移问题，`verify-docker.sh` 空卷演练通过） |
| T5-7 | 质量门禁与验证证据：Release 零警告、格式、全量测试、覆盖率、结构化 JSON | 已完成（Release 0 警告、`dotnet format` 通过；单测 1670/1670、集成 83/83、`m3-e2e` 26/26；覆盖率门禁仅剩历史缺口且未扩大，新增 `Backup` 包 84.6% 行覆盖通过；`artifacts/verification/m4-t5-backup-deploy.json` 已生成并校验） |
| T5-8 | 台账同步、`git diff` 审核与中文提交（不打 tag、不 force push） | 已完成（同步 M4 计划 §6 与工作台账 1.1/4.5/6；`git diff` 审核通过；已中文提交，未打 tag、未 force push） |

## 2. T5-6 集成测试与干净环境演练

### 2.1 集成测试

- `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-restore --filter "FullyQualifiedName~BackupApiIntegrationTests"`：2/2 通过。
  - `BackupRestoreAndConfigEndpoints_EnforceAdminPolicyAndValidateConfigImport`：匿名 401、readonly 403、admin 导出成功且不含真实秘密值；导出 JSON 原样导入 200 `valid`；非法 `schemaVersion` 导入 400 `CONFIG_INVALID`；restore 缺少路径 400 `VALIDATION_FAILED`；不存在路径 404 `RESTORE_BACKUP_NOT_FOUND`。
  - `RealBackupAndRestore_RestoresDatabaseAndReportsSpoolConsistency`：真实调用容器内 `pg_dump`/`pg_restore`（16.16），校验 `database.dump` custom 格式、`manifest.json` 文件哈希与 `applicationVersion`/`migrationVersion`、`deident_mapping` 表数据排除；目标库非空且未 `force` 返回 409 `RESTORE_TARGET_NOT_EMPTY`；`force` 恢复 200 且 `missingFiles`/`extraFiles`/`checksumMismatches` 均为空，`DicomObject` 记录恢复；新增孤儿 Spool 文件后再次恢复在 `extraFiles` 中报告该相对路径且文件未被删除；篡改 dump 返回 400 `RESTORE_INTEGRITY_FAILED`；修改 manifest 的 `migrationVersion` 低于目标库返回 409 `RESTORE_MIGRATION_INCOMPATIBLE`。
- `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-restore --filter "FullyQualifiedName~ApiContractIntegrationTests"`：2/2 通过，OpenAPI 路径契约包含 `/api/v1/backup`、`/api/v1/restore`、`/api/v1/config/export`、`/api/v1/config/import`。
- `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-restore --filter "FullyQualifiedName~GatewayMigrationTests"`：7/7 通过，覆盖空库迁移、幂等重放、模型快照一致、初始迁移无破坏性操作、预留表为空、升级重放保留既有数据与枚举/UUID 数组往返（OPS-002 迁移路径）。

### 2.2 Compose 空卷演练（OPS-001 部署链路）

- 干净卷状态执行 `docker compose down -v --remove-orphans` 后运行 `./scripts/dev/verify-docker.sh` 通过。
- 镜像构建：`imagingflow-gateway-migrate`、`imagingflow-gateway-api`、`imagingflow-gateway-worker` 均构建成功；API 镜像内含 `pg_dump`/`pg_restore` 16.16。
- 空卷启动：`migrate` 一次性服务执行 `dotnet ImagingFlow.Gateway.ApiHost.dll --migrate` 并以 `Exited (0)` 完成迁移；`api`、`worker` 通过 `depends_on` 的 `service_completed_successfully` 条件等待迁移后启动。
- 健康验证：PostgreSQL、API、Worker 均 `healthy`；`/health/live` 返回 `{"status":"ok",...}`；`/health/ready` 返回 `{"status":"ready",...,"checks":{"database":"healthy","spool":"healthy","dicom_listener":"healthy"}}`。
- 结论：修复了此前空卷未迁移直接启动 worker 导致 `relation "storage_object" does not exist` 退出的问题；`--migrate` 仅绑定 `Database__ConnectionString`，不启动监听与后台服务，`docs/deployment.md` 已同步说明。

## 3. T5-7 质量门禁与验证证据

### 3.1 构建与格式

- `dotnet build ImagingFlowGateway.sln -c Release --nologo`：成功，`0 Warning(s)`、`0 Error(s)`。
- `dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore`：通过（已修正 `BackupService`/`RestoreService` 中 `[LoggerMessage]` 声明缩进与多余空行）。

### 3.2 测试结果

- 单元测试：`dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release --no-build`，1670/1670 通过（较 M4-T4 新增 60 项）。
  - 新增 `tests/UnitTests/Backup/BackupProcessRunnerTests.cs`（进程输出/环境变量覆盖、超时、取消、启动失败）。
  - 新增 `tests/UnitTests/Persistence/BackupDatabaseProbeTests.cs`（SQLite in-memory 覆盖空库、迁移版本排序、表非空探针与对象索引；`BackupDatabaseProbe` 查询改为 `CASE WHEN EXISTS ... THEN 1 ELSE 0 END` 并移除硬编码 `public` schema，PostgreSQL 与测试提供程序均可执行）。
  - `GatewayHostConfigurationTests` 增补 `BindStorageOptions`/`BindBackupOptions` 默认值、绑定、校验与空配置异常，`Infrastructure` 包覆盖提升至 100%。
  - 稳定化既有偶发断言：`DicomStructuredLoggingTests` 仅匹配 `C-STORE rejected` 日志，避免 fo-dicom 垃圾回收告警干扰；`DicomProtocolAcceptanceTests` 的 `Dicom002` 在摄取回调内复制并校验临时文件，消除响应后临时文件回收竞态。
- 集成测试：`dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-build`，83/83 通过；证据 `artifacts/verification/integration-tests.trx`（含 `BackupApiIntegrationTests` 2/2、`ApiContractIntegrationTests` 2/2）。
- `m3-e2e` 回归：按 `scripts/test/m3-e2e.sh` 等价的 `dotnet test` 过滤条件执行，26/26 通过；证据 `artifacts/verification/m3-e2e.trx`。
- 最终 Compose 空卷回归：SQL 调整后重新执行 `./scripts/dev/verify-docker.sh` 通过（镜像重建，`migrate` 退出 0，API/Worker healthy，`/health/live` 与 `/health/ready` 正常）。

### 3.3 覆盖率门禁

采集命令：`dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release --no-build --nologo -v q --collect:"XPlat Code Coverage" --results-directory artifacts/coverage --logger "trx;LogFileName=unit-tests.trx"`。

门禁命令：`COVERAGE_REPORT_DIR=artifacts/coverage bash scripts/ci/check-coverage.sh`，退出码 1，仅剩 3 个历史缺口包（与 M4-T4 相同）。

| 项 | 结果 | 说明 |
|---|---|---|
| 总体 | 行 8807/9670（91.1%）、分支 2926/3364（87.0%） | 通过 |
| `Backup` | 行 582/688（84.6%）、分支 175/236（74.2%） | 新模块行覆盖通过（单测新增 `BackupProcessRunner` 等覆盖） |
| `Infrastructure` | 行 98/98（100.0%）、分支 34/34（100.0%） | 通过（新增 Backup/Storage 配置绑定测试） |
| `Persistence` | 行 2075/2440（85.0%）、分支 515/619（83.2%） | 历史缺口；未覆盖行 365、未覆盖分支 104，与 M4-T4 基线一致（新增 `BackupDatabaseProbe` 已全部覆盖，未扩大缺口） |
| `Lifecycle` | 行 104/104、分支 26/32（81.3%） | 历史缺口，与基线一致 |
| `Storage` | 行 716/806（88.8%）、分支 227/294（77.2%） | 历史缺口，未修改该模块 |

- 其余包（`Api`、`Auth`、`Core`、`Dicom`、`Delivery`、`Jobs`、`Nodes`、`Observability`、`Routing` 等）均通过。
- 测试依赖仅新增 `Microsoft.EntityFrameworkCore.Sqlite`（UnitTests 使用内存 SQLite 驱动 `BackupDatabaseProbe`，不进入生产包）。覆盖率原始证据：`artifacts/coverage/coverage-summary.json`、`artifacts/coverage/unit-tests.trx`。
- 结构化证据：`artifacts/verification/m4-t5-backup-deploy.json` 已生成并通过 `python3 -m json.tool` 校验（`artifacts/` 被 `.gitignore` 忽略，仅作本地验证证据）。

### 3.4 验收映射

| 验收项 | 证据 | 结果 |
|---|---|---|
| 备份、恢复、配置导入导出 API 与 Admin 权限 | `BackupApiIntegrationTests`、`ApiContractIntegrationTests` | 通过 |
| 备份清单/哈希/排除项与脱敏 | `BackupServiceTests`、`BackupConfigurationTests`、`BackupApiIntegrationTests` | 通过 |
| 恢复前置检查、非空保护、迁移兼容、Spool 一致性报告 | `RestoreServiceTests`、`BackupApiIntegrationTests` | 通过 |
| 数据库探针与迁移版本识别（PostgreSQL + SQLite 单测） | `BackupDatabaseProbeTests`、`BackupApiIntegrationTests` | 通过 |
| systemd 加固与运维脚本 | `deployment/systemd/*.service`、`scripts/ops/*.sh`、`bash -n`、`docker compose config --quiet` | 通过 |
| Compose 干净空卷迁移与健康检查 | `verify-docker.sh`、`docker-compose.yml` | 通过 |
| 升级/回滚说明可执行（OPS-002） | `GatewayMigrationTests` 7/7、`docs/deployment.md`、`scripts/ops/{upgrade,rollback}.sh` | 通过 |
| 文档同步与错误码记录 | `docs/deployment.md`、`docs/troubleshooting.md`、`docs/operations.md`、`docs/logging-and-error-codes.md`、`docs/api-changelog.md` | 通过 |
| 质量门禁零警告/格式/回归/覆盖率不扩大历史缺口 | Release 构建、`dotnet format`、1670/83/26 测试、覆盖率报告 | 通过 |
