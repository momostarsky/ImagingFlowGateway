# ImagingFlow Gateway 技术架构与开发实施计划

**文档版本：** V2.0  
**规划定位：** 面向医院真实环境试点的 DICOM Edge Gateway，具备本地存储保护与存储生命周期管理能力  
**产品名称：** ImagingFlow Edge Gateway（含可选模块 ImagingFlow Storage Lifecycle Management）  
**文档状态：** 开发基线（Implementation Baseline）  
**适用对象：** 产品开发者、代码审查者、测试人员及早期试点客户  
**修订说明：** 基于 V1.0 技术方案与后续架构评审意见重构。主要变化：开发语言由 Python 调整为 .NET 10 + fo-dicom + PostgreSQL；取消前置技术可行性 Spike；新增存储容量保护（Storage Capacity Protection）为 P0 强制约束；新增存储生命周期与归档管理（Storage Lifecycle & Archival Management）；重排里程碑并明确各节点交付物与验收标准。

---

## 1. 项目定位与目标

### 1.1 产品目标

ImagingFlow Gateway 是部署在医院、影像中心、PACS 或医学 AI 系统所在网络边界的 DICOM Edge Gateway。它负责接收 DICOM 请求或影像对象，执行基础校验、持久化排队、按规则路由，并将影像可靠地传输到一个或多个目标系统；同时对本地存储容量进行主动保护，并提供可选的本地保留、远程同步归档与历史数据恢复能力。

核心价值：

1. 连接不同厂商、不同网络环境中的 DICOM 节点。
2. 将影像接收、路由和传输从业务系统中解耦。
3. 在目标节点暂时不可用时，持久化待传输任务并自动恢复。
4. **在磁盘空间不足时明确拒绝接收，绝不虚假成功、绝不静默丢弃。**
5. 提供可观察、可管理、可审计的传输与存储工作流。
6. 与现有 PACS 并存，不要求客户替换 PACS。

### 1.2 产品能力构成

**ImagingFlow Edge Gateway（核心产品）：**

- DICOM Verification（C-ECHO SCP/SCU）。
- DICOM Storage SCP（C-STORE 接收）与 Storage SCU（C-STORE 发送）。
- AE Title、IP、端口及传输能力配置。
- 基于明确规则的路由与多目标独立任务。
- 文件持久化 Spool 和传输任务队列。
- **存储容量保护（Storage Capacity Protection，P0 强制能力）。**
- 重试、失败状态、人工重发、崩溃恢复。
- **本地保留策略与受保护的自动清理（V1.0，默认需配置确认）。**
- Web 管理 API 和管理界面、日志、指标、审计及健康检查。
- 配置备份、恢复与安全部署说明。
- License 本地验证接口及授权状态展示（可分阶段交付）。

**ImagingFlow Storage Lifecycle Management（可选高级模块，架构预留）：**

1. Local Storage Protection：本地磁盘容量保护与接收准入控制（V1.0）。
2. Scheduled Storage Synchronization：凌晨窗口定时远程同步（V1.1）。
3. Retention & Automatic Cleanup：数据保留与自动清理（本地保留 V1.0；同步后自动清理 V1.1）。
4. Cold Archive & Restore：冷存储与历史数据恢复（恢复 V1.1；多级冷存储 V2.0）。

### 1.3 版本边界

V1.0 必须交付：1.2 节核心产品中的全部能力，其中存储容量保护为强制项；数据模型需提前包含存储生命周期相关实体，避免后续迁移破坏结构。

V1.0 暂不纳入（或其能力明确后置）：

- 完整 PACS、诊断阅片器或 RIS。
- S3 兼容对象存储与多级冷存储管理（P2，V1.2/V2.0）。
- 定时远程同步与归档恢复的完整交付（P1，V1.1；可于 V1.0 试用期并行开发）。
- DICOMweb 全功能实现（QIDO-RS、WADO-RS、STOW-RS）。
- 多节点集群、跨区域高可用和自动故障切换。
- 自动影像诊断、AI 推理或临床决策。
- 未经明确设计的 DICOM 修改、压缩、转码或脱敏。
- 复杂的 HL7 v2/FHIR 工作流引擎。

**范围原则：** V1.0 首先保证 DICOM 接收、存储保护、持久化、转发、恢复和可观测性。不要为了功能数量牺牲数据完整性。

### 1.4 开发策略调整

本项目的开发策略确定为：**工程经验驱动开发 + 自动化质量控制 + 客户试用验证**，不再采用过度强调技术可行性 Spike 的开发方式。

原五项前置验证任务（C-ECHO SCP、C-STORE SCP、C-STORE SCU、PostgreSQL 任务持久化、DCMTK 双向互通）直接纳入产品开发与常规集成测试，作为开发过程中的质量门槛，而不是决定项目能否开始的技术探索：

| 原验证任务 | 调整后的定位 |
|---|---|
| C-ECHO SCP | 直接纳入 Gateway 基础功能 |
| C-STORE SCP | 直接纳入 Gateway 接收功能 |
| C-STORE SCU | 直接纳入 Gateway 转发功能 |
| PostgreSQL 任务持久化 | 直接按既定架构实现 |
| DCMTK 双向互通 | 纳入常规集成测试，不设为开发前置条件 |

**验证重点从“技术能否实现”转为“产品能否满足试用客户需求”：**

1. 真实环境兼容性：通过试用客户验证 Gateway 与现有 PACS、Modalities 和 DICOM 系统的对接。
2. 数据可靠性：断网、目标端故障、Gateway 重启、磁盘空间不足等情况下确保数据不静默丢失。
3. 运行稳定性：持续接收、排队、转发，观察长时间运行表现。
4. 部署体验：Linux、Windows、Docker 等部署方式足够简单。
5. 产品可用性：配置、路由、日志、监控、故障排查可由客户独立完成基本运维。

**开发与试用阶段划分：**

| 阶段 | 目标 |
|---|---|
| 开发阶段 | 完成可部署、可配置、可运行的 Gateway |
| 内部测试 | 验证核心功能、数据可靠性和异常恢复 |
| 客户试用 | 验证与真实 PACS、设备及医院网络环境的兼容性 |
| V1.0 正式发布 | 根据试用反馈修复问题，形成稳定版本 |

**约束：** 试用期不承担发现基础架构设计错误的责任。数据持久化、任务恢复、发送状态管理、存储容量保护等核心可靠性要求，必须在正式试用前完成。

---

## 2. 核心设计原则

1. **Durability First：** 只有在 DICOM 对象已安全写入持久化存储后，才向发送方返回 C-STORE 成功状态。
2. **No Silent Data Loss：** 任何接收失败、落盘失败、路由失败、发送失败和存储拒绝都必须留下明确状态和日志；不得先返回成功再丢弃对象。
3. **Explicit Rejection over False Success：** 存储空间不足时必须明确拒绝接收并返回适当的 C-STORE Failure Status；明确拒绝远远好于虚假成功。
4. **Verified-before-Cleanup：** 任何自动清理必须以数据可验证、远端副本有效、清理记录持久化为前提；在远端同步成功并校验通过之前，绝对不能删除本地唯一副本。
5. **Local Spool ≠ Archive：** 本地 Spool 是接收和转发工作区，远程存储是归档副本；两者职责不得混为一谈。
6. **At-least-once Delivery：** 采用可恢复的至少一次发送语义；不将网络重试描述为端到端 exactly-once。
7. **Idempotent Processing：** 使用稳定对象标识和任务状态，降低重试产生重复处理的影响；目标端去重由目标系统决定。
8. **PACS Coexistence：** Gateway 是连接、传输与存储管理层，不替代客户现有 PACS。
9. **Secure by Default：** 管理接口默认不暴露公网；敏感配置不进入日志或 Git。
10. **Observable：** 每个任务与存储对象都能查询接收、排队、发送、归档、清理和最终状态。
11. **Standards-aware：** 明确记录支持的 SOP Class、Transfer Syntax 和服务角色，不宣称未经验证的全面 DICOM 一致性。
12. **Recoverable：** 进程异常退出、机器重启和目标端离线后，任务都能按定义恢复。
13. **RAID ≠ Backup：** 本地 RAID 1/10 只提供磁盘冗余，不能防止误删除、勒索软件、文件系统损坏或整机故障；异机同步/归档仍然必要。
14. **Incremental Delivery：** 每个里程碑都有可运行版本、自动化测试、明确交付物和验收标准。

---

## 3. 推荐技术栈

面向单人或小团队 V1.0 的务实方案。选型已冻结，直接进入开发。

| 层次 | 技术 | 用途 |
|---|---|---|
| 主开发语言/运行时 | .NET 10（C#） | 业务逻辑、服务宿主、后台任务 |
| DICOM 网络与数据 | fo-dicom | Association、C-ECHO、C-STORE SCP/SCU、Dataset 解析、UID/Transfer Syntax 处理 |
| 管理 API | ASP.NET Core（Minimal API） | 本地管理 API、配置校验、认证授权 |
| 后台宿主 | .NET Worker Service（BackgroundService） | 队列调度、转发 Worker、存储监控、同步 Worker |
| 进程拓扑 | API Host + Worker Host（同仓库、可独立或合并部署） | 管理面与数据面隔离 |
| ORM 与迁移 | EF Core + Npgsql + EF Core Migrations | 数据模型、访问与迁移 |
| 数据库 | PostgreSQL（16+） | 节点、路由、任务、对象、存储生命周期元数据 |
| 持久化对象 | 本地文件系统 Spool | 接收对象与待发送对象 |
| 前端 | React + TypeScript（可后置） | 管理控制台 |
| 测试 | xUnit + Testcontainers（PostgreSQL） | 单元、集成、可靠性测试 |
| DICOM 测试工具 | DCMTK（storescu、storescp、echoscu、echoscp） | 独立互操作验证 |
| 静态检查 | .NET SDK Analyzers、Nullable、EditorConfig、dotnet format | 代码质量 |
| 打包 | Docker / Docker Compose；Linux systemd（分阶段） | 部署 |
| 可观测性 | 结构化日志（Serilog）、OpenTelemetry、Prometheus metrics（分阶段） | 日志、指标和健康状态 |
| CI | GitHub Actions | 自动测试、静态检查、构建、镜像发布 |

### 3.1 选型约束

- fo-dicom、EF Core、Npgsql 的具体版本在项目初始化时锁定，并在 CI 中验证。
- 采用模块化单体（Modular Monolith），不拆微服务；API Host 与 Worker Host 为同一代码库内的两个可执行宿主，可独立部署也可同机部署。
- PostgreSQL 是 V1.0 的唯一任务与元数据存储，不保留 SQLite 降级路径。
- 对生产环境需要的 SOP Class、Transfer Syntax、TLS、Storage Commitment 等能力逐项验证，不以库支持列表代替产品验收。
- Spool 文件和数据库状态必须设计崩溃恢复流程；二者不是一个原子事务。
- 所有后台服务（StorageMonitorService、Scheduler、Delivery Worker、StorageSyncWorker）以 .NET 托管服务实现，具备独立启停、健康检查与配置热加载能力。

---

## 4. 系统架构

### 4.1 系统上下文图

```mermaid
flowchart LR
    subgraph EXT_IN["医院网络侧 DICOM 节点"]
        MOD["Modality（CT/MR/US 等）"]
        PACS["现有 PACS"]
        AI["医学 AI 系统"]
        NODE["其他 DICOM 节点"]
    end
    subgraph GATEWAY["ImagingFlow Edge Gateway"]
        GW["DICOM 接收 / 存储保护 / 持久化队列 / 路由转发"]
    end
    subgraph EXT_OUT["可选的客户侧基础设施"]
        NAS["远程存储服务器 / NAS（SMB / NFS / SFTP）"]
        COLD["长期冷存储（后续版本）"]
    end
    ADMIN["系统管理员"]
    OPS["运维 / 监控平台"]

    MOD -->|"C-STORE / C-ECHO"| GW
    PACS -->|"C-STORE / C-ECHO"| GW
    AI -->|"C-STORE / C-ECHO"| GW
    NODE -->|"C-STORE / C-ECHO"| GW
    GW -->|"C-STORE / C-ECHO"| PACS
    GW -->|"C-STORE / C-ECHO"| AI
    GW -->|"C-STORE / C-ECHO"| NODE
    GW -.->|"可选：定时同步 / 完整性校验 / 恢复"| NAS
    NAS -.->|"远期：冷归档转移"| COLD
    ADMIN -->|"HTTPS 管理 API / UI"| GW
    GW -->|"日志 / 指标 / 健康检查"| OPS
```

### 4.2 核心逻辑架构图

```mermaid
flowchart TB
    subgraph APIHOST["API Host（ASP.NET Core）"]
        API["Management API"]
        AUTH["认证 / 授权 / 审计"]
        UICON["Admin UI（静态资源，可后置）"]
        HEALTH["Health & Metrics"]
    end

    subgraph WORKERHOST["Worker Host（.NET Worker Service）"]
        SCP["DICOM Storage / Verification SCP"]
        SCU["DICOM C-STORE SCU Workers"]
        MON["StorageMonitorService"]
        SYNC["StorageSyncWorker（可选）"]
        CLEAN["CleanupWorker"]
        SCHED["Queue Scheduler"]
    end

    subgraph CORE["共享核心模块"]
        VAL["Validator"]
        SPOOL["Local Spool 存储"]
        CAP["Admission Control / Reservation 容量预留"]
        ROUTE["Routing Engine"]
        FSMP["Object Lifecycle / Transfer Job 状态机"]
    end

    subgraph DATA["数据与外部"]
        PG[("PostgreSQL")]
        DISK[("本地 Spool 文件系统 / RAID")]
        REMOTE[("远程归档存储（可选）")]
        DEST["目标 PACS / AI / DICOM 节点"]
    end

    API --> AUTH --> PG
    API --> FSMP
    API --> PG
    HEALTH --> PG
    SCP --> CAP --> MON
    SCP --> VAL --> SPOOL --> DISK
    SCP --> FSMP
    MON --> PG
    FSMP --> PG
    FSMP --> SCHED --> SCU --> DEST
    ROUTE --> FSMP
    SCP --> ROUTE
    SYNC --> PG
    SYNC --> SPOOL
    SYNC --> REMOTE
    CLEAN --> PG
    CLEAN --> SPOOL
```

### 4.3 部署架构图

```mermaid
flowchart TB
    subgraph HOSPITAL["医院内网"]
        subgraph E1["发送端 DICOM 节点（Modality / PACS / AI）"]
            SND["C-STORE SCU / C-ECHO SCU"]
        end

        subgraph SRV["Gateway 服务器（Linux / Windows / Docker）"]
            subgraph GHOST["Gateway 进程（同机或分容器）"]
                A["API Host :8443"]
                W["Worker Host（DICOM :11112 等）"]
            end
            subgraph PG["PostgreSQL"]
                DB[("数据库实例 / 容器")]
            end
            subgraph STORAGE["本地 Spool 卷（生产建议 RAID 1 或 RAID 10）"]
                SP[("incoming / objects / quarantine / temp")]
            end
            BK["备份与监控数据（不在同一故障域）"]
        end

        subgraph E2["目标 DICOM 节点（PACS / AI）"]
            DST["C-STORE SCP"]
        end

        ADMINWS["管理员工作站（HTTPS / 受控网段）"]
    end

    subgraph REMOTE["异地 / 独立服务器（可选）"]
        NAS["远程存储：SMB/NFS/SFTP（V1.0 后可选接入）"]
        COLD["冷归档（V2.0）"]
    end

    SND -->|"DICOM C-STORE / C-ECHO"| W
    W -->|"DICOM C-STORE"| DST
    A --> DB
    W --> DB
    W --> SP
    ADMINWS -->|"HTTPS 管理 API / UI"| A
    SP -.->|"凌晨窗口 03:00–06:00 可选同步（V1.1）"| NAS
    NAS -.-> COLD
    DB -.->|"定期备份"| BK
    SP -.->|"可选快照 / 同步"| BK
```

要点：

- 本地 Spool 卷与操作系统盘、数据库盘尽量隔离，生产环境建议 RAID 1（一般部署）或 RAID 10（高吞吐部署）；RAID 0 无冗余，不推荐用于生产。
- 远程存储是归档副本，不是转发工作区；同步任务默认关闭，客户按需启用。
- 数据库备份与 Spool 数据备份/校验相配合，保证「数据在哪里、是否完整、能否恢复」可回答。

### 4.4 数据生命周期状态图

```mermaid
stateDiagram-v2
    [*] --> RECEIVED: C-STORE 接收并预留容量
    RECEIVED --> REJECTED: 空间不足 / 校验失败 / 写盘失败
    REJECTED --> [*]
    RECEIVED --> PERSISTED: 落盘成功 + 数据库记录提交
    PERSISTED --> TRANSFER_PENDING: 生成路由任务
    TRANSFER_PENDING --> TRANSFERRED: 全部目标 DELIVERED
    TRANSFER_PENDING --> TRANSFER_FAILED: 永久失败或超过重试上限
    TRANSFERRED --> RETAINED_LOCAL: 未达保留期限 / 未归档
    RETAINED_LOCAL --> ARCHIVING: 满足归档条件且同步已启用
    ARCHIVING --> ARCHIVE_FAILED: 传输 / 校验失败（保留本地并告警）
    ARCHIVE_FAILED --> ARCHIVING: 下次同步窗口重试
    ARCHIVING --> ARCHIVED: 远端大小 + SHA-256 校验通过
    ARCHIVED --> RESTORED: 按 Study/Series 恢复请求
    RESTORED --> TRANSFERRED: 重新进入本地管理与转发流程
    ARCHIVED --> CLEANUP_ELIGIBLE: 超过保留期限且副本已验证
    CLEANUP_ELIGIBLE --> LOCAL_DELETED: 清理记录持久化后删除本地文件
    LOCAL_DELETED --> RESTORED: 按需从远程恢复
    LOCAL_DELETED --> [*]
```

**状态约束：**

- `PERSISTED` 之前不得向发送方返回 C-STORE 成功。
- 本地清理只允许从 `CLEANUP_ELIGIBLE` 进入 `LOCAL_DELETED`。
- 只有 `ARCHIVED`（远端副本 SHA-256 校验通过）的对象才可能进入 `CLEANUP_ELIGIBLE`（除非客户显式启用“无归档清理”高风险模式并确认）。
- 有未完成转发任务、转发失败或归档失败的对象禁止清理。

---

## 5. 功能模块及说明

建议采用模块化单体，模块边界清晰，通过内部接口和领域事件协作。

| 模块 | 职责 | 优先级 | 版本 |
|---|---|---|---|
| `Dicom.Communication` | Association 协商、C-ECHO SCP/SCU、C-STORE SCP/SCU、超时与并发限制 | P0 | V1.0 |
| `Ingestion.Validator` | DICOM 元数据解析、UID/SOP Class/Transfer Syntax 校验、SHA-256 计算 | P0 | V1.0 |
| `Storage.Spool` | 本地文件持久化、原子写入、目录布局、隔离区、启动扫描 | P0 | V1.0 |
| `Storage.CapacityProtection` | StorageMonitorService、Admission Control、容量预留、滞回恢复 | P0 | V1.0 |
| `Data.Persistence` | EF Core 模型、迁移、任务/对象仓储、状态迁移服务 | P0 | V1.0 |
| `Routing.Engine` | 规则匹配、优先级、默认路由、无路由状态 | P0 | V1.0 |
| `Delivery.Worker` | 任务调度、C-STORE 发送、错误分类、重试退避、Dead Letter | P0 | V1.0 |
| `Nodes.Registry` | 本地与远端 AE 节点注册管理 | P0 | V1.0 |
| `Management.Api` | 管理 API、认证授权、审计、配置管理 | P0 | V1.0 |
| `Observability` | 结构化日志、关联 ID、指标、健康检查、告警事件 | P0/P1 | V1.0 |
| `Lifecycle.Retention` | 保留策略、清理候选评估、受保护清理、清理记录 | P1 | V1.0 |
| `Lifecycle.Sync` | StorageSyncWorker、同步窗口、分块传输、远端校验、恢复 | P1 | V1.1 |
| `Admin.UI` | Web 管理控制台（Dashboard、节点、路由、传输、存储、归档恢复） | P1 | V1.0/V1.1 |
| `Security.Tls` | DICOM TLS、管理 HTTPS、证书配置 | P1 | V1.0 |
| `Backup.Restore` | 配置、数据库与关键元数据备份恢复 | P1 | V1.0 |
| `Licensing` | 本地 License 验签与状态展示 | P1 | V1.0（分阶段） |
| `Diagnostics` | 诊断包、配置检查、连通性与磁盘自检 | P1 | V1.0 |

---

## 6. 核心流程与详细设计

### 6.1 启动流程

1. 加载配置文件和环境变量并校验。
2. 检查 Spool 目录权限、磁盘可用容量、数据库可达性与迁移版本。
3. 初始化 `StorageMonitorService`，完成首次容量采样并确定保护状态。
4. 执行 Spool 启动扫描：处理 `temp/incoming` 残留、发现孤儿文件并按策略恢复或隔离。
5. 扫描数据库中 `IN_PROGRESS` 任务，恢复为可重试状态。
6. 启动 DICOM Listener（若处于 Critical 状态则记录保护状态并拒绝新接收）。
7. 启动 Queue Scheduler、Delivery Workers。
8. 按配置启动 StorageSyncWorker（默认关闭）与 CleanupWorker。
9. 启动 Management API 并输出健康状态。

启动时不得静默删除无法识别的文件；应隔离并记录。

### 6.2 存储容量保护（Storage Capacity Protection，P0）

这是 V1.0 的强制数据安全机制，不是普通磁盘监控。

#### 6.2.1 V1.0 强制约束

**MUST · V1.0 — Storage Capacity Protection：**

1. Gateway MUST monitor the available storage capacity of all configured DICOM spool volumes.
2. Gateway MUST periodically refresh disk capacity information.
3. C-STORE SCP MUST reject new storage requests when the configured storage protection threshold is reached.
4. Gateway MUST NOT return a successful C-STORE response unless the received DICOM object has been durably persisted.
5. Gateway MUST prevent concurrent C-STORE operations from exceeding available storage capacity through reservation and admission control.
6. Gateway MUST NOT silently discard any accepted DICOM object.
7. Gateway MUST automatically resume reception after storage capacity has recovered and the recovery conditions are satisfied.
8. Storage protection events MUST be logged and exposed through the management API.

#### 6.2.2 StorageMonitorService

由 Worker Host 托管的后台服务定期采集并刷新 Spool 卷状态，建议初始配置（可调，非固定标准）：

| 参数 | 建议初始值 | 说明 |
|---|---|---|
| 检查间隔 | 10 秒 | 后台刷新周期 |
| Warning 阈值 | 剩余空间 20% | 正常接收 + 告警 |
| Critical 阈值 | 剩余空间 10% | 停止接收新 C-STORE |
| Minimum Free Space | 可配置绝对容量 | 与百分比任一触发即保护 |
| Emergency Reserve | 可配置绝对容量 | 为数据库/日志/恢复操作保留的空间 |
| 恢复阈值 | 高于停止阈值（滞回） | 例如高于 Critical 阈值 + 5% 且高于最小剩余容量 + 缓冲 |

监控内容：文件系统总容量、已使用空间、剩余可用空间、当前 Spool 占用空间、预留保护空间、最近一次成功检测时间、磁盘空间变化趋势。

#### 6.2.3 必须处理的边界问题

1. **同时检查百分比与绝对容量。** 1 TB 磁盘剩余 5% 仍有约 50 GB；20 GB 磁盘剩余 20% 只有 4 GB。`Minimum Free Space` 与 `Minimum Free Space Percentage` 任意一项触发保护条件，即停止接受新文件。
2. **后台监控不能代替接收时检查。** 后台每 10 秒检测一次，期间磁盘可能被其他进程占用；C-STORE SCP 在接收时仍必须执行容量保护判断。
3. **防止并发接收超额占用。** 剩余 5 GB 时若同时到达 20 个 500 MB 请求，逐个独立判断都会认为充足。必须实现接收容量预留（Storage Reservation）：并发原子预留 → 接收完成按实际占用核销 → 失败/取消释放预留；对文件大小未知或不可信的情况，采用分块写入并持续检查空间。
4. **空间恢复后自动恢复接收。** 恢复阈值高于停止阈值，形成滞回，避免临界点附近频繁启停。

#### 6.2.4 存储保护状态机

```mermaid
stateDiagram-v2
    [*] --> Normal
    Normal --> Warning: 剩余空间低于 Warning 阈值（仍接收，产生告警）
    Warning --> Normal: 恢复到正常区间
    Warning --> Critical: 低于 Critical/最小剩余容量阈值
    Normal --> Critical: 直接跌破 Critical 阈值
    Critical --> Recovery: 空间回升，进入恢复检查
    Recovery --> Normal: 满足恢复阈值（滞回）
    Recovery --> Critical: 再次跌破阈值
```

状态变化、拒绝原因、磁盘路径、剩余空间和时间戳必须记录日志并通过管理 API 暴露。

#### 6.2.5 拒绝状态码与阶段

拒绝接收时不得随意使用通用错误码，应根据拒绝发生的阶段和 DICOM 状态码定义选择适当的 C-STORE Failure Status（例如 Out of Resources `0xA700` 类失败状态、Data Set 不符合 SOP Class、Cannot Understand 等），并在自动化测试中验证发送端（DCMTK 等）能够正确识别失败。要求：

- 拒绝发生时不得返回成功状态，不得留下“已接收”数据库记录。
- 若已写入临时文件后失败，必须清理临时文件并释放预留。
- 数据库记录提交成功后才允许返回成功响应；文件落盘成功但数据库提交失败、数据库提交成功但进程崩溃等边界由状态机与启动 reconciliation 处理。

### 6.3 DICOM 接收流程

```mermaid
sequenceDiagram
    participant S as Sending DICOM Node
    participant G as Gateway Storage SCP
    participant C as Admission Control
    participant V as Validator
    participant F as Spool Storage
    participant DB as PostgreSQL
    S->>G: Association Request
    G-->>S: Association Accept / Reject
    S->>G: C-STORE Request
    G->>C: 容量保护检查 + 原子预留
    alt 空间不足 / Critical
        C-->>G: 拒绝（预留失败）
        G-->>S: C-STORE Failure（如 Out of Resources）
    else 允许接收
        G->>V: Validate Dataset & UIDs
        V-->>G: Validation Result
        G->>F: 分块写入临时文件（持续空间检查）
        F->>F: Flush / fsync / 校验 SHA-256 / 原子 rename
        G->>DB: Create object (PERSISTED) & routing job
        DB-->>G: Commit
        G->>C: 核销实际占用
        G-->>S: C-STORE Success
    end
```

必须明确：

- 文件写入失败、磁盘空间不足、校验失败或数据库无法记录任务时，不得返回虚假成功响应。
- 不要在 C-STORE 处理路径中执行长时间的远端转发；接收、同步与发送解耦。
- 预留与核销须对并发请求原子化；异常路径必须释放预留。

### 6.4 路由流程

1. 读取接收对象的来源 AE 和必要元数据。
2. 加载已启用的路由规则，按优先级匹配。
3. 得到一个或多个目标节点，为每个目标创建独立 Delivery Job。
4. 记录匹配规则、目标和路由结果。
5. 没有匹配目标时进入 `NO_ROUTE` 或默认路由，不允许静默丢弃。

建议 V1.0 支持的匹配条件：来源 Calling AE Title、SOP Class UID、Modality、Study Description（可选，考虑大小写和缺失值）、指定目标节点、默认规则。

不要将患者姓名、患者 ID 等敏感字段作为默认路由条件；如未来确有业务需要，必须进行隐私和安全评估。

### 6.5 发送流程与重试

1. Worker 原子领取待发送任务。
2. 检查目标节点是否启用，建立 DICOM Association，协商 Presentation Context。
3. 发送 C-STORE 并检查返回状态。
4. 成功标记 `DELIVERED`；可恢复错误计算下次重试时间；永久错误或超过策略标记 `FAILED`/`DEAD_LETTER`。
5. 写入发送尝试记录和审计事件。

**重要：** 网络断开时发送方可能无法确认目标是否已接收对象，应标记为 `UNKNOWN` 并按至少一次语义重试；不能承诺 exactly-once。记录 SOP Instance UID 便于排查重复对象。

默认重试策略：指数退避（如 5 秒、15 秒、45 秒、2 分钟、5 分钟），带随机抖动；最大间隔和最大尝试次数可配置；不可恢复错误不无限重试；支持人工重试、暂停和恢复；进入 Dead Letter 不删除源对象；目标恢复后可按节点批量恢复待发送任务。实际数值通过测试和客户工作负载验证。

### 6.6 存储生命周期与归档管理（Storage Lifecycle & Archival Management）

#### 6.6.1 三层存储架构

| 层级 | 定位 | 内容 | 说明 |
|---|---|---|---|
| L1 Local Spool | 核心功能 | 接收 DICOM 文件、持久化与校验、路由转发、近期影像保留（默认 90 天） | Gateway 本地高速工作区；可选定时同步/归档 |
| L2 Remote Storage | 可选功能 | 客户提供的独立服务器或 NAS，保存历史 DICOM 对象及元数据，支持恢复 | 由 StorageSyncWorker 按窗口同步 |
| L3 Cold Storage | 长期归档 | 客户自有长期归档服务器或对象存储 | P2，V2.0 规划 |

**原则：本地 Spool 是接收和转发工作区，远程存储是归档副本，不能把两者混为一谈。**

#### 6.6.2 本地磁盘冗余建议

- **RAID 0：** 磁盘条带化，提高性能或容量，但没有冗余，不推荐生产使用。
- **RAID 1：** 磁盘镜像，可承受单块磁盘故障，适合一般 Gateway 部署。
- **RAID 10：** 兼顾冗余和性能，适合高吞吐量部署。
- **RAID 5/6：** 可选，需根据写入负载和重建风险选择。

**RAID 不是备份**，不能防止误删除、勒索软件、文件系统损坏或整台服务器故障；客户仍应部署异地同步或定期同步任务。

#### 6.6.3 StorageSyncWorker（定时同步）

独立 Worker，不混在普通 DICOM 转发 Worker 中。默认配置：

| 配置项 | 默认/建议值 |
|---|---|
| 是否启用 | 默认关闭 |
| 执行窗口 | 每天 03:00–06:00（Gateway 所在服务器本地时区） |
| 窗口结束行为 | 停止启动新任务；当前文件完成或安全中断，下次窗口续传/重试 |
| 目标位置 | 客户指定的远程服务器/NAS |
| 同步对象 | 已完成接收、已完成转发且达到归档条件的对象 |
| 传输方式 | 可配置，支持安全文件传输 |
| 失败处理 | 保留本地文件，记录错误，后续重试 |
| 中断恢复 | 支持续传或重新校验 |

远程存储方式分阶段：V1.0/V1.1 先实现 SMB/NFS 共享目录或 SFTP 中的一种（不要求一次支持所有）；S3 兼容对象存储为 P2，V1.2。

**同步流程：**

1. 扫描待归档数据：查询已完成接收、已完成转发且达到归档条件的对象。
2. 检查远程存储：路径、权限、容量和连接状态。
3. 分块传输文件，支持失败重试。
4. 远端完整性校验：比较文件大小和 SHA-256。
5. 确认归档成功：写入归档元数据（ArchiveCopies/对象归档状态），标记远程副本有效。
6. 本地空间回收：只有符合清理策略且远端副本已确认有效的文件才允许删除。

**最重要的规则：远端同步成功并校验通过之前，绝对不能删除本地唯一副本。**

#### 6.6.4 本地保留策略（默认 90 天，可配置）

| 数据状态 | 本地处理 |
|---|---|
| 接收未完成 | 禁止清理 |
| 待转发 | 禁止清理 |
| 转发失败 | 禁止清理 |
| 已转发，未达到保留期限 | 保留 |
| 已超过保留期限，未归档 | 保留 |
| 已超过保留期限，远程副本已验证 | 允许清理 |
| 已超过保留期限，归档失败 | 保留并告警 |

**是否允许“不启用远程归档但启用 90 天自动清理”：** 默认不允许。没有远程副本时自动删除可能造成永久性数据丢失；客户可通过明确的配置项与二次确认启用该模式，系统必须提示数据不可恢复风险，并在审计中记录。

CleanupWorker 必须先持久化清理记录，再删除本地文件；删除失败、状态不一致、校验不符时不得删除。

#### 6.6.5 归档恢复

- 根据 StudyInstanceUID（及 SeriesInstanceUID）查询归档记录与远程文件位置。
- 将指定 Study 或 Series 恢复到本地 Spool，校验完整性（大小、SHA-256）。
- 恢复完成后重新进入正常的本地文件与转发管理流程。
- 恢复操作必须审计。

#### 6.6.6 存储功能优先级

| 功能 | 优先级 | 版本建议 |
|---|---|---|
| 本地磁盘监控与接收保护 | P0 | V1.0 |
| RAID 部署建议和磁盘容量配置文档 | P1 | V1.0 |
| 本地 90 天保留策略（受保护清理） | P1 | V1.0 |
| 定时同步到远程服务器 | P1 | V1.1 |
| SHA-256 远端完整性验证 | P1 | V1.1 |
| 同步成功后自动清理本地数据 | P1 | V1.1 |
| 远程归档数据恢复 | P1 | V1.1 |
| S3 兼容对象存储 | P2 | V1.2 |
| 多级冷存储管理 | P2 | V2.0 |

### 6.7 数据模型与状态机

#### 6.7.1 核心实体

| 实体 | 主要字段 | 说明 |
|---|---|---|
| `dicom_node` | id, name, ae_title, host, port, role, enabled | 本地或远端 DICOM 节点 |
| `route_rule` | id, priority, conditions, destination_ids, enabled | 路由规则 |
| `dicom_object` | id, sop_instance_uid, sop_class_uid, study_uid, series_uid, modality, file_path, size, checksum | 接收对象索引 |
| `transfer_job` | id, object_id, destination_id, status, attempts, next_retry_at | 单个目标的传输任务 |
| `transfer_attempt` | id, job_id, started_at, ended_at, result, error_code, error_message | 发送尝试历史 |
| `audit_event` | id, actor, action, resource, timestamp, outcome | 管理和关键操作审计 |
| `system_setting` | key, value, updated_at | 非秘密系统设置 |
| `storage_volume` | id, path, kind(local/remote), protocol, capacity, free_bytes, status, last_checked_at | 本地和远程存储位置及容量快照 |
| `storage_object` | id, object_id, local_path, local_size, checksum_algorithm, checksum_value, local_storage_status, archive_status, local_created_at, archive_verified_at, local_deleted_at | DICOM 文件本地/归档状态 |
| `archive_job` | id, status, window, started_at, finished_at | 归档同步任务批次 |
| `archive_attempt` | id, archive_job_id, object_id, started_at, ended_at, result, error_message | 每次同步尝试和错误记录 |
| `archive_copy` | id, object_id, volume_id, remote_path, size, checksum, status, verified_at | 每个对象的远程副本状态 |
| `cleanup_job` | id, started_at, finished_at, deleted_count, status | 本地空间回收任务 |
| `storage_policy` | id, retention_days, sync_window_start, sync_window_end, cleanup_enabled, allow_cleanup_without_archive | 保留期限、同步窗口与清理规则 |

`storage_object` 必备状态字段：`LocalStorageStatus`、`ArchiveStatus`、`LocalCreatedAt`、`ArchiveVerifiedAt`、`LocalDeletedAt`、`ChecksumAlgorithm`、`ChecksumValue`，以准确判断文件是否可安全清理。

敏感配置（密码、私钥、共享密钥）不能以明文写入普通配置表或日志，使用操作系统 Secret Store、受限权限文件或部署环境 Secret 注入。

#### 6.7.2 传输任务状态

```mermaid
stateDiagram-v2
    [*] --> PENDING
    PENDING --> IN_PROGRESS
    IN_PROGRESS --> DELIVERED
    IN_PROGRESS --> RETRY_WAIT: transient error
    IN_PROGRESS --> FAILED: permanent error
    IN_PROGRESS --> UNKNOWN: outcome uncertain
    RETRY_WAIT --> IN_PROGRESS
    UNKNOWN --> RETRY_WAIT: retry policy
    PENDING --> CANCELLED
    RETRY_WAIT --> CANCELLED
    FAILED --> PENDING: manual retry
    DELIVERED --> [*]
```

状态变更必须通过统一的状态迁移服务完成，不能在多个模块中随意更新状态字符串。

#### 6.7.3 文件存储布局

按对象 UID 的哈希分片组织文件，不使用患者姓名或患者 ID 作为目录名：

```text
data/
  spool/
    incoming/          # 接收临时写入
    objects/           # 正式对象文件（哈希分片）
      ab/cd/<object-id>.dcm
    quarantine/        # 校验失败或孤儿文件隔离
    temp/
    restore/           # 归档恢复临时区
  logs/
  backups/
```

要求：

- 原始文件名不能直接信任；路径由 Gateway 生成，防止路径穿越。
- 写入临时文件后执行 flush/fsync，再原子 rename。
- 计算 SHA-256 用于完整性检查；不要把哈希当作临床对象唯一标识。
- 清理策略受保护，不允许清理仍有未完成任务引用的对象。

---

## 7. 管理 API 与管理界面

### 7.1 最小 API 范围

| 方法 | 路径 | 用途 |
|---|---|---|
| GET | `/api/v1/health` | 健康检查 |
| GET/POST | `/api/v1/nodes` | 查询/创建节点 |
| GET/PATCH/DELETE | `/api/v1/nodes/{id}` | 节点管理 |
| POST | `/api/v1/nodes/{id}/echo` | 对远端执行 C-ECHO |
| GET/POST | `/api/v1/routes` | 查询/创建路由规则 |
| PATCH/DELETE | `/api/v1/routes/{id}` | 修改/删除规则 |
| GET | `/api/v1/objects` | 查询接收对象（含本地/归档状态） |
| GET | `/api/v1/jobs` | 查询传输任务 |
| GET | `/api/v1/jobs/{id}` | 查询任务详情 |
| POST | `/api/v1/jobs/{id}/retry` | 人工重试 |
| POST | `/api/v1/jobs/{id}/cancel` | 取消尚未发送的任务 |
| GET | `/api/v1/storage/status` | 存储容量、保护状态（Normal/Warning/Critical/Recovery）、预留情况 |
| GET | `/api/v1/storage/events` | 存储保护状态变化与拒绝事件 |
| GET/PUT | `/api/v1/storage/policies` | 保留期限、同步窗口、清理策略 |
| GET | `/api/v1/archive/jobs` | 归档同步任务与尝试记录 |
| POST | `/api/v1/archive/jobs/{id}/retry` | 人工触发同步重试（受窗口策略约束） |
| GET | `/api/v1/archive/copies/{sopInstanceUid}` | 查询对象远程副本与校验状态 |
| POST | `/api/v1/archive/restore` | 按 StudyInstanceUID / SeriesInstanceUID 恢复归档 |
| GET | `/api/v1/cleanup/jobs` | 清理任务与清理记录 |
| GET | `/api/v1/metrics` | 指标（按部署策略保护） |
| GET | `/api/v1/audit-events` | 审计查询 |

所有写操作应有输入校验、认证、授权、审计和错误响应规范。管理 API 默认不暴露到公网。

### 7.2 管理界面页面

1. Dashboard：Gateway 状态、存储保护状态、队列积压、发送成功率、磁盘空间与趋势。
2. DICOM Nodes：本地 AE、远端 AE、连接测试。
3. Routing Rules：规则、优先级、目标。
4. Transfers：任务列表、筛选、详情、重试。
5. Objects：对象元数据、来源、本地存储状态、归档状态。
6. Storage & Archive：容量保护事件、预留与磁盘趋势、保留策略、同步任务、归档恢复。
7. Logs & Audit：错误日志和操作记录。
8. Settings：监听端口、Spool 路径、并发、重试策略、存储阈值。
9. License：授权状态、节点标识、有效期和离线激活流程（如已启用）。

---

## 8. 安全、隐私与医疗数据保护

Gateway 处理可能包含 PHI/PII 的 DICOM 数据，安全能力从第一版设计而不是上线后补救。

### 8.1 最低安全要求

- 管理 API 必须认证；管理员和只读角色权限分离。
- 默认仅监听 localhost 或受控管理网卡；DICOM Listener 暴露范围由部署者明确配置。
- DICOM 网络部署在受控网络、VPN 或专用网络中；支持 TLS 的场景明确证书验证、信任链与轮换流程。
- 配置文件、数据库、Spool、备份和日志使用最小文件系统权限；远程归档凭据不落明文、不进日志。
- 日志不得记录患者姓名、患者 ID、完整 DICOM Dataset、Pixel Data、认证令牌或私钥。
- 防止 API 越权、路径穿越、任意文件读取、注入和拒绝服务。
- 对 Association 数、对象大小、并发、超时和磁盘使用设置上限。
- 不在公开 GitHub 仓库提交真实患者数据、客户配置、证书、私钥、数据库、日志或备份。
- 恢复、清理、策略变更、同步目标变更等存储管理操作必须审计。

### 8.2 GitHub 公共仓库规则

公开仓库只放源代码、文档与架构图、自动化测试、合成 DICOM 测试样本（或经审查的公开测试数据及许可证说明）、`.env.example` 与无秘密配置模板、Dockerfile/CI/部署模板。必须包含 `.gitignore`、`.env.example`、`SECURITY.md`、`LICENSE`、`CONTRIBUTING.md`、`README.md`。启用 Secret Scanning、Dependabot 和分支保护。

---

## 9. 功能测试与验证策略

五项基础能力不再作为开发前 Spike，而是以自动化测试作为持续质量门槛：C-ECHO、C-STORE SCP/SCU、PostgreSQL 持久化、DCMTK 双向互通必须在对应里程碑的 CI 中自动验证。

### 9.1 测试层次

| 测试层 | 测试内容 | 工具/方法 |
|---|---|---|
| 单元测试 | 路由规则、状态机、重试策略、容量保护判定、预留算法、配置校验 | xUnit |
| DICOM 单元测试 | UID、Dataset、SOP Class、Transfer Syntax 处理 | fo-dicom + 合成样本 |
| 协议集成测试 | C-ECHO、C-STORE SCP/SCU、Association 协商、拒绝状态码 | fo-dicom + DCMTK |
| 数据库集成测试 | EF Core 迁移、任务仓储、并发领取、状态迁移 | Testcontainers PostgreSQL |
| 端到端测试 | Sender → Gateway → Destination | DCMTK 双端 |
| 故障注入 | 断网、目标宕机、磁盘不足/写满、进程终止、数据库异常、同步中断 | 测试脚本/容器/可配置小容量卷 |
| 存储保护测试 | 阈值触发、并发预留超额、滞回恢复、拒绝期间无虚假成功 | 自动化 |
| 生命周期测试 | 保留期评估、清理保护、同步校验、断点后重试、归档恢复 | 自动化 + 本地远端目录 |
| 性能测试 | 并发 Association、吞吐、队列积压和恢复时间 | 可重复基准测试 |
| 安全测试 | 认证、权限、输入边界、日志泄露、端口暴露 | 自动化与人工审查 |
| 部署测试 | 安装、升级、回滚、备份和恢复 | 干净环境验收 |
| 兼容性测试 | 不同厂商/版本 DICOM 节点 | 试点互操作矩阵 |

### 9.2 必须通过的功能用例

| ID | 场景 | 预期结果 |
|---|---|---|
| DICOM-001 | Sender 执行 C-ECHO | 返回正确成功状态 |
| DICOM-002 | 合法对象 C-STORE 到 Gateway | 成功响应，文件已持久化 |
| DICOM-003 | 不支持的 SOP Class | 按协商和协议规则拒绝，不伪装成功 |
| DICOM-004 | 不支持的 Transfer Syntax | 明确协商失败或按已验证策略处理 |
| DICOM-005 | 多个对象连续发送 | 每个对象均有独立结果和记录 |
| STO-001 | 磁盘剩余低于 Critical（百分比或绝对容量任一触发） | C-STORE 返回 Failure（如 Out of Resources），不落盘、不记录成功 |
| STO-002 | 磁盘处于 Warning | 正常接收，产生告警并可通过 API 查询 |
| STO-003 | 剩余空间仅够一部分并发请求 | 原子预留保证不超额，超出部分明确拒绝 |
| STO-004 | 接收失败/取消后预留释放 | 预留计数归零，后续请求可正常预留 |
| STO-005 | 空间恢复但未达恢复阈值 | 保持 Critical；达到恢复阈值后自动恢复接收（滞回） |
| STO-006 | 磁盘写满发生在接收中途 | 分块写入检测失败、清理临时文件、返回 Failure、释放预留 |
| STO-007 | 落盘成功但数据库提交失败 | 不返回成功，状态可恢复/隔离，不静默丢弃 |
| ROUTE-001 | 匹配单条路由规则 | 任务进入指定目标队列 |
| ROUTE-002 | 多规则冲突 | 按明确优先级决策并记录 |
| ROUTE-003 | 无匹配规则 | 进入配置定义的无路由状态，不丢弃 |
| SEND-001 | 目标可用 | C-STORE 成功，任务标记 DELIVERED |
| SEND-002 | 目标暂时不可用 | 任务进入 RETRY_WAIT |
| SEND-003 | 目标恢复 | 任务按策略自动重试并完成 |
| SEND-004 | 人工重试失败任务 | 生成新的尝试记录 |
| REC-001 | 发送过程中 Gateway 进程被终止 | 重启后任务可恢复 |
| REC-002 | 文件写入后、数据库提交前进程终止 | 启动扫描发现孤儿文件并按策略恢复/隔离 |
| REC-003 | 数据库有记录但对象文件缺失 | 标记存储异常并告警，不伪造成功 |
| REC-004 | 进程重启后容量保护状态重建 | 首次采样确定状态，Critical 时拒绝新接收 |
| LIFE-001 | 未达保留期限 | 禁止清理 |
| LIFE-002 | 超过保留期限但转发未完成/失败 | 禁止清理 |
| LIFE-003 | 超过保留期限且远端副本 SHA-256 校验通过 | 先持久化清理记录，再删除本地文件 |
| LIFE-004 | 远端校验失败或中断 | 保留本地文件、告警、下个窗口重试 |
| LIFE-005 | 未启用远程归档且未显式确认允许清理 | 禁止自动清理 |
| LIFE-006 | 同步窗口 06:00 结束 | 不启动新任务，当前文件安全完成/中断 |
| LIFE-007 | 按 StudyInstanceUID 恢复归档 | 恢复文件完整性校验通过并进入正常管理流程 |
| INT-001 | Gateway 转发前后比较对象 | 文件字节或规定范围内的数据一致 |
| SEC-001 | 未认证访问管理 API | 拒绝访问 |
| SEC-002 | 普通只读用户尝试修改路由/策略 | 拒绝并记录审计 |
| SEC-003 | 日志检查 PHI 和秘密 | 不出现不应记录的敏感内容 |
| OPS-001 | 备份后在干净环境恢复 | 配置、任务索引和对象可恢复 |
| OPS-002 | 升级数据库 Schema | 迁移成功，失败时有回滚/恢复说明 |

### 9.3 数据完整性验证

对每个测试对象至少比较：SOP Instance UID、SOP Class UID、Study/Series Instance UID、Transfer Syntax UID、文件大小、SHA-256、Pixel Data（若承诺不修改对象）。V1.0 优先原始 DICOM 文件无损存储与转发；若未来增加转码或脱敏，必须建立独立变换流水线、审计和像素/元数据验证，不可混入基础转发逻辑。

### 9.4 性能验证方法

定义可重复基准环境（CPU、内存、磁盘型号与文件系统、网络、对象大小分布、并发 Association 数、同时目标数），记录接收对象/秒、接收 MB/s、端到端延迟 P50/P95/P99、队列积压与清空时间、资源占用、失败率与重试率。性能门槛在第一轮基准测试后设定并随版本回归，不用合成小文件结果推断临床环境表现。

---

## 10. 开发里程碑与产出物

以下按一名开发者、以可运行软件为目标规划。里程碑顺序：**工程初始化 → DICOM 通信 → 可靠接收 → 持久化队列与路由 → 管理运维 → 远程归档 → 客户试用 → V1.0 发布**。时间估算不是承诺；每个里程碑必须产出可验证的代码、测试、部署物与文档。

### M0 — 项目初始化与基础工程建设

**目标：** 建立 .NET 10 解决方案、模块化架构、开发与 CI 基础设施，并完成第一个端到端 DICOM 接收与转发闭环的工程骨架。

**任务：**

- 创建 .NET 10 Solution，划分模块化架构（Core / Dicom / Storage / Jobs / Routing / Delivery / Api / Worker / Infrastructure）。
- 建立 API Host 与 Worker Host 两个宿主。
- 配置 PostgreSQL、EF Core、Npgsql 与首个迁移。
- 集成 fo-dicom 并锁定版本。
- 建立 Docker 开发环境（PostgreSQL + Gateway 容器）。
- 配置 GitHub Actions：构建、测试、静态检查、代码质量门槛。
- 实现最小端到端闭环：C-STORE 接收 → 落盘 → 路由任务 → C-STORE 转发。

**交付物：** 解决方案与模块骨架代码；初始数据库迁移；Docker Compose 开发环境；CI 工作流；最小闭环集成测试报告（DCMTK 双端，含 UID/大小/SHA-256 核对）；`.env.example`、README、CONTRIBUTING、SECURITY、LICENSE。

**验收标准：** CI 自动构建并执行全部测试；Linux/Docker 一键启动开发环境；DCMTK 能向 Gateway 发送对象并由 Gateway 转发至 DCMTK 目标，对象哈希一致；配置、日志、错误码规范文档化。

### M1 — DICOM 通信

**目标：** 完成完整可用的 DICOM 通信基础能力。

**任务：** 本地 AE 配置；远端节点注册；C-ECHO SCP/SCU；C-STORE SCP/SCU；Association 协商、超时、并发与资源限制；SOP Class / Transfer Syntax 支持矩阵；拒绝与失败状态码映射；结构化日志。

**交付物：** `Dicom.Communication`、`Nodes.Registry` 模块；节点配置与校验 API（基础）；DICOM 支持矩阵文档；协议集成测试报告（fo-dicom + DCMTK 双向，含不支持 SOP Class / Transfer Syntax 用例）；部署包（Docker 镜像）。

**验收标准：** 独立 DICOM 工具可完成 C-ECHO、C-STORE 双向；不支持的 Presentation Context 有明确结果；任何异常路径均无虚假成功响应。

### M2 — 可靠接收与存储容量保护

**目标：** 实现 Spool 持久化、容量保护（P0 强制约束）与本地保留清理基础。

**任务：** Spool 目录与原子写入；临时文件/隔离区/启动扫描；DICOM 元数据提取与 SHA-256；对象数据库记录（`dicom_object`、`storage_volume`、`storage_object` 等）；**StorageMonitorService**；**Admission Control 原子预留与核销**；C-STORE 拒绝状态码与发送端识别验证；Normal/Warning/Critical/Recovery 滞回状态机；存储保护事件日志与 API；保留策略评估与受保护清理（CleanupWorker）。

**交付物：** `Storage.Spool`、`Storage.CapacityProtection`、`Ingestion.Validator`、`Lifecycle.Retention` 模块；EF Core 存储相关实体迁移；存储状态/事件/策略/清理任务 API；存储保护与故障注入测试报告（STO-001~007、REC-001~004、LIFE-001~005）；RAID 部署与容量规划文档；更新后的 docker-compose 与部署包。

**验收标准：** 空间不足时 C-STORE 明确返回 Failure 且无成功记录；并发预留不超额；失败/取消释放预留；滞回恢复正确；成功响应严格建立在持久化与数据库提交之上；探测用例中 DCMTK storescu 能正确识别拒绝结果。

### M3 — 持久化队列与路由转发

**目标：** 完成持久化任务引擎、规则路由与可靠转发。

**任务：** `transfer_job`/`transfer_attempt` 状态机与统一状态迁移服务；Queue Scheduler 原子领取；Delivery Worker（C-STORE SCU）；错误分类（可恢复/永久/UNKNOWN）；指数退避、抖动、最大尝试、Dead Letter；人工重试/暂停/恢复；崩溃恢复与启动 reconciliation；Routing Engine（来源 AE、SOP Class、Modality、Study Description、目标、默认规则）；多目标独立任务；`NO_ROUTE` 处理；路由决策日志与审计。

**交付物：** `Data.Persistence`、`Routing.Engine`、`Delivery.Worker` 模块；任务与路由实体迁移；任务查询/重试/取消 API；端到端与可靠性测试报告（ROUTE-001~003、SEND-001~004、REC-001~003、INT-001）；路由规则与运维文档；部署包。

**验收标准：** 目标离线任务不丢失且恢复后自动完成；进程终止重启后任务可恢复；单规则、多规则冲突、无匹配、多目标部分失败用例全部通过；路由变更不静默篡改历史记录。

### M4 — 管理运维与可观测性

**目标：** 让管理员可配置、观察和运维 Gateway。

**任务：** API 认证、角色权限与审计；节点、路由、对象、任务、存储 API 完整化；Dashboard 等管理界面；指标（队列、成功率、延迟、磁盘容量与趋势、预留）；健康检查与告警；TLS 支持（DICOM TLS / 管理 HTTPS）；配置导入导出；备份恢复；Linux systemd 部署方案；License 本地验签（分阶段）。

**交付物：** `Management.Api`、`Auth`、`Admin.UI`、`Observability`、`Security.Tls`、`Backup.Restore`、`Diagnostics` 模块；API 文档（OpenAPI）；管理界面构建产物；安全与可观测性测试报告（SEC-001~003、OPS-001~002）；Linux 原生部署包、systemd 单元、升级/回滚/备份恢复文档。

**验收标准：** 未认证用户不能访问管理接口；只读角色不能写操作；关键操作可审计；UI 与数据库状态一致；干净机器按文档完成部署、备份与恢复演练；无已知高危安全问题。

### M5 — 存储生命周期与远程归档（V1.0 本地策略 → V1.1 完整交付）

**目标：** 交付可选的远程同步、远端完整性验证、同步后自动清理与归档恢复。

**任务：** `StorageSyncWorker` 独立服务与默认关闭开关；03:00–06:00 本地时区窗口与 06:00 优雅停止；SMB/NFS 或 SFTP 之一（先实现一种）；`archive_job`/`archive_attempt`/`archive_copy` 实体与迁移；分块传输与失败重试；远端大小 + SHA-256 校验；仅在验证通过后更新归档状态；清理与归档状态联动；按 Study/Series 归档恢复与完整性校验；归档/恢复 API 与 UI；存储生命周期文档。

**交付物：** `Lifecycle.Sync` 模块；归档相关实体迁移；归档任务、副本查询、恢复 API；生命周期测试报告（LIFE-003/004/006/007）；同步与恢复运维文档、远程存储配置文档。

**验收标准：** 远端校验通过前绝不删除本地唯一副本；校验失败或中断保留本地并告警；窗口结束安全停止当前文件；恢复的 Study/Series 完整性一致并可重新进入转发流程；默认配置下同步不启用、无归档不自动清理。

### M6 — 客户试用

**目标：** 用真实但经客户授权的环境验证互操作、稳定性与运维体验。

**任务：** 与至少两种独立 DICOM 实现及试用客户 PACS/设备互通；建立客户兼容性矩阵；长时间稳定性测试（持续接收、排队、转发、同步）；验证断网、目标故障、Gateway 重启、磁盘空间不足、远程同步失败等场景；验证部署体验（Linux/Windows/Docker）；收集产品可用性与运维反馈。

**交付物：** 兼容性矩阵；长时间稳定性与故障演练报告；试用反馈与缺陷清单；安装、运维、故障排查和隐私安全文档；修复后的候选部署包。

**验收标准：** 所有 P0 测试通过；无未解决的 Critical/High 缺陷；试用中无静默数据丢失与虚假成功；客户明确批准试用数据和网络使用方式；已知限制书面披露。

### M7 — V1.0 发布

**目标：** 根据试用反馈修复问题，形成稳定可发布版本。

**任务：** 修复阻断性缺陷；冻结配置与 API 契约；整理发布说明与版本迁移指南；最终安全审查与依赖漏洞扫描；发布镜像与安装包；归档发布文档。

**交付物：** V1.0 发布包（Docker 镜像、Linux 原生包）；发布说明与已知限制清单；完整测试与性能基准报告；部署/升级/备份恢复/容量规划文档；V1.1 规划基线。

**验收标准：** 第 15 节发布准入标准全部满足；可在干净环境按文档完成安装、升级、回滚与恢复。

---

## 11. 版本路线图

| 版本 | 主要目标 | 交付内容 |
|---|---|---|
| 0.1 | Connectivity MVP | .NET 10 工程基线、C-ECHO、C-STORE SCP/SCU、首个端到端闭环 |
| 0.2 | Durable Ingestion & Protection | Spool、PostgreSQL 持久化、存储容量保护与预留、本地保留策略 |
| 0.3 | Reliable Transfer & Routing | 任务队列、重试恢复、规则路由、多目标 |
| 0.4 | Management & Ops | API、管理 UI、审计、指标、部署、备份恢复 |
| 0.9 | Trial Candidate | 客户试用、兼容性、稳定性与故障验证 |
| 1.0 | First Production Release | 稳定版核心产品（含存储容量保护与本地保留策略） |
| 1.1 | Archive Lifecycle | 定时远程同步、远端 SHA-256 校验、同步后自动清理、归档恢复 |
| 1.2 | Object Storage | S3 兼容对象存储、跨平台部署完善 |
| 2.0 | Cold Archive | 多级冷存储管理 |

版本号表示交付范围，不代表临床认证或法规合规状态。

---

## 12. 建议的代码仓库结构

```text
ImagingFlowGateway.sln
├── README.md / LICENSE / SECURITY.md / CONTRIBUTING.md / .gitignore / .env.example
├── Directory.Build.props / .editorconfig
├── docs/
│   ├── architecture/            # 架构图（与本文件同步）
│   ├── dicom-support-matrix.md
│   ├── storage-capacity-protection.md
│   ├── storage-lifecycle.md
│   ├── deployment.md / security.md / operations.md / troubleshooting.md / test-plan.md
├── src/
│   ├── ImagingFlow.Gateway.ApiHost/
│   ├── ImagingFlow.Gateway.WorkerHost/
│   └── ImagingFlow.Gateway.Modules/
│       ├── Core/                # 配置、生命周期、共享抽象
│       ├── Dicom/               # associations / verification / storage_scp / storage_scu
│       ├── Ingestion/
│       ├── Storage/             # spool / capacity_protection / reservation
│       ├── Persistence/         # EF Core DbContext、迁移、仓储
│       ├── Jobs/
│       ├── Routing/
│       ├── Delivery/
│       ├── Nodes/
│       ├── Lifecycle/           # retention / cleanup / sync / restore
│       ├── Api/                 # management api、auth、audit
│       ├── Observability/       # logging / metrics / health
│       ├── Security/
│       ├── Licensing/
│       └── Diagnostics/
├── tests/
│   ├── UnitTests/
│   ├── IntegrationTests/        # Testcontainers PostgreSQL + DCMTK/fo-dicom 互操作
│   ├── E2ETests/
│   ├── ReliabilityTests/        # 磁盘满、进程终止、并发预留、同步中断
│   ├── SecurityTests/
│   └── Fixtures/                # 合成 DICOM 样本
├── deployment/
│   ├── docker/
│   ├── systemd/
│   └── examples/
└── scripts/
    ├── dev/ / test/ / diagnostics/
```

保持 DICOM 协议、业务流程、持久化、存储保护、API 和部署职责分离。

---

## 13. 工作流与代码质量门槛

### 13.1 分支策略

- `main`：始终保持可构建、可测试。
- `feature/<name>`、`fix/<name>`：短生命周期分支。
- `release/vX.Y.Z`：发布准备。
- 每个里程碑使用 Git tag 标记，例如 `v0.1.0-connectivity-mvp`。

### 13.2 每个 Pull Request 必须满足

- 自动化测试通过（含相关协议与存储保护测试）。
- `dotnet build` 无警告、分析器与格式检查通过。
- 新功能有正常与失败路径测试。
- DICOM 行为变化更新支持矩阵；配置变化更新示例文档。
- 不包含患者数据、密钥、证书或真实环境配置。
- 对持久化、路由、重试、权限、存储保护与清理逻辑的变化说明失败场景。
- 不以注释或 TODO 代替未完成的关键功能。

### 13.3 Definition of Done

代码合并主分支；自动化测试覆盖正常和失败路径；日志与错误状态可解释；文档已更新；回归测试通过；无未处理的高危安全问题；已在目标部署方式下验证。

---

## 14. 关键风险与应对

| 风险 | 影响 | 应对措施 |
|---|---|---|
| DICOM 厂商实现差异 | 互操作失败 | 客户试用建立真实设备/软件兼容性矩阵 |
| 接收成功但未持久化 | 数据丢失 | 先落盘并提交数据库再返回成功；状态机 + reconciliation |
| 磁盘耗尽导致静默丢失 | 不可接受的数据丢失 | 容量保护 P0：绝对+百分比双阈值、实时检查、原子预留、明确拒绝、滞回恢复 |
| 并发接收超额占用 | 磁盘被瞬间写满 | Admission Control 原子预留、分块写入持续检查、失败释放 |
| 目标端结果未知 | 重复发送或状态不定 | 至少一次语义、UID 追踪、UNKNOWN 状态 |
| 远端同步失败或校验不符就清理 | 永久数据丢失 | 校验通过前绝不删除；清理记录先持久化；无归档默认禁止清理 |
| 客户误用 RAID 0 或不理解 RAID≠备份 | 磁盘故障丢数据 | 部署文档明确 RAID 1/10 建议与异机同步必要性 |
| 大对象或高并发资源耗尽 | 服务不稳定 | 对象大小、Association、并发和超时限制 |
| 归档目标不可达长期积压 | 本地空间持续增长 | 同盘容量保护兜底拒绝新数据并告警；同步失败告警 |
| DICOM 数据含 PHI | 隐私泄露 | 最小化日志、访问控制、保留策略、远程传输安全协议 |
| 公共仓库误提交敏感数据 | 严重泄露 | Secret Scanning、提交前检查、测试数据治理 |
| 功能范围膨胀 | 延迟发布 | 严格遵守 V1.0 范围与优先级表 |
| 过早承诺性能 | 商业信誉风险 | 以公开、可复现基准数据为准 |

---

## 15. V1.0 发布准入标准

- [ ] DICOM C-ECHO 和 C-STORE 收发测试通过，SOP Class/Transfer Syntax 支持矩阵公开准确。
- [ ] 存储容量保护全部 MUST 约束验证通过：阈值拒绝、并发预留、滞回恢复、事件日志与 API 暴露。
- [ ] 对象持久化与数据完整性与数据库提交关系验证通过（无虚假成功）。
- [ ] 目标离线、进程退出、机器重启、磁盘不足/写满场景验证通过。
- [ ] 路由规则和多目标行为测试通过。
- [ ] 本地保留策略与受保护清理验证通过：默认无归档不自动清理，清理记录先持久化。
- [ ] 管理接口有认证、授权和审计；日志不泄露不必要 PHI 或秘密。
- [ ] 安装、升级、备份、恢复和回滚文档可执行，并含 RAID 1/10 部署与容量规划说明。
- [ ] 通过至少两种独立 DICOM 实现的互操作测试及客户试用。
- [ ] 没有未解决的 Critical/High 缺陷。
- [ ] 性能测试方法、环境和结果可复现；已知限制明确披露。

V1.0 不是“所有医院、所有厂商、所有 DICOM 对象都兼容”的承诺，产品支持范围由测试证据定义。

---

## 16. 开发启动时的第一条原则

**先完成一个可验证的端到端闭环，并把存储容量保护内建其中：**

```text
DCMTK Sender
    → ImagingFlow Gateway Storage SCP（容量检查 + 预留 → 明确拒绝或接收）
    → Durable Spool（分块写入 + fsync + 原子 rename + SHA-256）
    → PostgreSQL（对象 PERSISTED + 路由任务提交后返回成功）
    → Routing / Worker
    → ImagingFlow Gateway Storage SCU
    → DCMTK Destination
    → UID + File Hash + Transfer Result Verification
```

这个闭环可靠后，再增加管理界面、授权、安装包、远程归档和商业化能力。

**医学影像基础设施最重要的不是节省了多少磁盘空间或做了多少功能，而是任何时候都能清楚回答：数据在哪里、是否完整、能否恢复、为什么被删除。明确拒绝接收，远远好于虚假成功。**
