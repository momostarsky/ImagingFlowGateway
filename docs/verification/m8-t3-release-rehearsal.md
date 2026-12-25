# M8-T3 干净环境发布演练与容量规划验证记录

- **日期：** 2026-12-25
- **演练入口：** `bash scripts/test/m8-release-rehearsal.sh`（编排脚本 `scripts/test/m8_release_rehearsal.py`）
- **证据文件：** `artifacts/verification/m8-t3-rehearsal.json`（`passed=true`）
- **版本路径：** `1.0.0-rc.1` → 升级 `1.0.0` → 回滚 `1.0.0-rc.1`；目标空环境恢复 `1.0.0`
- **执行环境：** Linux x86_64 临时前缀（staged prefix），PostgreSQL `postgres:16-alpine`（Docker，独立容器与两个空数据库 `ifgw_rehearsal`/`ifgw_restore`），DCMTK 3.6.6 `storescu`/`storescp`/`dump2dcm`，全部为合成对象与合成配置；不包含真实患者数据。
- **模式与边界：** 当前执行主机无 root/systemd 权限，使用发布包自带 `install.sh --no-systemd --skip-user --skip-start` 安装到临时前缀并直启包内自包含 apphost；升级/回滚严格按运维脚本相同顺序执行（停服 → 解包/校验 → 归档旧版本 → 切换 `current` → 迁移 → 启动 → `/health/ready` 与对象验证）。systemd 单元静态校验、Docker Compose 干净卷验证见 [m7-t3-deployment.md](m7-t3-deployment.md) 与既有自动化；全量 systemd 主机升级脚本未在本机越权执行，现场按 [deployment.md](../deployment.md) 执行并归档。

## 1. 干净安装（rc.1 基线）

| 步骤 | 结果 |
|---|---|
| 包校验 | rc.1 包 SHA-256 `e255724705ec59c62b8a88874879654469100dc8bf56b691f4c4669a3448ddbd`，`sha256sum -c` 通过；1.0.0 包 SHA-256 与 [m8-t2-security.md](m8-t2-security.md) 一致 |
| 安装 | `install.sh` 输出：rc.1 安装到 `<prefix>/releases/1.0.0-rc.1`，`current` 软链指向 `1.0.0-rc.1`；生成配置模板权限 `0600`；未覆盖既有配置（首次安装） |
| 配置 | 写入数据库连接、数据/备份目录、监听地址、DICOM 监听、Bootstrap 管理员、存储阈值与清理默认关闭配置；不启用任何测试跳过开关 |
| 迁移 | 包内 `api/ImagingFlow.Gateway.ApiHost --migrate` 返回 0；`__EFMigrationsHistory` 9 条，末项 `20261225053759_M6ResearchSchema` |
| 启动与健康 | 启动 API 与 Worker 自包含 apphost；API 初次读取为 `degraded`（`dicom_listener` 心跳未写入），Worker 监听后 `/health/ready` 为 `200`、`status=ready`，`database/spool/dicom_listener` 全部 `healthy` |
| 节点/路由 | 通过 API 创建节点 `M8 Rehearsal Sink`（AE `SINK`、`role=Remote`、`127.0.0.1:<storescp 端口>`），C-ECHO 成功（HTTP 200、`success=true`、`statusCode=0`）；创建优先级 10、条件 `sourceAeTitle=M8SCU` 的路由 |
| 合成对象端到端 | `storescu -aet M8SCU -aec IMAGINGFLOW` 发送合成 CT 对象（SOP `1.3.6.1.4.1.55555.8.1.1`），收到 `Store Response (Success)`；对象入库并可查询（`routingStatus=Routed`），投递任务状态 `Delivered`，接收端 `storescp` 落盘 1 个文件；对象校验和 `1605DC34…E9DE` |

## 2. 升级（1.0.0-rc.1 → 1.0.0）

| 步骤 | 结果 |
|---|---|
| 升级前备份 | `scripts/ops/backup.sh` 返回 `backupId=20261225T113322Z-d25937c3`；`manifest.json` 中 `database.dump`/`config.json` 大小与 SHA-256 校验均通过；`applicationVersion=1.0.0-rc.1+96e35344f582`、`migrationVersion=20261225053759_M6ResearchSchema`、`excludedItems` 含 `dataprotection_key_ring`、`deident_mapping_data`、`research_mapping_key` |
| 停服/部署 | 停止 Worker 与 API；安装 1.0.0 包到同前缀新版本目录并切换 `current`；日志显示“保留既有配置”，配置文件哈希升级前后一致（`configPreserved=true`） |
| 迁移 | 迁移前 9 条 / 末项 `20261225053759_M6ResearchSchema`，升级后完全相同（V1.0 无新增迁移，兼容升级） |
| 启动与健康 | 1.0.0 API + Worker 启动后 `/health/ready` 为 `ready`，三项检查均 `healthy` |
| 数据与投递验证 | 升级前对象仍可按 ID 查询且校验和一致；发送第二个合成对象（SOP `1.3.6.1.4.1.55555.8.2.1`），`Store Response (Success)`、任务 `Delivered`、接收端落盘累计 2 个文件 |

## 3. 回滚（1.0.0 → 1.0.0-rc.1 并恢复升级前备份）

| 步骤 | 结果 |
|---|---|
| 发布回退 | 停服后执行解包 rc.1 目录的 `install.sh --rollback 1.0.0-rc.1 --no-systemd --skip-user --skip-start`，`current` 指向 `releases/1.0.0-rc.1` |
| 迁移边界 | `--migrate` 返回 0；迁移历史仍为 9 条 / `20261225053759_M6ResearchSchema`（与备份 `migrationVersion` 相等，无降级冲突） |
| 备份恢复 | 使用 `restore.sh <backupPath> --force` 恢复升级前备份；`backupMigrationVersion` 与 `targetMigrationBefore` 均为 `20261225053759_M6ResearchSchema`；`missingFiles=[]`、`checksumMismatches=[]`；`extraFiles` 仅包含升级后新增对象对应的 Spool 文件 `spool/objects/52/df/52dfcba3-22f3-4e99-ab50-0ff5eb79da20.dcm`，与演练前预期完全一致 |
| 回滚后验证 | rc.1 API + Worker 启动后 `/health/ready` 为 `ready` 三项 `healthy`；对象索引仅剩升级前 1 条记录，升级后新增对象已按备份移除；`extraFiles` 未被系统静默删除，符合“人工核对项”语义 |

> 结论：数据库向前兼容且 V1.0 无新迁移时，回滚可通过“切换旧发布 + 按需恢复备份”完成；Spool 中晚于备份的文件会被一致性报告如实列出而不会自动删除，运维按报告人工核对或清理。

## 4. OPS-001 空环境恢复

| 步骤 | 结果 |
|---|---|
| 环境准备 | 新建独立空数据库 `ifgw_restore`、新前缀/配置/数据/备份目录；安装 1.0.0 包并执行迁移，目标迁移历史 9 条 / `20261225053759_M6ResearchSchema` |
| 启动与引导 | 启动 API 与 Worker，`/health/ready` 为 `ready`；首次登录并创建管理员 API Token（仅用于恢复调用，不写入证据） |
| 非空拦截 | 目标环境已引导管理员与令牌，不带 `force` 调用 `POST /api/v1/restore` 返回 HTTP `409`，错误码 `RESTORE_TARGET_NOT_EMPTY` |
| 准备 Spool 副本 | 停止目标进程，将备份时点的 Spool 快照复制到 `<DataRoot>/spool`（对象文件 1 个）；仅启动 API 等待可服务（`/health/ready` 返回 `degraded` 属预期，Worker 未启动但 `database/spool` 健康） |
| 强制恢复 | 使用 `restore.sh <backupPath> --force` 恢复成功；返回 `missingFiles=[]`、`extraFiles=[]`、`checksumMismatches=[]` |
| 恢复后一致性 | 对象列表仅 1 条且 ID/校验和与源对象一致（`f34dbc14-…`，`1605DC34…E9DE`）；目标 Spool 文件集合与备份时点快照完全一致（1 个文件） |

> 空环境恢复结论：数据库、索引与 Spool 达到一致状态；备份不包含密钥环与映射/映射密钥文件（`excludedItems` 明确声明），部署恢复时须按备份排除项单独恢复受控密钥材料或重新初始化，并保留日志与备份目录。

## 5. 容量规划验证

- 证据字段 `capacity`：
  - API `/api/v1/storage/status`：阈值 `warningFreePercent=20`、`criticalFreePercent=10`、`emergencyReserveBytes=268435456`（256 MiB）、`initialReservationBytes=16777216`、`reservationIncrementBytes=16777216`、`receiveGuardChunkBytes=4194304`、`minimumFreeSpaceBytes=0`；状态 `Normal`、`receptionAllowed=true`；卷容量 `1006450962432` 字节、剩余 `789218062336` 字节（`78.42%`）。
  - API `/api/v1/storage/policies`：`retentionDays=90`、`cleanupEnabled=false`、`allowCleanupWithoutArchive=false`。
  - `POST /api/v1/cleanup/dry-run`：`mode=DryRun`、`status=Completed`、`candidateCount=0`、`deletedCount=0`（只评估不删除）。
  - 规划模型示例（与 [storage-capacity-planning.md](../storage-capacity-planning.md) 公式一致）：150 检查/日 × 10 MiB × 1.1 并发在途 = 1.61 GiB/日；90 天 × 1.3 增长 + 1 GiB 应急预留 = **189.53 GiB** 规划容量；256 MiB 默认应急预留低于规划容量，各类预留/分块均小于应急预留，检查全部通过。
  - 负向校验：以 `Storage__WarningFreePercent=10`、`Storage__CriticalFreePercent=20` 启动 ApiHost，进程以非零退出（`exitCode=-6`）并输出 `Invalid Storage configuration: Storage:WarningFreePercent must be greater than CriticalFreePercent.`，确认非法阈值无法启动服务。
- RAID 与文件系统建议：沿用 [storage-capacity-planning.md](../storage-capacity-planning.md) §2（独立 Spool 卷、RAID10 或 RAID6 带热备、XFS/ext4 `noatime`、保留 5%–10% 给系统与元数据、预警/严重阈值用于扩容与归档）。

## 6. 发布准入对照（技术方案第 15 节）

| 准入项 | 状态 | 证据/映射 |
|---|---|---|
| 缺陷清单闭环（P0/P1 清零，P2 书面延期） | 通过 | [m8-t1-contract-freeze.md](m8-t1-contract-freeze.md)、[known-issues.md](../known-issues.md) |
| 契约冻结与自动比对 | 通过 | [m8-t1-contract-freeze.md](m8-t1-contract-freeze.md)、`artifacts/verification/m8-contracts-check.json` |
| 最终安全审查、漏洞/许可证 | 通过 | [m8-t2-security.md](m8-t2-security.md)、`artifacts/security/`、`artifacts/verification/m8-sbom-check.json` |
| 脱敏证据与合规措辞 | 通过 | `artifacts/verification/m8-deidentification-evidence.json`、`bash scripts/test/m8-compliance.sh`、`artifacts/verification/m8-t2-compliance-summary.json` |
| Docker 镜像与原生包可复现 | 通过 | [m8-t2-security.md](m8-t2-security.md) §4、`artifacts/verification/m8-t2-reproducibility.json` |
| 干净安装/升级/回滚/备份恢复演练 | 通过（本地受限主机 staged 模式） | 本文 §1–§4、`artifacts/verification/m8-t3-rehearsal.json` |
| 容量规划验证 | 通过 | 本文 §5、[storage-capacity-planning.md](../storage-capacity-planning.md) |
| 发布说明/迁移指南/部署运维文档 | 通过 | [release-notes-1.0.md](../release-notes-1.0.md)、[migration-guide.md](../migration-guide.md)、[deployment.md](../deployment.md)、[operations.md](../operations.md)、[troubleshooting.md](../troubleshooting.md) |
| V1.1 规划基线 | 通过 | [v1.1-planning-baseline.md](../v1.1-planning-baseline.md) |

### 6.1 未在本机覆盖的验证项

- root/systemd 主机上的 `upgrade.sh`、`rollback.sh` 端到端且服务托管实际运行（本记录按同顺序验证发布包与迁移/恢复，静态单元检查与 Compose 验证见既有记录）。
- 客户现场设备/PACS 实测、24h/72h 连续长稳、真实断电/宿主机重启、Windows 原生主机；按 [known-issues.md](../known-issues.md) `M7-OBS-001`~`005` 列入 V1.1 与现场验证计划，不在本地合成环境伪造结果。

## 7. 最终质量门禁归档（2026-12-25）

| 门禁 | 命令/证据 | 结果 |
|---|---|---|
| Release 构建 | `dotnet build ImagingFlowGateway.sln --configuration Release --no-restore --warnaserror` | 0 警告 / 0 错误 |
| 格式检查 | `dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore` | 通过 |
| 单元测试 | `dotnet test tests/UnitTests/... --collect:"XPlat Code Coverage"`，`artifacts/coverage/unit-tests.trx` | 2076/2076 通过 |
| 集成测试 | `dotnet test tests/IntegrationTests/...`，`artifacts/test-results/integration-tests.trx` | 105/105 通过（含 OpenAPI 契约快照比对；快照比对前将 `servers[].url` 的 loopback 动态端口规范化为 `http://127.0.0.1:5080`，避免测试动态端口造成非确定性） |
| 覆盖率 | `bash scripts/ci/check-coverage.sh`，`artifacts/coverage/coverage-summary.json` | 总体行 93.1% / 分支 89.4%（满足 ≥80%/80%）；核心模块（Auth/Core/Dicom/Infrastructure/Jobs/Licensing/Lifecycle/Persistence/Research/Routing/Security）行/分支均 ≥90%；`Storage` 行 88.8% / 分支 77.2% 为既有历史缺口（与 M6/M7 记录同值、未恶化），门禁因其返回非零；本版本不新增豁免、不掩盖该缺口，列入 V1.1 持续改进 |
| 契约静态比对 | `bash scripts/ci/check-contracts.sh --no-evidence`，`artifacts/verification/m8-contracts-check.json` | 通过：错误码 182 / 审计动作 45 / 端点 68 / 配置键 101 |
| 合规措辞与脱敏证据 | `bash scripts/test/m8-compliance.sh`，`artifacts/verification/m8-t2-compliance-summary.json`、`m8-deidentification-evidence.json` | 通过（绝对宣称 0 命中，证据文件敏感键 0 命中） |
| 安全基线/许可证/SBOM | `artifacts/security/`、`artifacts/verification/m8-sbom-check.json` | 依赖漏洞 0、弃用豁免 1（`xunit 2.9.3`，仅测试依赖，期限 2027-06-30）、许可证 102 包一致、SBOM 102 组件 |
| 发布包与可复现性 | `artifacts/verification/m8-t2-images.json`、`m8-t2-native-package.json`、`m8-t2-reproducibility.json` | 通过（差异已定位为构建时间戳/静态资源 `Last-Modified` 元数据） |
| 演练证据 | `artifacts/verification/m8-t3-rehearsal.json` | `passed=true` |
