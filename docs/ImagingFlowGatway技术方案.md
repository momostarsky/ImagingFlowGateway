# ImagingFlow Gateway 技术架构与开发实施计划

**文档版本：** V2.2  
**规划定位：** 面向医院真实环境试点的 DICOM Edge Gateway，具备本地存储保护与存储生命周期管理能力  
**产品名称：** ImagingFlow Edge Gateway（含模块 ImagingFlow Storage Lifecycle Management 与 ImagingFlow Research Data Export）  
**文档状态：** 开发基线（Implementation Baseline）  
**适用对象：** 产品开发者、代码审查者、测试人员及早期试点客户  
**修订说明：** V2.0 基于 V1.0 技术方案与架构评审意见重构（.NET 10 + fo-dicom + PostgreSQL、取消前置 Spike、P0 存储容量保护、存储生命周期与归档管理、Research Data Export、里程碑与验收标准）。V2.1 吸收海外医疗市场合规要求与工程复核意见：细化 HIPAA Safe Harbor + PS3.15 脱敏规则矩阵、必查泄露点与独立 Fail-Closed 校验器；定义 `manifest.csv` 与 `deidentification-report.json` 标准格式；明确日期偏移模式不属于 HIPAA Safe Harbor 及禁止绝对合规宣称；明确 C-STORE 无预知大小下的增量预留与 0xA700 阶段行为；补充老旧传输语法兼容、TLS/mTLS、路由安全约束、诊断包脱敏与 License 授权边界；修正 M2/M5 清理边界并拆分 M4B 安全与诊断里程碑；补充面向海外市场的 Docker-first 交付、英文文档、演示沙盒与开放核心授权边界。V2.2 确定管理界面技术选型：放弃 React + TypeScript 前后端分离，改为 ASP.NET Core Razor Pages（服务端渲染）+ HTMX + Alpine.js + Tailwind CSS，Cookie 认证，无 Node.js/npm 构建链，全部纳入单一 .NET 解决方案。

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
6. 通过受控匿名化与批量筛选导出，为 AI 科研提供安全可追溯的数据供给。
7. 与现有 PACS 并存，不要求客户替换 PACS。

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
- **面向 AI 科研的批量数据筛选、受控匿名化与导出（V1.0，见 6.8）。**
- Web 管理 API 和管理界面、日志、指标、审计及健康检查。
- 配置备份、恢复与安全部署说明。
- License 本地验证接口及授权状态展示（可分阶段交付）。

**ImagingFlow Storage Lifecycle Management（可选高级模块，架构预留）：**

1. Local Storage Protection：本地磁盘容量保护与接收准入控制（V1.0）。
2. Scheduled Storage Synchronization：凌晨窗口定时远程同步（V1.1）。
3. Retention & Automatic Cleanup：数据保留与自动清理（本地保留 V1.0；同步后自动清理 V1.1）。
4. Cold Archive & Restore：冷存储与历史数据恢复（恢复 V1.1；多级冷存储 V2.0）。

**ImagingFlow Research Data Export（面向 AI 科研的数据服务，V1.0 必须交付）：**

1. Batch Filtering：按检查日期、模态、SOP Class、来源 AE、UID 集合、传输/归档状态等条件批量筛选，支持预览与选择冻结。
2. De-identification：以 DICOM PS3.15 Basic Application Level Confidentiality Profile 与 HIPAA Safe Harbor 18 类标识映射为基线，采用 Strict by Default / Recursive / Fail-Closed 原则，在独立副本上执行，不修改原始对象。
3. Export & Manifest：导出为独立科研数据包（DICOM 目录/可选 ZIP），生成标准 `manifest.csv` 与 `deidentification-report.json`，并由独立校验器回读磁盘文件做逆向审计。

### 1.3 版本边界

V1.0 必须交付：1.2 节核心产品中的全部能力，其中存储容量保护为强制项；数据模型需提前包含存储生命周期与科研导出相关实体，避免后续迁移破坏结构。

V1.0 暂不纳入（或其能力明确后置）：

- 完整 PACS、诊断阅片器或 RIS。
- S3 兼容对象存储与多级冷存储管理（P2，V1.2/V2.0）。
- 定时远程同步与归档恢复的完整交付（P1，V1.1；可于 V1.0 试用期并行开发）。
- 多节点集群、跨区域高可用和自动故障切换。
- 自动影像诊断、AI 推理或临床决策。
- 除 6.8 节受控匿名化流水线之外的任意 DICOM 修改、压缩或转码（匿名化只在独立导出副本上执行，不修改 Spool 原始对象）。
- 复杂的 HL7 v2/FHIR 工作流引擎。

**范围原则：** V1.0 首先保证 DICOM 接收、存储保护、持久化、转发、恢复和可观测性。不要为了功能数量牺牲数据完整性。

### 1.4 产品边界与产品矩阵

DICOMweb 服务不属于 Edge Gateway 的产品范围，而是由独立产品 **ImagingFlow Cloud VNA** 提供。两个产品分层协作，职责不得混淆：

| 产品 | 定位 | 核心能力 |
|---|---|---|
| **ImagingFlow Edge Gateway**（本方案） | 部署在医院、影像中心、PACS 或 AI 系统网络边界的 DICOM Edge Gateway | C-ECHO、C-STORE SCP/SCU、本地 Spool、存储容量保护、规则路由与可靠转发、本地保留与可选远程同步归档、面向 AI 科研的批量筛选与受控匿名化导出 |
| **ImagingFlow Cloud VNA**（独立产品，另行规划） | 云端 / 中心侧医学影像集中存储与交换平台 | **DICOMweb 服务（QIDO-RS 检索、WADO-RS 调阅、STOW-RS 存储）**、**标准 DICOM C-STORE 与 Query/Retrieve（C-FIND / C-MOVE / C-GET）接入**、集中存储、归档、索引、访问和跨机构交换 |

协作关系：

- Edge Gateway 通过标准 DICOM（C-STORE / C-ECHO）向 Cloud VNA、PACS 或 AI 系统转发与探活，**不实现 QIDO-RS、WADO-RS、STOW-RS 等 DICOMweb 接口**。
- Cloud VNA 负责中心侧的集中存储、归档、索引、访问与跨机构交换，并对外提供两类接入方式：
  1. **DICOMweb 服务（QIDO-RS / WADO-RS / STOW-RS）**：供 OHIF 阅片器及其他 Web 阅片端、临床系统和 AI 平台直接接入。
  2. **标准 DICOM C-STORE 与 Query/Retrieve（C-FIND / C-MOVE / C-GET）模式**：供 PACS 及其他 DICOM 节点以传统 DIMSE 方式存储、查询和调取影像。
- Edge Gateway 的本地 Spool 保护与可选远程归档服务于边缘侧数据可靠性和本地空间管理，不替代 Cloud VNA 的集中 VNA 能力。

### 1.5 开发策略调整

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

### 1.6 面向海外市场的交付与商业化边界

- **Docker-first 交付：** 以 Docker / Docker Compose 作为首选可复现部署方式，Linux systemd 作为生产原生部署方案；Windows 优先通过容器运行，非容器原生支持不作为 V1.0 承诺。
- **文档语言：** 内部开发文档以中文为主；面向海外客户的部署、安全、DICOM 支持矩阵、脱敏边界与操作文档必须提供英文版本，并确保与中文文档同步。
- **演示与试用沙盒：** 对外演示只使用合成 DICOM 样本或经授权的匿名化样本，提供可重复的沙盒环境；严禁使用真实患者 PHI 演示。
- **开放核心与授权边界：** 仓库须明确 LICENSE 与模块边界文档；容量保护、持久化成功语义、Verified-before-Cleanup、Fail-Closed 脱敏校验与审计等核心安全能力不因 License 过期或无效而关闭；License 仅控制商业增强功能、部署规模或商业支持范围，且客户端授权校验不作为强安全边界。
- **合规声明：** 所有对外材料只陈述已实现控制与测试证据，不宣称“HIPAA Compliant/Certified”。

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
15. **Original Immutable：** 原始接收对象不可变；匿名化与科研导出只在独立副本/导出区执行，不得修改 Spool 中的原始文件，也不得混入接收转发主链路。
16. **De-identification by Design：** 科研导出默认强制匿名化，以 DICOM PS3.15 Basic Application Level Confidentiality Profile 为基线并覆盖 HIPAA Safe Harbor 18 类标识映射；默认采用“最严格优先、递归彻底、校验阻断”（Strict by Default / Recursive / Fail-Closed）。私有标签、嵌套序列与 File Meta 一并处理；匿名化后必须由独立校验器回读磁盘文件做逆向审计，任一校验失败即判定失败并排除出交付清单；像素烧录与自由文本残余风险必须在报告与界面明确提示。
17. **Compliance is Context-Specific：** 软件能力不等于法规合规结论。HIPAA Safe Harbor、PS3.15 Profile 与 GDPR 伪匿名化边界必须在产品文档中明确区分；未取得独立法律/隐私审查前，不得宣称“HIPAA Compliant/Certified”。日期偏移（Date Shift）属于纵向科研伪匿名化模式，不等同于 HIPAA Safe Harbor 去标识。

---

## 3. 推荐技术栈

面向单人或小团队 V1.0 的务实方案。选型已冻结，直接进入开发。

| 层次 | 技术 | 用途 |
|---|---|---|
| 主开发语言/运行时 | .NET 10（C#） | 业务逻辑、服务宿主、后台任务 |
| DICOM 网络与数据 | fo-dicom | Association、C-ECHO、C-STORE SCP/SCU、Dataset 解析、UID/Transfer Syntax 处理 |
| DICOM 编解码器 | fo-dicom.Codecs（Efferent Health，跨平台） | JPEG/JPEG-LS/JPEG 2000 等压缩传输语法编解码；与 fo-dicom 版本配套锁定 |
| 管理 API | ASP.NET Core（Minimal API） | 本地管理 API、配置校验、认证授权 |
| 后台宿主 | .NET Worker Service（BackgroundService） | 队列调度、转发 Worker、存储监控、同步 Worker |
| 进程拓扑 | API Host + Worker Host（同仓库、可独立或合并部署） | 管理面与数据面隔离 |
| ORM 与迁移 | EF Core + Npgsql + EF Core Migrations | 数据模型、访问与迁移 |
| 数据库 | PostgreSQL（16+） | 节点、路由、任务、对象、存储生命周期元数据 |
| 持久化对象 | 本地文件系统 Spool | 接收对象与待发送对象 |
| 前端 | ASP.NET Core Razor Pages + HTMX + Alpine.js + Tailwind CSS（可后置） | 管理控制台（服务端渲染，无 Node.js/npm 构建链）；界面国际化（i18n）首批支持中文、英文、西班牙语，后续按需扩展 |
| 测试 | xUnit + Testcontainers（PostgreSQL） | 单元、集成、可靠性测试 |
| DICOM 测试工具 | DCMTK（storescu、storescp、echoscu、echoscp） | 独立互操作验证 |
| 静态检查 | .NET SDK Analyzers、Nullable、EditorConfig、dotnet format | 代码质量 |
| 打包 | Docker / Docker Compose；Linux systemd（分阶段） | 部署 |
| 可观测性 | 结构化日志（Serilog）、OpenTelemetry、Prometheus metrics（分阶段） | 日志、指标和健康状态 |
| CI | GitHub Actions | 自动测试、静态检查、构建、镜像发布 |

### 3.1 选型约束

- fo-dicom、fo-dicom.Codecs（Efferent Health 跨平台编解码器）、EF Core、Npgsql 的具体版本在项目初始化时锁定，并在 CI 中验证；fo-dicom.Codecs 版本必须与 fo-dicom 主版本配套。
- 采用模块化单体（Modular Monolith），不拆微服务；API Host 与 Worker Host 为同一代码库内的两个可执行宿主，可独立部署也可同机部署。
- PostgreSQL 是 V1.0 的唯一任务与元数据存储，不保留 SQLite 降级路径。
- 对生产环境需要的 SOP Class、Transfer Syntax、TLS、Storage Commitment 等能力逐项验证，不以库支持列表代替产品验收。
- Spool 文件和数据库状态必须设计崩溃恢复流程；二者不是一个原子事务。
- 所有后台服务（StorageMonitorService、Scheduler、Delivery Worker、StorageSyncWorker）以 .NET 托管服务实现，具备独立启停、健康检查与配置热加载能力。
- 脱敏实现不得直接依赖 fo-dicom 默认 `DicomAnonymizer` 作为生产规则集；基于 fo-dicom 封装版本化的 `DeidentificationPipeline` 与声明式标签动作表（JSON，对应 PS3.15 Annex E / HIPAA Safe Harbor），并独立实现 Fail-Closed 校验器。
- 管理界面采用服务端渲染（Razor Pages），不引入 React/Vue 等 SPA 框架，不引入 Node.js/npm 构建链；HTMX 与 Alpine.js 以本地静态文件随应用发布，Tailwind CSS 通过独立 CLI 预编译或预构建 CSS 引入；不引入重型第三方图表库，趋势图使用 SVG 折线或纯 CSS 进度条实现。详见 7.3 节。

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
        GW["DICOM 接收 / 存储保护 / 持久化队列 / 路由转发 / 科研筛选与匿名化导出"]
    end
    subgraph EXT_OUT["可选的客户侧 / 平台侧基础设施"]
        VNA["ImagingFlow Cloud VNA（独立产品：集中存储 / 归档 / 索引 / 跨机构交换）"]
        NAS["远程存储服务器 / NAS（SMB / NFS / SFTP）"]
        COLD["长期冷存储（后续版本）"]
    end
    OHIF["OHIF 阅片器 / 其他 Web 阅片端"]
    QRCLIENT["PACS / 其他 DICOM 节点（QR 客户端）"]
    RESEARCH["科研人员 / AI 研究平台（匿名化数据消费方）"]
    ADMIN["系统管理员"]
    OPS["运维 / 监控平台"]

    MOD -->|"C-STORE / C-ECHO"| GW
    PACS -->|"C-STORE / C-ECHO"| GW
    AI -->|"C-STORE / C-ECHO"| GW
    NODE -->|"C-STORE / C-ECHO"| GW
    GW -->|"C-STORE / C-ECHO"| PACS
    GW -->|"C-STORE / C-ECHO"| AI
    GW -->|"C-STORE / C-ECHO"| NODE
    GW -->|"C-STORE（转发目标之一）"| VNA
    VNA -->|"DICOMweb：QIDO-RS / WADO-RS / STOW-RS"| OHIF
    QRCLIENT <-->|"DICOM C-STORE / C-FIND / C-MOVE / C-GET"| VNA
    GW -.->|"可选：定时同步 / 完整性校验 / 恢复"| NAS
    NAS -.->|"远期：冷归档转移"| COLD
    ADMIN -->|"HTTPS 管理 API / UI"| GW
    RESEARCH -->|"筛选预览 / 匿名化导出（HTTPS，需授权）"| GW
    GW -->|"日志 / 指标 / 健康检查"| OPS
```

### 4.2 核心逻辑架构图

```mermaid
flowchart TB
    subgraph APIHOST["API Host（ASP.NET Core）"]
        API["Management API"]
        AUTH["认证 / 授权 / 审计"]
        UICON["Admin UI（Razor Pages + HTMX + Alpine.js，可后置）"]
        HEALTH["Health & Metrics"]
    end

    subgraph WORKERHOST["Worker Host（.NET Worker Service）"]
        SCP["DICOM Storage / Verification SCP"]
        SCU["DICOM C-STORE SCU Workers"]
        MON["StorageMonitorService"]
        SYNC["StorageSyncWorker（可选）"]
        CLEAN["CleanupWorker"]
        EXP["Research Export Worker（匿名化 / 导出）"]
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
        EXPDISK[("科研导出区（独立目录/卷）")]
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
    EXP --> PG
    EXP --> SPOOL
    EXP --> CAP
    EXP --> EXPDISK
    CLEAN --> EXPDISK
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
            subgraph EXPVOL["科研导出区（独立目录或独立卷，与 Spool 隔离）"]
                EXPSTORE[("export/jobs/...：匿名化 DICOM + manifest + 报告")]
            end
            BK["备份与监控数据（不在同一故障域）"]
        end

        subgraph E2["目标 DICOM 节点（PACS / AI）"]
            DST["C-STORE SCP"]
        end

        ADMINWS["管理员工作站（HTTPS / 受控网段）"]
        RESEARCHWS["科研工作站 / AI 研究平台（HTTPS，需 research_exporter 授权）"]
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
    W --> EXPSTORE
    ADMINWS -->|"HTTPS 管理 API / UI"| A
    RESEARCHWS -->|"筛选预览 / 创建导出 / 下载交付包（需授权与审计）"| A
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
| `Dicom.Communication` | Association 协商、C-ECHO SCP/SCU、C-STORE SCP/SCU、超时与并发限制、传输语法兼容模式（默认关闭、按节点限定） | P0 | V1.0 |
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
| `Research.Filter` | AI 科研批量数据筛选、条件预览、匹配计数、选择对象冻结 | P1 | V1.0 |
| `Research.Deidentification` | PS3.15 + HIPAA Safe Harbor 规则矩阵、递归清洗（嵌套序列/私有标签/File Meta）、年龄泛化、全量 UID 重映射、映射表保护、独立 Fail-Closed 校验 | P1 | V1.0 |
| `Research.Export` | 导出任务、导出区写入、`manifest.csv` 与 `deidentification-report.json`、包级 SHA-256、断点续导、导出区受保护清理 | P1 | V1.0/V1.1 |
| `Admin.UI` | Web 管理控制台（Razor Pages + HTMX + Alpine.js + Tailwind CSS；Dashboard、节点、路由、传输、存储、归档恢复、科研筛选导出） | P1 | V1.0/V1.1 |
| `Security.Tls` | DICOM TLS 1.2/1.3（可选 mTLS）、管理 HTTPS、证书验证/轮换与热加载 | P1 | V1.0 |
| `Backup.Restore` | 配置、数据库与关键元数据备份恢复 | P1 | V1.0 |
| `Licensing` | Ed25519 离线 License 验签与状态展示（不门控核心安全能力） | P1 | V1.0（分阶段） |
| `Diagnostics` | 脱敏诊断包（配置结构、错误码、健康状态）、配置检查、连通性与磁盘自检 | P1 | V1.0 |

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
5. **不能假设 C-STORE 会预先告知 Dataset 大小。** 标准 C-STORE 没有“文件大小预声明”字段，发送端会在接收过程中持续发送。因此容量保护不能只依赖接收开始时的固定预留（例如固定 500 MB）：必须组合可配置 `MaxObjectSize` 上限、接收开始时的最小初始预留、分块写入期间按已写字节增量核销/预留并持续检查剩余空间，超出上限或空间不足时立即中止、清理临时文件并释放预留。固定值只能作为初始乐观预留参数，不能替代增量检查。并发预留控制仅在单实例独占该 Spool 卷时有效；V1.0 不支持多实例共享同一 Spool 卷，启动时必须获取卷级排他锁/租约，否则容量计数会失真。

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

**状态码阶段与行为定义：**

- Association 建立/协商阶段因资源或配置限制拒绝：按 DICOM 规则返回 Association Reject 或使对应 Presentation Context 不被接受，不得伪装成功。
- C-STORE 请求到达后、Dataset 尚未完整读取或写入中途触发容量保护：返回 C-STORE Failure Status `0xA700`（Out of Resources）类失败状态；已写入的临时文件必须清理并释放预留，不得产生成功记录。C-STORE 协议本身没有“写入前大小协商”，因此拒绝可能发生在接收部分 Dataset 之后；必须明确发送端行为并避免无界读取。
- 已完整接收 Dataset 后才因持久化/数据库失败返回失败时，使用与原因匹配的 Failure Status，并进入隔离/恢复流程，绝不返回成功。
- 具体状态码与阶段行为必须通过 DCMTK、fo-dicom 及至少一种第三方 SCP/SCU 的实测矩阵验证，并记录在 DICOM 支持矩阵文档中。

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

路由规则增强约束（V1.1 可选增强；V1.0 若提供正则或时间窗口则同样适用）：

- 正则表达式必须预编译并设置匹配超时，防止 ReDoS；非法表达式在保存配置时拒绝。
- 时间窗口规则必须明确时区（Gateway 本地时区或显式 IANA 时区）与夏令时（DST）切换行为，并用测试覆盖边界。
- 路由决策必须与任务、规则快照/版本一并持久化，事后修改规则不得篡改历史决策记录。
- Dead Letter 批量重放必须限流、要求授权并写审计，不得绕过正常的持久化与发送状态机。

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

**清理红线（MUST）：** 无论保留期限是否到达、清理是否启用，只要对象不存在状态为 `ARCHIVED` 且 `ArchiveCopy.VerifiedAt` 有效的远端副本，且客户未显式启用并二次确认“无归档清理”高风险模式，CleanupWorker 一律禁止删除。M2 阶段只交付保留期评估、清理候选计算与 dry-run 审计；自动清理的正式启用必须等远程归档校验通过（M5/V1.1），或严格限定在显式高风险模式且默认关闭。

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
| `deidentification_profile` | id, name, profile_type(strict_safe_harbor/longitudinal_shift/custom), basic_profile, option_flags, date_shift_days, rule_table_version, rule_snapshot_hash, version, created_at | 版本化匿名化 Profile；规则表快照哈希用于审计复现 |
| `research_query` | id, name, filter_expression, matched_study_count, matched_object_count, estimated_bytes, created_by, created_at | 科研批量筛选条件与预览结果 |
| `export_job` | id, query_id, profile_id, profile_snapshot_hash, status, destination_path, total_objects, exported_objects, failed_objects, reserved_bytes, manifest_sha256, package_sha256, started_at, finished_at, created_by | 科研导出任务 |
| `export_item` | id, export_job_id, object_id, output_path, output_sop_instance_uid, status, error_code, error_message, validation_result, burned_in_risk, checksum | 导出任务内单个对象处理结果（error_message 不含原始 PHI） |
| `deident_mapping` | id, export_job_id, entity_type(patient/study/series/sop/other_uid), source_key, target_value, created_at | 匿名化 UID/假名映射表（敏感、受限访问，建议加密存储；不进入导出包） |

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
  export/              # 科研导出区（与 Spool 隔离，可独立卷）
    jobs/<export-job-id>/staging/
    jobs/<export-job-id>/package/
    jobs/<export-job-id>/manifest.csv
    jobs/<export-job-id>/deidentification-report.json
  logs/
  backups/
```

要求：

- 原始文件名不能直接信任；路径由 Gateway 生成，防止路径穿越。
- 写入临时文件后执行 flush/fsync，再原子 rename。
- 计算 SHA-256 用于完整性检查；不要把哈希当作临床对象唯一标识。
- 清理策略受保护，不允许清理仍有未完成任务引用的对象。

### 6.8 匿名化与面向 AI 科研的批量数据筛选及导出（Research Data Export）

#### 6.8.1 能力定位

在**不修改原始 Spool 对象**的前提下，按科研条件批量筛选已接收的 Study / Series / Instance，生成经受控匿名化的 DICOM 副本及无 PHI 索引清单，供科研标注与 AI 训练使用。导出写入独立导出区（建议独立目录或独立卷），不进入接收转发主链路；导出区同样受存储容量保护约束。

#### 6.8.2 批量数据筛选

支持条件（可组合）：

- StudyDate / SeriesDate 范围、Modality、SOP Class、BodyPartExamined。
- 来源 Calling AE、接收时间范围。
- 传输状态（如待转发 / 已转发 / 转发失败）、本地存储 / 归档状态（用于确认对象仍在本地且完整）。
- 显式指定的 StudyInstanceUID / SeriesInstanceUID / SOPInstanceUID 集合。

要求：

- 预览阶段返回匹配的 Study / Series / Object 数量与预估容量，**不返回**原始患者姓名、患者 ID 等直接标识。
- 创建导出前冻结选择快照（`research_query`），确保结果可复现；后续对象清理/变化不影响已冻结任务，缺失对象标记失败而不静默跳过。
- 自动排除隔离区、损坏、未 `PERSISTED` 或文件缺失的对象。
- 查询与导出对象数量/容量可配置上限；筛选定义与导出操作均需审计。

#### 6.8.3 受控匿名化流水线（De-identification）

##### 6.8.3.1 合规定位与边界

- **基线：** DICOM PS3.15 Annex E（Basic Application Level Confidentiality Profile）与 HIPAA Safe Harbor（45 CFR § 164.514(b)(2)）标识映射；配置以 `deidentification_profile` 版本化管理。
- **不越界声明：** 产品提供技术控制与可审计证据，不构成法律意见，也不等同于法规认证。面向北美/欧洲客户时，由客户及其法律/隐私官确认适用规则；文档与销售材料禁止使用“HIPAA Compliant / Certified”等绝对措辞。
- **模式区分：**
  - `strict_safe_harbor`（默认）：按 Safe Harbor 处理日期与年龄，移除或清零直接日期，年龄大于 89 岁泛化为 90 岁及以上类别；用于对外科研交付的默认模式。
  - `longitudinal_shift`（可选，纵向科研）：对同一患者的所有日期/时间做一致偏移以保留随访间隔；该模式属于伪匿名化，**不等同于 HIPAA Safe Harbor**，报告与清单必须显式声明 `mode=longitudinal_shift`，并要求客户完成独立法律/隐私审查。
  - `custom`：显式逐项配置 PS3.15 选项，风险自负并完整记录。
- **残余风险：** HIPAA 18 类标识无法仅靠 DICOM 元数据完全清除；像素烧录、自由文本、私有标签以及时序/人口统计学组合重识别必须按 6.8.3.7 与 6.8.3.9 提示与管控。

##### 6.8.3.2 标签处理动作矩阵（Tag Action Matrix）

规则以声明式 JSON 规则表实现并版本化，不在代码中硬编码黑名单；PS3.15 规定动作优先于默认规则。

| 动作 | 适用字段示例 | 处理规则 |
|---|---|---|
| REMOVE（物理删除） | OtherPatientIDs (0010,1000)、PatientAddress (0010,1040)、PatientTelephoneNumbers (0010,2154)、RequestingPhysician (0032,1032)、OperatorsName (0008,1070)、所有私有标签 | 从 Dataset 删除整个 DicomItem；若父级为 SQ 则在每一层递归执行 |
| DUMMY / REPLACE（确定性假值） | PatientName (0010,0010)、PatientID (0010,0020)、AccessionNumber (0008,0050)、InstitutionName (0008,0080) | 生成任务级唯一假名（如 `ANON_<JobShortId>_<Seq>`）；保持 Type 1/2 标签存在，禁止以空值破坏 DICOM 合法性 |
| DATE / ZERO 或 DATE_SHIFT | StudyDate (0008,0020)、SeriesDate (0008,0021)、AcquisitionDate (0008,0022)、PatientBirthDate (0010,0030)、所有 DA/DT（含序列内） | 严格模式移除或清零日期（PatientBirthDate 强制移除/置空，不用固定假日期冒充真实日期）；纵向模式按患者做一致性偏移，详见 6.8.3.5 |
| AGE_GENERALIZE | PatientAge (0010,1010) | 解析 AS 年龄（如 092Y）；实际年龄大于 89 岁（即 ≥ 90）强制替换为 `090Y` 或按配置置空；不得保留可推断 > 89 岁的日期组合 |
| CLEAN_TEXT | StudyDescription (0008,1030)、SeriesDescription (0008,103E)、ImageComments (0020,4000)、PatientComments (0010,4000) | 默认移除；启用 Clean Descriptors 时执行正则清洗（SSN、电话、日期、MRN 模式及已知患者姓名片段），仅作纵深防御，不保证彻底 |
| UID_REMAP | Study/Series/SOP Instance UID、FrameOfReferenceUID 以及所有引用 UID | 生成合法新 UID 并保持任务内一致，详见 6.8.3.4 |
| KEEP（安全保留） | Modality (0008,0060)、BodyPartExamined (0018,0015)、Rows、Columns、PixelSpacing、SliceThickness、PhotometricInterpretation、Transfer Syntax | 保留影像几何与物理参数；不得改动 Pixel Data 与 Transfer Syntax |

**必备补充：**

- HIPAA 18 类标识还包括出生时间、死亡日期、邮箱、URL、IP、传真、社保号、病历号、健康计划号、账号、证书号、车辆/设备标识、生物识别、全脸照片、其他唯一标识等；不能只依赖示例黑名单，必须使用覆盖 PS3.15 全量标签动作表 + 未知标签默认移除策略。
- 必须处理 Group Length 标签（gggg,0000）：删除或在保存时重新计算，避免脱敏后长度字段不一致。
- 未被规则表覆盖的标准标签和未知私有/标准标签默认移除或阻断；需要显式 Profile 放行并记录。

##### 6.8.3.3 必须处理的隐蔽泄露点

1. **私有标签（Odd Groups）：** 厂商常把患者姓名、检查号写入私有标签（如 (0009,10xx)、(0029,10xx)）。默认无条件删除所有 `tag.IsPrivate` 标签及其 Private Creator；仅当显式启用 PS3.15 Retain Safe Private Option 且命中白名单时才保留。
2. **嵌套序列（VR = SQ）：** `ReferencedImageSequence`、`RequestAttributesSequence`、`OtherPatientIDsSequence` 等可多层嵌套原始标识与引用 UID。必须实现递归遍历器，对每层 DicomSequence 中每个 Dataset 执行与主数据集完全相同的规则；先判断整个序列是否在移除列表，再递归其子项。
3. **File Meta Information（Group 0002）：** `MediaStorageSOPInstanceUID` (0002,0003) 必须更新为新 SOP Instance UID；`SourceApplicationEntityTitle` (0002,0016) 必须替换为固定值（如 `IMAGINGFLOW`）；`PrivateInformationCreatorUID` (0002,0100) / `PrivateInformation` (0002,0102) 必须移除；`TransferSyntaxUID` (0002,0010) 与 `MediaStorageSOPClassUID` (0002,0002) 保持不变，不得误重映射。
4. **引用关系与自由文本：** 所有 `ReferencedSOPInstanceUID` 等引用 UID 必须同步重映射；描述性文本中的日期、姓名、MRN 不能只靠 Clean Descriptors，应默认移除或在报告中声明风险。
5. **像素数据：** 不解析/转码 Pixel Data，保持字节与 Transfer Syntax 不变；烧录信息无法可靠自动清除，按 6.8.3.9 处理。

##### 6.8.3.4 UID 重映射规则

- 新 UID 采用 `2.25.<UUID 整数值>`，长度 ≤ 64、仅数字与点，且不得与原 UID 相同；同一导出任务内同一原始 UID 映射到同一新 UID，跨对象引用关系保持一致。
- 映射键按原始 UID 值（而非标签）索引；覆盖所有需要重映射的 UI VR 标签及其嵌套引用，但不重映射 `SOPClassUID`、`TransferSyntaxUID`、`ImplementationClassUID` 等非患者实例 UID。
- 任何在对象、嵌套序列或 File Meta 中出现的原始实例 / Study / Series UID 都不得残留；校验器必须执行全树扫描确认。
- 映射关系写入 `deident_mapping`，视为敏感数据：独立权限、受限存储（建议加密）、审计访问；**不得进入导出包、清单或去标识报告**；重标识能力仅限独立授权并审计。

##### 6.8.3.5 日期与年龄处理

- **严格模式：** 日期/时间标签移除或清零（`PatientBirthDate` 强制移除/置空）；`PatientAge` 大于 89 岁泛化为 `090Y`。
- **纵向模式（Date Shift，可选）：** 对同一患者使用密钥化函数（如每任务/每租户密钥的 HMAC-SHA256，而非直接对低熵 PatientID 做普通哈希）派生固定偏移天数，同步偏移该患者所有 DA/DT 标签（含嵌套序列），保留随访间隔；防止从 MRN/低熵 ID 穷举反推偏移。同一导出任务内同一患者偏移一致。
- 时区与夏令时：DT 偏移按明确时区规则计算并测试边界；TM 时间标签不偏移。
- 不保留可推断高龄的日期组合：若启用 `longitudinal_shift` 或保留出生年份，必须在报告声明其不满足 Safe Harbor 的年龄/日期要求，并确保年龄泛化规则不被绕过。

##### 6.8.3.6 输出与实现要求

- 只读打开源文件（严禁修改 Spool 原件），转换写入导出暂存区临时文件 → flush/fsync → 原子 rename；源文件哈希与路径不变。
- 基于 fo-dicom 封装自定义 `DeidentificationPipeline`，不直接使用默认 `DicomAnonymizer` 作为生产规则；支持大对象流式处理，避免为匿名化重复解码或压缩 Pixel Data。
- 写入 PS3.15 标准标识：`PatientIdentityRemoved (0012,0062) = YES`、`DeidentificationMethod (0012,0063)` 记录 Profile 名称与版本（必要时补充 DeidentificationMethodCodeSequence）。
- 输出 DICOM 必须保持结构合法：SOP Class、Transfer Syntax、Pixel Data 不变；File Meta 同步更新；删除/重算 Group Length 标签。
- 可选 Profile 选项（Retain Device Identity、Retain Patient Characteristics、Retain Longitudinal Temporal Information、Clean Descriptors、Clean Structured Content）默认关闭，启用后必须在报告与清单中声明风险。

##### 6.8.3.7 自动 PHI 校验器（Fail-Closed，独立回读审计）

脱敏后、加入 manifest 前，由独立的 `DeidentificationValidator` 重新从磁盘读取导出文件执行逆向审计；命中任何一条即判定该对象 `FAILED`，删除/隔离临时产出，绝不进入 manifest 与最终包：

1. **标识声明：** `PatientIdentityRemoved (0012,0062) == YES`，`DeidentificationMethod (0012,0063)` 非空且与 Profile 匹配。
2. **敏感标签残留（全树递归）：** 黑名单/必须移除标签不存在或值仅为系统假值；无未放行的私有标签残留；File Meta 无私有信息且 `SourceApplicationEntityTitle` 已替换。
3. **原始值泄漏（Canary Check）：** 提取原文件的 PatientName、PatientID、AccessionNumber 等直接标识及原始 Study/Series/SOP UID，在导出文件所有**字符串 VR** 标签值中做大小写不敏感子串搜索（排除 Pixel Data 及 OW/OB/UN/bulk 数据）；命中即阻断。对过短或通用词可设置最小长度/配置白名单以减少误报，但不得放宽敏感字段。
4. **UID 合法性与拓扑一致性：** 新 UID 符合 DICOM UID 规范（≤ 64 字符、仅数字与点、不以点开头/结尾）、与原 UID 不同；同一原始 UID 在任务内映射一致；所有引用 UID 均为映射后值；无原始 UID 残留。
5. **像素烧录风险：** 检查 `BurnedInAnnotation (0028,0301)`；若为 `YES` 则默认阻断（除非 Profile 显式允许并记录）；对 US、SC、ES 等高风险模态即使标记为 NO 也必须在报告中标记 `HIGH_BURNED_IN_PHI_RISK` 并按配置阻断或人工审核。
6. **文件完整性：** 导出文件可被 fo-dicom 重新解析，Transfer Syntax 与 SOP Class 合法，计算 SHA-256 并写入 manifest。

校验失败原因以稳定错误码写入 `export_item` 与报告，**不得包含原始 PHI**。

##### 6.8.3.8 科研交付物标准格式

每次导出在 `export/jobs/<job-id>/` 生成两份无 PHI 审计文件，供客户法务/信息安全审查：

1. **`manifest.csv`**（仅含匿名化后索引，不得包含原始 PHI 或原始 UID 映射）：
   - 字段：`anon_patient_key`、`anon_study_uid`、`anon_series_uid`、`anon_sop_uid`、`modality`、`body_part`、`shifted_study_date`、`relative_path`、`file_size_bytes`、`sha256`。
   - `anon_patient_key` 为任务内一致性匿名患者键（由密钥化派生的假名，不还原为原 PatientID），便于科研按患者分组/划分训练集。
2. **`deidentification-report.json`**（不含任何原始 PHI）：
   - 记录 `export_job_id`、UTC 时间戳、`profile_name` 与版本、模式（`strict_safe_harbor` / `longitudinal_shift` / `custom`）、规则表快照哈希、规则摘要（如 `PrivateTagsRemoved: true`、`AgeGeneralizationThreshold: 89`、`DatePolicy`）、总扫描/成功/失败对象数、按错误码汇总的拦截原因、高风险像素烧录对象列表、`manifest_sha256`、以及最终交付包 `package_sha256`（按 ZIP 包或规范化目录清单计算）。
3. 交付包与报告本身必须与 manifest 校验一致；打包后再计算 `package_sha256`，任一文件变化导致校验失败时整个导出标记不一致并要求重试。

##### 6.8.3.9 像素烧录信息

烧录在像素数据中的患者信息无法可靠自动去除；系统不承诺自动擦除。默认对 `BurnedInAnnotation=YES` 的对象阻断导出（可显式配置放行）；US、SC、ES 等高风险模态在报告与界面强制提示风险，导出前必须由授权用户确认或走人工审核流程。像素级脱敏/擦除或第三方脱敏引擎集成为 P2（V1.2+）。

##### 6.8.3.10 未匿名化导出

不提供。导出任务默认强制绑定匿名化 Profile；任何绕过匿名化或校验器的导出路径都必须不存在。

#### 6.8.4 导出流程与任务状态

1. 提交筛选条件或 UID 集合 → 预览匹配结果。
2. 冻结选择快照，创建 `export_job`，绑定 `profile_id`。
3. 对导出区执行存储容量检查并原子预留预估空间；容量不足则拒绝创建或进入 `PAUSED_BY_STORAGE_PROTECTION`，不得影响 Spool 接收保护。
4. 逐对象：只读读取原始文件 → 匿名化转换 → 独立校验器从磁盘回读暂存文件执行 Fail-Closed 审计（声明、残留、Canary、UID 拓扑、烧录高风险、文件完整性与 SHA-256）→ 原子 rename；按匿名化 Study / Series 目录组织；失败项记录错误码且不进入最终交付。
5. 生成 `manifest.csv`：按 6.8.3.8 字段导出匿名化索引（含 `anon_patient_key` 与文件 SHA-256）；**不得包含原始 PHI 或原始 UID 映射**。
6. 生成 `deidentification-report.json`：按 6.8.3.8 记录 Profile 模式/版本、规则表快照哈希、成功/失败统计与错误码、像素烧录风险列表、manifest 与交付包 SHA-256；可选 ZIP 打包并记录包级 SHA-256。
7. 标记任务完成（`COMPLETED` / `PARTIAL_FAILED`），写审计事件（操作者、时间、筛选条件、对象数量、成功/失败数）。
8. 导出区文件按导出保留策略清理（与 Spool 保留策略独立），进行中或待下载的导出任务不得被清理。

```mermaid
stateDiagram-v2
    [*] --> CREATED
    CREATED --> QUEUED: 冻结选择 + 预留导出区容量成功
    CREATED --> REJECTED: 容量不足 / 无权限 / 无匹配对象
    QUEUED --> RUNNING
    RUNNING --> PAUSED_BY_STORAGE_PROTECTION: 导出区进入 Critical
    PAUSED_BY_STORAGE_PROTECTION --> RUNNING: 空间恢复且预留仍有效
    RUNNING --> COMPLETED: 全部对象成功导出并校验
    RUNNING --> PARTIAL_FAILED: 部分对象匿名化或校验失败
    RUNNING --> FAILED: 系统级失败
    RUNNING --> CANCELLED: 人工取消
    PARTIAL_FAILED --> RUNNING: 仅重试失败项
    FAILED --> RUNNING: 人工重试 / 断点续导
    COMPLETED --> [*]
    CANCELLED --> [*]
    REJECTED --> [*]
```

幂等与续导：已成功导出的 `export_item` 重试时跳过；未完成项可断点续导。导出任务可按导出清理策略删除导出文件前先失效对应交付链接。

#### 6.8.5 安全与合规约束

- 导出与筛选 API 需要独立角色（如 `research_exporter`）或管理员授权；普通只读角色不得预览导出或下载清单。
- 预览、界面、日志、清单、报告不得输出原始患者姓名、患者 ID 等直接标识；UID 视为准标识符，展示与日志需审计。
- 导出区路径由服务端生成，防路径穿越；导出区最小文件权限，不得位于公开目录。
- 映射表访问、重标识、导出包下载、导出区清理均写审计；审计日志本身不记录 PHI。
- 建议客户在科研数据交付前执行独立的伦理/隐私审查；产品文档需明确 PS3.15 Profile 边界与像素烧录局限。
- 映射表与匿名患者键派生密钥分离管理，密钥不落数据库明文、不进入导出包；报告与清单生成后按与导出对象相同的 PHI 规则执行扫描。
- 文档与界面必须明确标注匿名化模式（严格 Safe Harbor / 纵向日期偏移伪匿名化 / 自定义），禁止将日期偏移模式描述为 HIPAA Safe Harbor。

#### 6.8.6 功能优先级

| 能力 | 优先级 | 版本 |
|---|---|---|
| 批量筛选、预览计数与选择冻结 | P1 | V1.0 |
| PS3.15 基础匿名化（标签清洗、私有标签移除、递归序列） | P1 | V1.0 |
| UID 重映射与映射表受限保护 | P1 | V1.0 |
| 本地导出 + `manifest.csv` + `deidentification-report.json` + 独立 Fail-Closed 校验 | P1 | V1.0 |
| 匿名化模式（strict_safe_harbor / longitudinal_shift / custom）与 Retain 选项 | P1 | V1.0 |
| HIPAA Safe Harbor 18 类标识映射、年龄 > 89 泛化、File Meta/嵌套序列/私有标签递归清理、全量 UID 重映射 | P1 | V1.0 |
| 导出区容量保护联动、断点续导、导出区清理 | P1 | V1.0/V1.1 |
| ZIP 打包与导出历史管理 | P1 | V1.0/V1.1 |
| 像素烧录标识检查（(0028,0301)）与高风险模态阻断/提示 | P1 | V1.0 |
| 像素级烧录 PHI 自动擦除或第三方脱敏引擎集成 | P2 | V1.2+ |
| 导出到外部 / 云端目标 | P2 | V1.2 |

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
| POST | `/api/v1/research/query` | 按条件预览匹配对象（Study/Series/Object 计数与预估容量，不含直接标识） |
| GET/POST | `/api/v1/deidentification/profiles` | 查询/创建匿名化 Profile |
| POST | `/api/v1/research/exports` | 创建匿名化科研导出任务 |
| GET | `/api/v1/research/exports` | 导出任务列表 |
| GET | `/api/v1/research/exports/{id}` | 导出任务详情与处理结果 |
| GET | `/api/v1/research/exports/{id}/manifest` | 下载无 PHI 清单 |
| GET | `/api/v1/research/exports/{id}/report` | 下载 `deidentification-report.json` 去标识合规报告（不含 PHI） |
| GET | `/api/v1/research/exports/{id}/package` | 下载导出数据包（需授权与审计） |
| POST | `/api/v1/research/exports/{id}/cancel` | 取消导出任务 |
| POST | `/api/v1/research/exports/{id}/retry` | 重试导出任务或断点续导失败项 |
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
7. Research Export：批量筛选与预览、选择冻结、匿名化 Profile（含模式与规则表版本）、导出任务、清单与合规报告下载、像素烧录风险确认、失败项重试、导出区清理。
8. Logs & Audit：错误日志和操作记录。
9. Settings：监听端口、Spool 路径、并发、重试策略、存储阈值、导出区与导出保留策略。
10. License：授权状态、节点标识、有效期和离线激活流程（如已启用）。

**界面语言（i18n）：** 管理界面必须支持中文（zh-CN）、英文（en）、西班牙语（es）三种语言，默认跟随浏览器语言并允许用户切换与持久化选择；文案集中管理、禁止硬编码在组件中，新增语言只需增加语言包。后续语言按客户需求扩展。

### 7.3 管理界面技术选型（Razor Pages + HTMX + Alpine.js）

**选型结论：** 管理界面采用 **ASP.NET Core Razor Pages（服务端渲染）+ HTMX + Alpine.js + Tailwind CSS**，放弃 React + TypeScript 前后端分离方案。管理 API（7.1 节 Minimal API）继续保留，供外部系统与自动化脚本使用；Razor Pages 供管理员浏览器使用，两者共存于 `ImagingFlow.Gateway.ApiHost`。

**选型理由：**

| 维度 | React + TypeScript（前后端分离） | Razor Pages + HTMX + Alpine.js（服务端渲染） |
|---|---|---|
| 工程复杂度 | 需维护 .NET 与 Node.js 两套项目、CORS、JWT 刷新、前端路由与打包构建 | 全部在一个 .NET 解决方案内，C# 直接将 ViewModel 传给 `.cshtml`，无 API 胶水代码 |
| 团队契合度 | 需掌握 Hooks、闭包、虚拟 DOM 等概念，排查成本高 | 服务端渲染 HTML + 轻量 JS 处理局部刷新，与 jQuery 时代思维一致 |
| AI 辅助准确率 | 易生成过时语法或引入版本冲突的第三方库 | `.cshtml` + 原生 HTML + Tailwind 结构简单，生成可用率高 |
| 部署交付 | 需静态资源构建流水线并挂载到 `wwwroot` | `dotnet publish` 直接产出单个二进制/容器，无额外前端构建步骤 |

**技术组合与约束：**

1. **页面骨架：** Razor Pages（`.cshtml`）放在 `ImagingFlow.Gateway.ApiHost` 中；所有页面继承唯一母版页 `_Layout.cshtml`（左侧导航栏 + 顶部“存储保护状态常驻栏”）。
2. **认证：** 使用 ASP.NET Core 原生 Cookie Authentication，不引入前端 Token 存储；角色权限与审计沿用 `Management.Api` 的认证授权策略。
3. **样式：** Tailwind CSS 通过独立 CLI 预编译或预构建 CSS 引入，不依赖 Node.js/npm 运行时；保留“临床高密度运维控制台”视觉规范（浅灰底色、等宽字体、状态徽章）。
4. **交互：** HTMX 用于无刷新局部更新（如 `hx-get="/partials/storage-status" hx-trigger="every 5s"` 实现 Dashboard 实时刷新、表格无刷新筛选、任务重试）；Alpine.js 用于弹窗与步骤向导（如科研导出四步切换）。两者以本地静态文件随应用发布，不依赖外部 CDN。
5. **禁止项：** 不使用 React/Vue 等 SPA 框架，不引入 npm 与重型第三方 JS 插件；磁盘趋势图使用简单 SVG 折线或纯 CSS 进度条实现。
6. **ViewModel 复用：** 直接绑定 `Data.Persistence` 模块的 DTO 到 Razor Page 的 `@model`，后端字段改名时编译期即报错。
7. **i18n：** 使用 ASP.NET Core 本地化（`.resx` 资源文件，zh-CN/en/es），默认跟随浏览器语言并支持切换与 Cookie 持久化；禁止在页面硬编码文案。

**AI 辅助生成页面时的三条铁律：** 锁定唯一母版页 `_Layout.cshtml`；禁止引入 npm 和重型图表库；复用 C# ViewModel 而非在前端手写字段映射。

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
- 匿名化导出的映射表、原始对象访问与重标识能力必须独立授权并审计；导出清单、预览与日志不得包含直接标识或原始 UID。
- 科研导出默认强制匿名化，不提供未匿名化导出；独立校验器回读磁盘执行 Fail-Closed 校验，失败对象不得进入交付清单。
- 像素数据中的烧录信息无法保证被自动去标识；`BurnedInAnnotation=YES` 默认阻断导出，US/SC/ES 等高风险模态必须在导出报告与界面提示风险，并按 SOP Class/来源配置阻断或人工审核。
- 管理界面与 API 下载交付物时必须校验会话授权与审计；导出目录与映射表存储权限分离，映射表建议加密存储，匿名化派生密钥由独立密钥管理，不写入数据库或日志。
- 诊断包默认脱敏：移除/替换患者姓名、患者 ID、AccessionNumber、原始 UID、原始 DICOM 值、日志中的 PHI、认证令牌、私钥与连接凭据；仅保留配置结构、错误码、版本、脱敏后的日志摘要与健康状态，导出前执行与 DICOM 相同的 PHI/秘密扫描。
- License/授权校验不得限制或关闭核心临床安全能力（容量保护、持久化与成功响应关系、Verified-before-Cleanup、Fail-Closed 脱敏校验、审计与安全修复）；License 仅控制商业功能与授权范围；客户端授权校验不是强安全边界，不得将其作为唯一防篡改手段。
- 合规措辞受控：产品与文档只陈述已实现的技术控制、Profile 与测试证据，不宣称“HIPAA Compliant/Certified”；客户采购时提供 Profile 边界说明与测试报告。
- DICOM TLS 支持 TLS 1.2/1.3 与可选双向认证（mTLS）；证书与信任链校验可配置，证书轮换/热加载不得要求不安全地跳过验证；自签名或指纹白名单仅限受控环境并记录告警。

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
| 匿名化测试 | 标签动作矩阵、年龄 > 89 泛化、嵌套序列递归、私有标签移除、File Meta 与 Group Length、全量 UID 重映射一致性、严格/纵向模式、独立校验器（声明/残留/Canary/UID 拓扑/烧录/完整性） | fo-dicom + 合成含 PHI 样本 |
| 科研导出测试 | 条件筛选与预览计数、选择冻结、导出清单与 `deidentification-report.json`、包级 SHA-256、容量预留/暂停、断点续导、导出区清理保护 | 自动化 |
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
| DEID-001 | 默认 Profile 匿名化导出 | 直接标识标签与私有标签均被移除/替换，无原始直接标识残留 |
| DEID-002 | 同任务内 Study/Series/SOP UID 重映射 | 新 UID 符合规范、对象间引用一致、同源 UID 映射一致；原始文件未被修改 |
| DEID-003 | 开启纵向日期偏移（longitudinal_shift）或 Retain 类 Profile 选项 | 偏移一致且保留随访间隔；清单与报告声明模式与风险；报告明确非 HIPAA Safe Harbor；默认 strict_safe_harbor 不保留日期 |
| DEID-004 | 匿名化后 PHI 自动校验发现残留 | 该对象标记失败并排除出清单与最终数据包，不“带病导出” |
| DEID-005 | 嵌套序列与私有标签中的标识 | 递归清理无残留，File Meta 与 Transfer Syntax 合法，Group Length 一致 |
| DEID-006 | 未授权角色访问映射表或执行重标识 | 拒绝并记录审计 |
| DEID-007 | PatientAge > 89 岁、PatientBirthDate 与嵌套序列 DA/DT | 年龄泛化为 `090Y` 或置空；严格模式日期移除/清零且序列内一致；不保留可推断高龄的日期组合 |
| DEID-008 | File Meta 含原始 SOP UID、来源 AE 与私有信息 | MediaStorageSOPInstanceUID 更新、SourceApplicationEntityTitle 替换为固定值、PrivateInformation 清除；SOPClassUID/TransferSyntaxUID 不被误改 |
| DEID-009 | Canary 校验：原 PatientName/PatientID/UID 片段出现在导出字符串 VR 标签 | 校验器阻断该对象，标记失败并排除出清单与包；错误码不含原始 PHI |
| DEID-010 | 引用 UID（ReferencedSOPInstanceUID 等）及全量 UI VR 标签 | 全部需要重映射的 UID 一致重映射，引用关系可追溯；无原始 UID 残留 |
| DEID-011 | 原对象 BurnedInAnnotation=YES，或高风险模态 US/SC/ES | 默认阻断并记录高风险；显式放行需授权与审计；报告含 `HIGH_BURNED_IN_PHI_RISK` |
| EXP-001 | 科研条件筛选与预览 | Study/Series/Object 计数与预估容量正确，自动排除隔离/缺失对象，预览不含原始 PHI |
| EXP-002 | 创建并执行导出任务 | 导出对象均为匿名化 DICOM；manifest 与文件 SHA-256 一致且不含原始 PHI/原始 UID 映射 |
| EXP-003 | 导出区容量不足或进入 Critical | 拒绝创建或暂停导出，不影响 Spool 接收与既有保护逻辑 |
| EXP-004 | 导出中进程终止后重试 | 已完成项不重复、幂等，失败/未完成项可断点续导 |
| EXP-005 | 对象匿名化失败或导出取消 | 失败/取消项不进入最终清单与打包，暂存临时文件被清理 |
| EXP-006 | 生成 `manifest.csv` 与 `deidentification-report.json` | 字段完整、无原始 PHI/原始 UID 映射、模式与规则快照可审计、`package_sha256` 可重算校验一致 |
| INT-001 | Gateway 转发前后比较对象 | 文件字节或规定范围内的数据一致 |
| COMPAT-001 | 老旧设备 Implicit VR LE / Explicit VR LE / JPEG Lossless 等传输语法与宽容解析 | 按支持矩阵接收或明确拒绝；宽容模式默认关闭，启用仅限指定节点并记录 |
| TLS-001 | DICOM TLS/mTLS 正常、证书不匹配与证书轮换 | 合法证书成功；不匹配/过期拒绝并告警；轮换后热加载生效且不跳过验证 |
| SEC-001 | 未认证访问管理 API | 拒绝访问 |
| SEC-002 | 普通只读用户尝试修改路由/策略 | 拒绝并记录审计 |
| SEC-003 | 日志检查 PHI 和秘密 | 不出现不应记录的敏感内容 |
| SEC-004 | 导出诊断包 | 不含 PHI、原始 UID、令牌、私钥与连接凭据 |
| SEC-005 | License 过期/无效时运行核心安全能力 | 容量保护、持久化成功语义、Verified-before-Cleanup、脱敏 Fail-Closed 校验仍生效 |
| OPS-001 | 备份后在干净环境恢复 | 配置、任务索引和对象可恢复 |
| OPS-002 | 升级数据库 Schema | 迁移成功，失败时有回滚/恢复说明 |

### 9.3 数据完整性验证

对每个测试对象至少比较：SOP Instance UID、SOP Class UID、Study/Series Instance UID、Transfer Syntax UID、文件大小、SHA-256、Pixel Data（若承诺不修改对象）。V1.0 优先原始 DICOM 文件无损存储与转发；匿名化仅通过 6.8 节的独立变换流水线在导出副本上执行，必须进行 PHI 校验、UID 重映射一致性验证、审计与源文件不可变验证，不可混入基础转发逻辑；转码与压缩仍不在 V1.0 范围。

匿名化导出额外验证：原文件 SHA-256 前后一致；导出文件通过独立校验器全部 6 项检查（声明、残留、Canary、UID 拓扑、烧录、完整性）；`manifest.csv` 与 `deidentification-report.json` 不含原始 PHI/原始 UID；`package_sha256` 可复算。

### 9.4 性能验证方法

定义可重复基准环境（CPU、内存、磁盘型号与文件系统、网络、对象大小分布、并发 Association 数、同时目标数），记录接收对象/秒、接收 MB/s、端到端延迟 P50/P95/P99、队列积压与清空时间、资源占用、失败率与重试率。性能门槛在第一轮基准测试后设定并随版本回归，不用合成小文件结果推断临床环境表现。

---

## 10. 开发里程碑与产出物

以下按一名开发者、以可运行软件为目标规划。里程碑顺序：**工程初始化 → DICOM 通信 → 可靠接收 → 持久化队列与路由 → 管理运维 → 安全增强与诊断（M4B） → 远程归档 → 匿名化与科研数据筛选导出 → 客户试用 → V1.0 发布**。时间估算不是承诺；每个里程碑必须产出可验证的代码、测试、部署物与文档。任务拆分、产出物、验证方式、单元测试要求与进度跟踪见 [工作台账与进度](./ImagingFlowGatway工作台账与进度.md)。

### M0 — 项目初始化与基础工程建设

**目标：** 建立 .NET 10 解决方案、模块化架构、开发与 CI 基础设施，并完成第一个端到端 DICOM 接收与转发闭环的工程骨架。

**任务：**

- 创建 .NET 10 Solution，划分模块化架构（Core / Dicom / Storage / Jobs / Routing / Delivery / Api / Worker / Infrastructure）。
- 建立 API Host 与 Worker Host 两个宿主。
- 配置 PostgreSQL、EF Core、Npgsql 与首个迁移；初始 Schema 提前包含存储生命周期、归档与科研导出预留实体（空表），并建立只向前兼容的增量迁移规范与升级测试（预建表不替代迁移安全）。
- 集成 fo-dicom 并锁定版本；集成 fo-dicom.Codecs（Efferent Health 跨平台编解码器）并锁定配套版本。
- 建立 Docker 开发环境（PostgreSQL + Gateway 容器）。
- 配置 GitHub Actions：构建、测试、静态检查、代码质量门槛。
- 实现最小端到端闭环：C-STORE 接收 → 落盘 → 路由任务 → C-STORE 转发。

**交付物：** 解决方案与模块骨架代码；初始数据库迁移（覆盖核心与预留实体）；Docker Compose 开发环境；CI 工作流；最小闭环集成测试报告（DCMTK 双端，含 UID/大小/SHA-256 核对）；`.env.example`、README、CONTRIBUTING、SECURITY、LICENSE。

**验收标准：** CI 自动构建并执行全部测试；Linux/Docker 一键启动开发环境；DCMTK 能向 Gateway 发送对象并由 Gateway 转发至 DCMTK 目标，对象哈希一致；配置、日志、错误码规范文档化。

### M1 — DICOM 通信

**目标：** 完成完整可用的 DICOM 通信基础能力。

**任务：** 本地 AE 配置；远端节点注册；C-ECHO SCP/SCU；C-STORE SCP/SCU；Association 协商、超时、并发与资源限制；SOP Class / Transfer Syntax 支持矩阵；老旧设备传输语法兼容范围（Implicit VR Little Endian、Explicit VR Little Endian、JPEG Lossless 等）与宽容解析模式（默认关闭、按节点/来源限定并审计）；拒绝与失败状态码映射；结构化日志。

**交付物：** `Dicom.Communication`、`Nodes.Registry` 模块；节点配置与校验 API（基础）；DICOM 支持矩阵文档（含老旧传输语法与宽容模式适用范围）；协议集成测试报告（fo-dicom + DCMTK 双向，含不支持 SOP Class / Transfer Syntax 用例）；部署包（Docker 镜像）。

**验收标准：** 独立 DICOM 工具可完成 C-ECHO、C-STORE 双向；不支持的 Presentation Context 有明确结果；老旧传输语法与宽容模式按矩阵行为可复现且默认关闭；任何异常路径均无虚假成功响应。

### M2 — 可靠接收与存储容量保护

**目标：** 实现 Spool 持久化、容量保护（P0 强制约束）与本地保留清理基础。

**任务：** Spool 目录与原子写入；临时文件/隔离区/启动扫描；DICOM 元数据提取与 SHA-256；对象数据库记录（`dicom_object`、`storage_volume`、`storage_object` 等）；**StorageMonitorService**；**Admission Control 原子预留与核销（MaxObjectSize 上限 + 初始预留 + 分块写入增量核销/检查 + 卷级排他锁）**；C-STORE 拒绝状态码（含 `0xA700` 阶段行为）与发送端识别验证；Normal/Warning/Critical/Recovery 滞回状态机；存储保护事件日志与 API；保留策略评估、清理候选计算与 dry-run 审计（自动清理受 6.6.4 清理红线约束，无归档默认不执行）。

**交付物：** `Storage.Spool`、`Storage.CapacityProtection`、`Ingestion.Validator`、`Lifecycle.Retention` 模块；EF Core 存储相关实体迁移；存储状态/事件/策略/清理任务 API；存储保护与故障注入测试报告（STO-001~007、REC-001~004、LIFE-001/002/005）；RAID 部署与容量规划文档；更新后的 docker-compose 与部署包。

**验收标准：** 空间不足时 C-STORE 明确返回 Failure 且无成功记录；并发预留不超额；大对象/未知大小接收按增量预留不超额；失败/取消释放预留；滞回恢复正确；成功响应严格建立在持久化与数据库提交之上；无归档且未启用高风险模式时不执行自动删除；探测用例中 DCMTK storescu 能正确识别拒绝结果。

### M3 — 持久化队列与路由转发

**目标：** 完成持久化任务引擎、规则路由与可靠转发。

**任务：** `transfer_job`/`transfer_attempt` 状态机与统一状态迁移服务；Queue Scheduler 原子领取；Delivery Worker（C-STORE SCU）；错误分类（可恢复/永久/UNKNOWN）；指数退避、抖动、最大尝试、Dead Letter；人工重试/暂停/恢复；崩溃恢复与启动 reconciliation；Routing Engine（来源 AE、SOP Class、Modality、Study Description、目标、默认规则）；多目标独立任务；`NO_ROUTE` 处理；路由决策日志与审计。

**交付物：** `Data.Persistence`、`Routing.Engine`、`Delivery.Worker` 模块；任务与路由实体迁移；任务查询/重试/取消 API；端到端与可靠性测试报告（ROUTE-001~003、SEND-001~004、REC-001~003、INT-001）；路由规则与运维文档；部署包。

**验收标准：** 目标离线任务不丢失且恢复后自动完成；进程终止重启后任务可恢复；单规则、多规则冲突、无匹配、多目标部分失败用例全部通过；路由变更不静默篡改历史记录。

### M4 — 管理运维与可观测性

**目标：** 让管理员可配置、观察和运维 Gateway。

**任务：** API 认证、角色权限与审计；节点、路由、对象、任务、存储 API 完整化；Dashboard 等管理界面（Razor Pages + HTMX + Alpine.js + Tailwind CSS，支持中文/英文/西班牙语 i18n，默认跟随浏览器语言并可切换持久化）；指标（队列、成功率、延迟、磁盘容量与趋势、预留）；健康检查与告警；配置导入导出；备份恢复；Linux systemd 部署方案。TLS、License 与诊断包在 M4B 交付。

**交付物：** `Management.Api`、`Auth`、`Admin.UI`、`Observability`、`Backup.Restore` 模块；API 文档（OpenAPI）；管理界面（Razor Pages 页面、`_Layout.cshtml`、HTMX/Alpine.js 静态资源、预编译 Tailwind CSS、i18n 资源文件）；安全与可观测性测试报告（SEC-001~003、OPS-001~002）；Linux 原生部署包、systemd 单元、升级/回滚/备份恢复文档。

**验收标准：** 未认证用户不能访问管理接口；只读角色不能写操作；关键操作可审计；UI 与数据库状态一致；干净机器按文档完成部署、备份与恢复演练；无已知高危安全问题。

### M4B — 安全增强、TLS、授权边界与诊断包

**目标：** 补齐面向海外医疗客户安全审查所需的传输安全、授权边界与可脱敏诊断能力，且不阻塞 M4 管理面交付。

**任务：** DICOM TLS（TLS 1.2/1.3、可选 mTLS、证书验证与轮换/热加载）；管理 API HTTPS；Ed25519 离线 License 验签与状态展示（仅控制商业功能，不门控容量保护/Verified-before-Cleanup/Fail-Closed 校验/审计等核心安全能力）；脱敏诊断包（配置结构、错误码、健康状态、脱敏日志摘要，自动执行 PHI/秘密扫描）；安全基线检查与依赖漏洞扫描。

**交付物：** `Security.Tls`、`Licensing`、`Diagnostics` 模块；TLS/证书与轮换文档；License 授权边界与离线激活文档；诊断包规范与脱敏测试报告；安全审查清单。

**验收标准：** 证书不匹配/过期时拒绝并告警，证书轮换可热加载且不跳过验证；关闭或过期 License 不影响核心安全能力；诊断包经扫描不含 PHI、原始 UID、令牌或私钥；TLS-001、SEC-004、SEC-005 测试通过。

### M5 — 存储生命周期与远程归档（V1.1；M2 已交付本地保留策略基础）

**目标：** 交付可选的远程同步、远端完整性验证、远端校验通过后的受保护自动清理与归档恢复。

**任务：** `StorageSyncWorker` 独立服务与默认关闭开关；03:00–06:00 本地时区窗口与 06:00 优雅停止；SMB/NFS 或 SFTP 之一（先实现一种）；`archive_job`/`archive_attempt`/`archive_copy` 实体与迁移；分块传输与失败重试；远端大小 + SHA-256 校验；仅在验证通过后更新归档状态；清理与归档状态联动并在远端校验通过后启用自动清理（符合 6.6.4 清理红线）；按 Study/Series 归档恢复与完整性校验；归档/恢复 API 与 UI；存储生命周期文档。

**交付物：** `Lifecycle.Sync` 模块；归档相关实体迁移；归档任务、副本查询、恢复 API；生命周期测试报告（LIFE-003/004/006/007）；同步与恢复运维文档、远程存储配置文档。

**验收标准：** 远端校验通过前绝不删除本地唯一副本；校验失败或中断保留本地并告警；窗口结束安全停止当前文件；恢复的 Study/Series 完整性一致并可重新进入转发流程；默认配置下同步不启用、无归档不自动清理。

### M6 — 匿名化与科研数据筛选导出

**目标：** 交付面向 AI 科研的批量筛选、受控匿名化与本地导出，确保不修改原始对象、无 PHI 泄漏、可审计、受容量保护约束。

**任务：** 科研筛选条件模型与预览计数、选择快照冻结；基于 fo-dicom 封装版本化 `DeidentificationPipeline` 与声明式标签动作表（PS3.15 Annex E + HIPAA Safe Harbor 18 类标识映射）；严格模式（`strict_safe_harbor`）与纵向日期偏移模式（`longitudinal_shift`）及 Retain 选项；年龄 > 89 泛化、File Meta/嵌套序列/私有标签/Group Length 递归清理；全量需要重映射的 UI VR UID 重映射（包括引用 UID）；`deident_mapping` 敏感映射表加密/受控保护与审计；导出任务状态机、导出区写入、`manifest.csv` 与 `deidentification-report.json` 标准格式、SHA-256 与包级 SHA-256、断点续导；导出区容量预留与容量保护联动；独立 Fail-Closed 校验器回读磁盘校验（声明、残留、Canary、UID 拓扑、烧录、完整性）；`BurnedInAnnotation=YES` 默认阻断与高风险模态提示；科研导出 API（含 report 下载）与 UI；匿名化与导出操作手册、Profile 边界与合规声明（禁止绝对合规宣称）。

**交付物：** `Research.Filter`、`Research.Deidentification`、`Research.Export` 模块；相关实体迁移；研究筛选/导出/Profile API；匿名化规则表与 Profile 版本快照；匿名化与导出测试报告（DEID-001~011、EXP-001~006）；匿名化及科研导出合规与运维文档（含 PS3.15/HIPAA Safe Harbor 边界、模式差异、像素烧录局限与独立审查要求）；更新后的部署包。

**验收标准：** 默认 Profile 导出对象无原始 PHI 残留（独立校验器全部检查通过）；年龄 > 89 泛化、嵌套序列与私有标签、File Meta、全量 UID 重映射验证通过且原始 Spool 对象哈希不变；`manifest.csv` 与导出文件 SHA-256 可核对且不含原始 PHI/原始 UID 映射；`deidentification-report.json` 无 PHI、模式与规则快照可复现、`package_sha256` 可重算；纵向日期偏移模式报告明确声明不属于 HIPAA Safe Harbor；未授权角色无法筛选导出或访问映射表；导出区容量不足时明确拒绝或暂停且不影响 Spool 接收保护；失败对象不进入最终交付清单。

### M7 — 客户试用

**目标：** 用真实但经客户授权的环境验证互操作、稳定性与运维体验。

**任务：** 与至少两种独立 DICOM 实现及试用客户 PACS/设备互通；建立客户兼容性矩阵；长时间稳定性测试（持续接收、排队、转发、同步）；验证断网、目标故障、Gateway 重启、磁盘空间不足、远程同步失败等场景；验证部署体验（Linux/Windows/Docker）；试用与 Demo 只使用合成或经授权的匿名化样本，不得用真实患者 PHI 演示脱敏；向客户明示匿名化边界、像素烧录残余风险与合规免责声明；收集产品可用性与运维反馈。

**交付物：** 兼容性矩阵；长时间稳定性与故障演练报告；试用反馈与缺陷清单；安装、运维、故障排查和隐私安全文档；合规边界声明与脱敏测试证据摘要；修复后的候选部署包。

**验收标准：** 所有 P0 测试通过；无未解决的 Critical/High 缺陷；试用中无静默数据丢失与虚假成功；客户明确批准试用数据和网络使用方式；已知限制书面披露。

### M8 — V1.0 发布

**目标：** 根据试用反馈修复问题，形成稳定可发布版本。

**任务：** 修复阻断性缺陷；冻结配置与 API 契约；整理发布说明与版本迁移指南；最终安全审查与依赖漏洞扫描；整理脱敏规则表/Profile 版本、独立校验报告与合规边界声明（不宣称法规认证）；发布镜像与安装包；归档发布文档。

**交付物：** V1.0 发布包（Docker 镜像、Linux 原生包）；发布说明与已知限制清单；完整测试与性能基准报告；匿名化测试证据与合规边界声明；部署/升级/备份恢复/容量规划文档；V1.1 规划基线。

**验收标准：** 第 15 节发布准入标准全部满足；可在干净环境按文档完成安装、升级、回滚与恢复。

---

## 11. 版本路线图

| 版本 | 主要目标 | 交付内容 |
|---|---|---|
| 0.1 | Connectivity MVP | .NET 10 工程基线、C-ECHO、C-STORE SCP/SCU、首个端到端闭环 |
| 0.2 | Durable Ingestion & Protection | Spool、PostgreSQL 持久化、存储容量保护与预留、本地保留策略 |
| 0.3 | Reliable Transfer & Routing | 任务队列、重试恢复、规则路由、多目标 |
| 0.4 | Management & Ops | API、管理 UI、审计、指标、部署、备份恢复；安全增强（TLS/mTLS、License 边界、脱敏诊断包） |
| 0.5 | Research Data Export | 批量筛选、PS3.15 + HIPAA Safe Harbor 受控匿名化、独立 Fail-Closed 校验、本地导出与 `manifest.csv`/`deidentification-report.json` |
| 0.9 | Trial Candidate | 客户试用、兼容性、稳定性与故障验证（仅合成/已授权样本） |
| 1.0 | First Production Release | 稳定版核心产品（含存储容量保护、本地保留策略、匿名化与科研数据筛选导出及合规边界声明） |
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
├── .github/
│   ├── workflows/ci.yml         # 构建、静态检查、单元/集成测试、覆盖率门禁
│   └── dependabot.yml
├── docs/
│   ├── architecture/            # 架构图（与本文件同步）
│   ├── dicom-support-matrix.md
│   ├── storage-capacity-protection.md
│   ├── storage-lifecycle.md
│   ├── anonymization-and-research-export.md
│   ├── deployment.md / security.md / operations.md / troubleshooting.md / test-plan.md
├── src/
│   ├── ImagingFlow.Gateway.ApiHost/          # Minimal API + Razor Pages（Pages/、wwwroot/、Resources/）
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
│       ├── Research/            # filter / deidentification / rule_tables / export / manifest
│       ├── Api/                 # management api、auth、audit
│       ├── Observability/       # logging / metrics / health
│       ├── Security/
│       ├── Licensing/
│       └── Diagnostics/
├── tests/
│   ├── UnitTests/
│   ├── IntegrationTests/        # Testcontainers PostgreSQL + DCMTK/fo-dicom 互操作
│   ├── E2ETests/
│   ├── ReliabilityTests/        # 磁盘满、进程终止、并发预留、同步中断、导出续导
│   ├── ResearchTests/           # 匿名化 PHI 校验、UID 重映射、筛选与导出清单
│   ├── SecurityTests/
│   └── Fixtures/                # 合成 DICOM 样本
├── deployment/
│   ├── docker/
│   ├── systemd/
│   └── examples/
├── scripts/
│   ├── dev/ / test/ / diagnostics/
│   └── ci/                      # 覆盖率门禁等 CI 脚本
└── tools/
    └── ImagingFlow.Gateway.CoverageGate/   # Cobertura 覆盖率门禁工具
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
| 并发接收超额占用 | 磁盘被瞬间写满 | Admission Control 原子预留、分块写入持续检查、失败释放；C-STORE 无预知大小，采用 MaxObjectSize + 初始预留 + 增量核销 + 单实例卷锁 |
| 目标端结果未知 | 重复发送或状态不定 | 至少一次语义、UID 追踪、UNKNOWN 状态 |
| 远端同步失败或校验不符就清理 | 永久数据丢失 | 校验通过前绝不删除；清理记录先持久化；无归档默认禁止清理 |
| 客户误用 RAID 0 或不理解 RAID≠备份 | 磁盘故障丢数据 | 部署文档明确 RAID 1/10 建议与异机同步必要性 |
| 大对象或高并发资源耗尽 | 服务不稳定 | 对象大小、Association、并发和超时限制 |
| 归档目标不可达长期积压 | 本地空间持续增长 | 同盘容量保护兜底拒绝新数据并告警；同步失败告警 |
| 匿名化不彻底（私有标签/嵌套序列/File Meta/引用 UID） | 隐私与合规风险 | PS3.15 + HIPAA Safe Harbor 标签动作表 + 递归清理 + File Meta 同步 + 全量 UI VR UID 重映射 + 独立校验器回读 Fail-Closed + 导出审计 |
| HIPAA 过度宣称或把 Date Shift 当作 Safe Harbor | 法务/CISO 审查失败或合规误导 | 默认 `strict_safe_harbor`；纵向模式报告显式声明非 Safe Harbor；禁止“HIPAA Compliant/Certified”措辞 |
| 像素烧录或自由文本残余 PHI | 去标识不彻底 | `BurnedInAnnotation=YES` 默认阻断；US/SC/ES 高风险模态提示与审核；Clean Descriptors 仅作纵深防御；伦理/隐私审查 |
| 容量预留假设对象大小固定 | 大对象或并发写满磁盘 | MaxObjectSize + 初始预留 + 分块增量核销 + 单实例卷锁；`0xA700` 阶段实测 |
| 诊断包或日志泄露 PHI/密钥 | 隐私与安全泄露 | 诊断包默认脱敏并扫描；日志最小化与密钥不落库 |
| License 误门控安全能力 | 临床安全风险 | 授权仅控制商业功能；容量保护、Verified-before-Cleanup、Fail-Closed 校验始终可用 |
| 导出任务占满磁盘影响接收 | 接收中断或数据丢失 | 导出区独立目录/卷；导出区容量预留与保护联动；Critical 时暂停导出；导出区独立清理策略 |
| 重标识映射表或导出包被滥用 | 严重隐私风险 | 映射表受限存储与独立权限审计，不进入导出包；导出/下载需授权且全量审计；对象数量/容量限制 |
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
- [ ] 匿名化与科研批量筛选导出验证通过：默认 `strict_safe_harbor` 无 PHI 残留、年龄 > 89 泛化、嵌套序列/私有标签/File Meta 递归清理、全量 UID 重映射一致、原始对象未修改、未授权无法导出、导出区容量保护生效。
- [ ] 独立 Fail-Closed 校验器回读磁盘验证通过（声明、残留、Canary、UID 拓扑、烧录、完整性）；失败对象不进入清单与包。
- [ ] `manifest.csv` 与 `deidentification-report.json` 字段完整、无原始 PHI/原始 UID 映射、`package_sha256` 可复算；纵向日期偏移模式明确声明不属于 HIPAA Safe Harbor，无绝对合规宣称。
- [ ] 老旧传输语法支持矩阵与宽容模式（默认关闭）验证；DICOM TLS/mTLS 与证书轮换验证通过。
- [ ] 诊断包脱敏验证通过（无 PHI/原始 UID/令牌/私钥）；License 过期或无效时核心安全能力仍生效。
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

这个闭环可靠后，再增加管理界面、授权、安装包、科研筛选与匿名化导出、远程归档和商业化能力。

**医学影像基础设施最重要的不是节省了多少磁盘空间或做了多少功能，而是任何时候都能清楚回答：数据在哪里、是否完整、能否恢复、为什么被删除。明确拒绝接收，远远好于虚假成功。**
