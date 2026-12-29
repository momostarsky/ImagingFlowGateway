# ImagingFlow Gateway

ImagingFlow Gateway 是部署在医院、影像中心、PACS 或医学 AI 系统所在网络边界的 **DICOM Edge Gateway**。它负责接收 DICOM 请求或影像对象，执行基础校验、持久化排队、按规则路由，并将影像可靠地传输到一个或多个目标系统。

- 连接不同厂商、不同网络环境中的 DICOM 节点。
- 将影像接收、路由和传输从业务系统中解耦。
- 在目标节点暂时不可用时，持久化待传输任务并自动恢复。
- 提供可观察、可管理、可审计的传输工作流。
- 与现有 PACS 并存，不要求客户替换 PACS。

> 当前进度：**M0–M8 全部完成，V1.0.0 本地发布归档完成**。在 M7 客户试用本地验证基础上，M8 完成缺陷冻结复核（P0/P1 清零，P2 遗留项 `M7-OBS-001`~`005` 书面延期至 V1.1 现场/预生产复核）、API/配置/错误码/审计动作契约快照冻结与 CI 自动比对、最终安全审查与依赖漏洞/许可证/SBOM 核对、DEID-001~011 与 EXP-001~006 证据归档及 [合规边界终稿](docs/compliance-boundary.md)、Docker 镜像（非 root/版本标签）与 Linux x64 自包含原生包双次构建可复现性验证，以及干净环境安装、`1.0.0-rc.1 → 1.0.0` 升级、回滚、OPS-001 备份恢复与容量规划演练（[m8-t3 演练记录](docs/verification/m8-t3-release-rehearsal.md)）；未在本机执行的 systemd 主机/现场 PACS/长稳项按 [known-issues.md](docs/known-issues.md) 与 [V1.1 规划基线](docs/v1.1-planning-baseline.md) 跟踪。详见 [发布说明](docs/release-notes-1.0.md)、[迁移指南](docs/migration-guide.md)、[契约冻结](docs/api-contract-freeze.md) 与 [工作台账](docs/ImagingFlowGatway工作台账与进度.md)。

## 使用文档（User Guides）

> 第一次使用本项目？请按 **安装部署手册 → 功能说明书 → 使用手册** 的顺序阅读；需要端到端跑通流程时参考 **DCMTK + TLS 使用示例**。

### 简体中文

| 文档 | 内容 |
|---|---|
| [安装部署手册](docs/Usages/zh-CN/安装部署手册.md) | 环境准备、安装包部署、配置、启动与升级 |
| [功能说明书](docs/Usages/zh-CN/功能说明书.md) | 产品定位、核心能力、数据流与功能边界 |
| [使用手册](docs/Usages/zh-CN/使用手册.md) | 面向非 IT 人员的日常操作指南（控制台、路由、任务与故障处理） |
| [使用示例：DCMTK + 私有 CA + TLS 完整流程](docs/Usages/zh-CN/使用示例-DCMTK-TLS完整流程.md) | 从证书准备到接收、路由、转发的端到端实操示例 |

### English

| Document | Content |
|---|---|
| [Installation and Deployment Guide](docs/Usages/en/Installation-and-Deployment-Guide.md) | Prerequisites, package deployment, configuration, startup and upgrade |
| [Function Manual](docs/Usages/en/Function-Manual.md) | Product positioning, core capabilities, data flow and boundaries |
| [User Manual](docs/Usages/en/User-Manual.md) | Day-to-day operations for non-IT staff (console, routing, jobs, troubleshooting) |
| [DCMTK + Private CA + TLS End-to-End Example](docs/Usages/en/DCMTK-TLS-End-to-End-Example.md) | Hands-on walkthrough from certificate setup to receive, route and forward |

### Español

| Documento | Contenido |
|---|---|
| [Manual de Instalación y Despliegue](docs/Usages/es/Manual-de-Instalación-y-Despliegue.md) | Requisitos previos, despliegue del paquete, configuración, arranque y actualización |
| [Manual de Funciones](docs/Usages/es/Manual-de-Funciones.md) | Posicionamiento del producto, capacidades principales, flujo de datos y límites |
| [Manual de Usuario](docs/Usages/es/Manual-de-Usuario.md) | Guía de operación diaria para personal no técnico (consola, enrutamiento, tareas y solución de problemas) |
| [Ejemplo completo DCMTK + CA privada + TLS](docs/Usages/es/Ejemplo-Completo-DCMTK-TLS.md) | Ejemplo práctico de extremo a extremo: certificados, recepción, enrutamiento y reenvío |

## 1. 架构概览

- 技术栈：.NET 10（C# latest）、ASP.NET Core Minimal API、Worker Service、PostgreSQL 16 + EF Core 10（Npgsql）、fo-dicom 5.2.6、fo-dicom.Codecs 6.1.3（Efferent Health 跨平台编解码器）。
- 模块化单体：`Core`、`Infrastructure` 与 15 个领域模块（`Api`、`Delivery`、`Diagnostics`、`Dicom`、`Ingestion`、`Jobs`、`Licensing`、`Lifecycle`、`Nodes`、`Observability`、`Persistence`、`Research`、`Routing`、`Security`、`Storage`）。
- 模块边界：领域模块只引用 `Core`；跨模块协作通过 `Core` 中预定义的接口与 DTO 完成；`ApiHost` / `WorkerHost` 负责组合与依赖注入。架构测试（`tests/UnitTests/Architecture`）强制校验依赖规则。
- 宿主：
  - `src/ImagingFlow.Gateway.ApiHost`：管理 API 与健康检查（`/health/live`、`/health/ready`）。
  - `src/ImagingFlow.Gateway.WorkerHost`：DICOM SCP 监听（默认 `:11112`，AE Title `IMAGINGFLOW`）与 Delivery Worker。

详细设计见 [技术方案](docs/ImagingFlowGatway技术方案.md)。

## 2. 快速开始

### 2.1 前置依赖

| 依赖 | 版本/要求 | 用途 |
|---|---|---|
| .NET SDK | 10.0.x（本机验证 10.0.405） | 构建、测试、运行 |
| Docker / Docker Compose | 支持 Testcontainers 与 Compose | 本地 PostgreSQL 16、集成测试、开发环境 |
| DCMTK | 3.6.6（`storescu`、`storescp`、`echoscu`、`dcmdump`） | 互操作与端到端验证（非运行时依赖） |
| dotnet-ef | 10.0.16（与 EF Core 锁定一致） | 迁移创建与更新（可选） |

DCMTK 安装与验证见 [DCMTK 安装说明](docs/dcmtk-installation.md)。

### 2.2 构建与测试

```bash
# 构建（Release，警告视为错误）
./scripts/dev/build.sh

# 单元测试 + 集成测试（集成测试需要 Docker 权限）
./scripts/dev/test.sh
# 无 Docker 组权限时：
sg docker -c './scripts/dev/test.sh'

# 格式检查
dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore

# 覆盖率门禁（先收集覆盖率）
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj \
  --configuration Release --no-restore \
  --collect:"XPlat Code Coverage" \
  --results-directory artifacts/coverage
./scripts/ci/check-coverage.sh
```

### 2.3 本地运行与验证

```bash
# 启动 Host 并验证健康检查与 DICOM SCP 监听
./scripts/dev/verify-hosts.sh

# 一键启动 Docker 开发环境（PostgreSQL 16 + ApiHost + WorkerHost）
./scripts/dev/verify-docker.sh
```

Docker 开发环境使用 `.env`（从 `.env.example` 复制，禁止提交 `.env` 或真实密钥）：

```bash
cp .env.example .env
docker compose up -d --build
```

### 2.4 配置

配置通过 `appsettings.json` 与环境变量（`__` 分隔层级）提供，启动时校验，非法配置直接失败退出：

| 配置节 | 关键项 | 说明 |
|---|---|---|
| `Gateway` | `InstanceName`、`EnvironmentName`、`DataRootPath` | 实例标识与数据根目录（Spool/隔离区） |
| `Database` | `ConnectionString` | PostgreSQL 连接字符串（禁止提交真实凭据） |
| `Dicom` | `ListenIpAddress`、`ListenPort`、`AeTitle`、`MaxObjectSizeBytes`、`MaxClientsAllowed`、`MaxConcurrentStores`、`DeliveryPollIntervalSeconds`、`DeliveryMaxAttempts`、`DeliveryRequestTimeoutSeconds`、`Compatibility`（`PermissiveParsingEnabled`、`AllowedCallingAeTitles`、`AllowedTransferSyntaxUids`） | DICOM SCP 与 Delivery Worker 参数；兼容模式默认关闭且按 Calling AE Title 白名单生效并审计 |
| `Delivery` | `WorkerCount`、`LeaseDurationSeconds`、`LeaseRenewSeconds`、`BaseRetryDelaySeconds`、`MaxRetryDelaySeconds`、`RetryJitterRatio` | 投递 Worker 并发数、租约时长与续租间隔、指数退避重试参数；任务最大尝试次数由 `Dicom:DeliveryMaxAttempts` 控制 |
| `Api` | `ListenUrl` | ApiHost 监听地址（默认 `http://127.0.0.1:5080`） |
| `Storage` | `MonitorIntervalSeconds`、`WarningFreePercent`、`CriticalFreePercent`、`MinimumFreeSpaceBytes`、`EmergencyReserveBytes`、`RecoveryHysteresisPercent`、`RecoveryBufferBytes`、`InitialReservationBytes`、`ReservationIncrementBytes`、`ReceiveGuardChunkBytes`、`RetentionDays`、`CleanupEnabled`、`AllowCleanupWithoutArchive` | 容量监控周期与 Warning/Critical 阈值、滞回恢复与应急预留、接收预留步长、保留天数与清理开关；默认清理关闭且无归档不自动清理 |
| `Storage:Archive` | `Enabled`、`RemoteRootPath`、`WindowStart`、`WindowEnd`、`ChunkSizeBytes`、`OperationTimeoutSeconds`、`MaxAttemptsPerObject`、`RetryBaseDelaySeconds`、`RetryMaxDelaySeconds`、`PollIntervalSeconds`、`MinObjectAgeDays`、`MaxObjectsPerBatch`、`MaxBytesPerBatch`、`RestoreJobRoutingMode` | 远程归档同步窗口、分块/续传/重试、远端路径与恢复后任务路由模式；默认关闭且 `RemoteRootPath` 必须为绝对挂载路径 |

环境变量示例见 [`.env.example`](.env.example) 与 `src/ImagingFlow.Gateway.WorkerHost/appsettings.json`。

## 3. 文档

| 文档 | 内容 |
|---|---|
| [技术方案](docs/ImagingFlowGatway技术方案.md) | 架构、模块、数据模型、流程、安全与里程碑 |
| [工作台账与进度](docs/ImagingFlowGatway工作台账与进度.md) | 任务分解、验收标准、进度记录 |
| [CI 与分支保护](docs/ci.md) | GitHub Actions、质量门禁、覆盖率门槛、分支保护与仓库安全设置 |
| [存储容量规划与清理红线](docs/storage-capacity-planning.md) | RAID/容量规划、阈值与应急预留配置、保留与清理红线、dry-run 使用说明 |
| [存储生命周期与远程归档](docs/storage-lifecycle.md) | 归档同步、续传、远端校验、Verified-before-Cleanup 受保护清理、归档恢复、API/UI 与故障排查 |
| [远端存储挂载与配置](docs/remote-storage.md) | SMB/NFS 挂载要求、适配器安全边界、权限/容量、错误码与排查 |
| [日志与错误码规范](docs/logging-and-error-codes.md) | 结构化日志字段、PHI 脱敏规则、错误码与 DICOM 状态码映射 |
| [离线 License 授权与边界](docs/licensing.md) | Ed25519 License 文件格式、离线激活、配置、宽限期、功能边界矩阵与到期处理 |
| [DICOM 支持矩阵](docs/dicom-support-matrix.md) | SOP Class / Transfer Syntax 支持矩阵、老旧设备兼容范围与宽容解析模式（[English](docs/dicom-support-matrix.en.md)） |
| [兼容性矩阵（M7）](docs/compatibility-matrix.md) | 独立实现（DCMTK、独立 fo-dicom 对端）互通场景、Transfer Syntax、宽容模式/拒绝语义与现场接入检查清单 |
| [已知问题与缺陷清单](docs/known-issues.md) | 缺陷分级、M7-DEF-001 修复记录、M8 缺陷冻结复核（P0/P1 清零、P2 延期 V1.1）、已知限制与试用需求清单 |
| [V1.0 发布说明](docs/release-notes-1.0.md) | 版本摘要、能力/变更、交付物与可复现构建、安全合规状态、验证摘要、延期项与限制 |
| [V1.0 升级与迁移指南](docs/migration-guide.md) | 配置迁移与 101 键入口、9 项迁移链、备份回滚边界、Compose/原生包/systemd 升级步骤与验证清单 |
| [API 契约冻结](docs/api-contract-freeze.md) | 冻结端点/错误码/审计动作/配置键/OpenAPI 快照、哈希与变更控制 |
| [V1.1 规划基线](docs/v1.1-planning-baseline.md) | 延期项、现场/长稳验证、兼容约束与 V1.1 候选工作项 |
| [M8-T1 契约冻结验证](docs/verification/m8-t1-contract-freeze.md)、[M8-T2 安全审查与发布包](docs/verification/m8-t2-security.md)、[M8-T3 发布演练与容量规划](docs/verification/m8-t3-release-rehearsal.md) | 缺陷冻结复核、安全/许可证/SBOM/可复现性验证，干净安装/升级/回滚/OPS-001 恢复与容量校验证据 |
| [试用反馈报告](docs/trial-feedback.md) | 本地合成演练反馈、反馈处理表与客户现场试用/签认模板 |
| [M7-T1 互操作验证记录](docs/verification/m7-t1-interop.md)、[M7-T2 稳定性验证记录](docs/verification/m7-t2-stability.md)、[M7-T3 部署体验验证记录](docs/verification/m7-t3-deployment.md)、[M7-T4 合规与试用验证记录](docs/verification/m7-t4-compliance.md) | M7 互操作、长稳/故障演练、部署体验、合规边界增补与脱敏证据摘要 |
| [路由规则运维指南](docs/routing-operations.md) | 路由条件与优先级/默认规则、多目标投递、`NO_ROUTE` 语义、决策快照字段、路由与对象查询 API、故障排查 |
| [M3-T6 端到端与可靠性验证报告](docs/verification/m3-t6-e2e-reliability.md) | DCMTK 双端投递、多目标部分失败、重试/恢复/对账与验收用例追踪 |
| [DCMTK 安装说明](docs/dcmtk-installation.md) | DCMTK 安装、版本验证与常用工具 |
| [M0-T6 端到端验证报告](docs/verification/m0-t6-dcmtk-loop.md) | DCMTK 双端最小闭环验证证据 |
| [M1-T5 兼容性验证报告](docs/verification/m1-t5-compatibility.md) | 支持矩阵、宽容解析模式与审计验证证据 |
| [M1-T6 协议集成测试报告](docs/verification/m1-t6-protocol-report.md) | 结构化日志、错误码、DCMTK + fo-dicom 双向集成测试与镜像验证 |
| [测试样本说明](tests/Fixtures/README.md) | 合成 DICOM 样本与确定性校验和 |

## 4. 开发规范

- 分支策略：`main`、`feature/<name>`、`fix/<name>`、`release/vX.Y.Z`；里程碑使用 Git tag（如 `v0.1.0-connectivity-mvp`）。
- 每个 PR 必须通过构建（零警告）、格式检查、单元测试、覆盖率门禁与集成测试；新功能需包含正常与失败路径测试。
- 禁止提交患者数据、密钥、证书、真实环境配置、`.env`、数据库、日志或备份。
- 详细流程见 [CONTRIBUTING.md](CONTRIBUTING.md)。

## 5. 安全与许可

- 安全问题报告流程与仓库安全要求见 [SECURITY.md](SECURITY.md)。
- 本项目采用 [LICENSE](LICENSE) 中的 ImagingFlow Commercial Source Code License Agreement；未经授权不得再分发或公开托管。


## 科研筛选与匿名化导出（M6）配置

- 配置节 `Research`：`MappingKeyPath`（32 字节映射密钥 Base64 文件，权限 0400，默认空且失败关闭）、`ExportRelativePath`（默认 `export`）、`ExportCleanupEnabled`（默认 `false`）、`ExportCleanupRetentionDays`（默认 `30`）、`MaxQueryObjects`（默认 50000）、`MaxQueryBytes`（默认 2 TiB）、`MappingAccessRoles`（默认 `admin`）、`ReidentificationEnabled`（默认 `false`）、`BurnedInOverrideEnabled`（默认 `true`）。
- 操作手册见 [docs/anonymization-and-research-export.md](docs/anonymization-and-research-export.md)，合规边界初稿见 [docs/compliance-boundary.md](docs/compliance-boundary.md)，API 变更见 [docs/api-changelog.md](docs/api-changelog.md)。
