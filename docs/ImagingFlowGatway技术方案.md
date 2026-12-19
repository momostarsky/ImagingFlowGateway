# ImagingFlow Gateway 技术方案与开发规划

**文档版本：** V1.0  
**规划定位：** 首个可用于真实环境试点的 DICOM Edge Gateway  
**产品名称：** ImagingFlow Edge Gateway  
**文档状态：** 开发基线（Implementation Baseline）  
**适用对象：** 产品开发者、代码审查者、测试人员及早期试点客户

---

## 1. 项目目标与范围

### 1.1 产品目标

ImagingFlow Gateway 是部署在医院、影像中心、PACS 或医学 AI 系统所在网络边界的 DICOM Edge Gateway。它负责接收 DICOM 请求或影像对象，执行基础校验、持久化排队、按规则路由，并将影像可靠地传输到一个或多个目标系统。

核心价值：

1. 连接不同厂商、不同网络环境中的 DICOM 节点。
2. 将影像接收、路由和传输从业务系统中解耦。
3. 在目标节点暂时不可用时，持久化待传输任务并自动恢复。
4. 提供可观察、可管理、可审计的传输工作流。
5. 与现有 PACS 并存，不要求客户替换 PACS。

### 1.2 V1.0 必须交付的能力

- DICOM Verification（C-ECHO）。
- DICOM Storage SCP（C-STORE 接收）。
- DICOM Storage SCU（向目标发送）。
- AE Title、IP、端口及传输能力配置。
- 基于明确规则的路由。
- 文件持久化和传输任务队列。
- 重试、失败状态、人工重发。
- 进程重启后的任务恢复。
- 基础 Web 管理 API 和管理界面。
- 日志、指标、审计事件及健康检查。
- 配置备份、恢复和安全部署说明。
- License 本地验证接口及授权状态展示（可分阶段交付）。

### 1.3 V1.0 暂不纳入

以下内容不要在首个版本中扩大范围：

- 完整 PACS、诊断阅片器或 RIS。
- 云端 VNA、长期归档生命周期管理。
- DICOMweb 全功能实现（QIDO-RS、WADO-RS、STOW-RS）。
- 多节点集群、跨区域高可用和自动故障切换。
- 自动影像诊断、AI 推理或临床决策。
- 未经明确设计的 DICOM 修改、压缩、转码或脱敏。
- 复杂的 HL7 v2/FHIR 工作流引擎。

**范围原则：** V1.0 首先保证 DICOM 接收、持久化、转发、恢复和可观测性。不要为了功能数量牺牲数据完整性。

---

## 2. 核心设计原则

1. **Durability First：** 只有在对象已安全写入持久化存储后，才向发送方返回成功状态。
2. **No Silent Data Loss：** 任何接收失败、落盘失败、路由失败和发送失败都必须留下明确状态和日志。
3. **At-least-once Delivery：** V1.0 采用可恢复的至少一次发送语义；不能将网络重试描述为端到端 exactly-once。
4. **Idempotent Processing：** 使用稳定对象标识和任务状态，降低重试产生重复处理的影响；目标端是否去重由目标系统决定。
5. **PACS Coexistence：** Gateway 是连接和传输层，不替代客户现有 PACS。
6. **Secure by Default：** 管理接口默认不暴露公网；敏感配置不进入日志或 Git。
7. **Observable：** 每个任务都能查询接收、排队、发送、重试和最终状态。
8. **Standards-aware：** 明确记录支持的 DICOM SOP Class、Transfer Syntax 和服务角色，不宣称未经验证的全面 DICOM 一致性。
9. **Recoverable:** 进程异常退出、机器重启和目标端离线后，任务都能按定义恢复。
10. **Incremental Delivery：** 每个阶段都有可运行版本、自动化测试和验收门槛。

---

## 3. 推荐技术栈

这是面向单人或小团队 V1.0 的务实方案。技术选型可在编码前通过 Spike（短期技术验证）确认，冻结后不要频繁更换。

| 层次 | 推荐技术 | 用途 |
|---|---|---|
| 主开发语言 | Python 3.12 | 业务逻辑、任务调度、管理服务 |
| DICOM 网络 | pynetdicom | Association、C-ECHO、C-STORE SCP/SCU |
| DICOM 数据 | pydicom | Dataset 解析、UID、Transfer Syntax 检查 |
| 管理 API | FastAPI + Pydantic | 本地管理 API、配置校验 |
| 数据访问 | SQLAlchemy 2.x + Alembic | 数据模型与数据库迁移 |
| V1 数据库 | SQLite（WAL 模式） | 单节点配置、任务索引和状态 |
| 后续数据库 | PostgreSQL | 更大规模部署或多进程场景 |
| 持久化对象 | 本地文件系统 Spool | 接收对象和待发送对象 |
| 前端 | React + TypeScript（可后置） | 管理控制台 |
| 测试 | pytest | 单元、集成、回归测试 |
| DICOM 测试工具 | DCMTK（storescu、storescp、echoscu、echoscp） | 独立互操作验证 |
| 静态检查 | Ruff、mypy（逐步启用） | 代码质量 |
| 打包 | Docker + 原生安装包（分阶段） | 部署 |
| 可观测性 | Python logging、Prometheus metrics（分阶段） | 日志、指标和健康状态 |
| CI | GitHub Actions | 自动测试、静态检查、构建 |

### 3.1 选型约束

- pynetdicom 和 pydicom 的具体版本应在项目启动时锁定，并在 CI 中验证。
- 对生产环境需要的 SOP Class、Transfer Syntax、TLS、Storage Commitment 等能力逐项验证，不以库支持列表代替产品验收。
- SQLite 适合单节点 V1，但不要假设它适合多个 Gateway 实例同时共享同一 Spool。
- Spool 文件和数据库状态必须设计崩溃恢复流程；二者不是一个原子事务。
- 如果后续改用 Java/dcm4che 或 Go，应先以相同的互操作测试集进行 PoC 对比，而不是凭主观性能判断迁移。

---

## 4. 系统总体架构

### 4.1 逻辑架构

```mermaid
flowchart TB
    A["PACS / Modality / AI System / DICOM Node"]
    B["DICOM Network Listener"]
    C["Association & Presentation Context Negotiation"]
    D["C-ECHO / C-STORE SCP"]
    E["DICOM Validation & Metadata Extraction"]
    F["Durable Spool Storage"]
    G["Transfer Job Repository"]
    H["Routing Engine"]
    I["Persistent Queue & Scheduler"]
    J["Retry / Backoff / Dead Letter"]
    K["DICOM C-STORE SCU Workers"]
    L["Destination PACS / VNA / AI System"]
    M["Management API"]
    N["Admin UI"]
    O["Logs / Metrics / Audit / Health"]

    A --> B --> C --> D --> E
    E --> F
    E --> G
    G --> H --> I --> K --> L
    I --> J --> K
    M --> G
    N --> M
    B --> O
    D --> O
    H --> O
    K --> O
```

### 4.2 分层职责

**A. DICOM Connectivity Layer**

- 监听配置的本地 AE Title、IP 和端口。
- 协商 Association、Presentation Context 和 Transfer Syntax。
- 提供 Storage SCP、Verification SCP。
- 管理 Association 生命周期、超时和并发限制。

**B. Ingestion Layer**

- 接收 C-STORE 请求。
- 读取并验证必要的 DICOM 元数据。
- 检查 SOP Class、SOP Instance UID、Study Instance UID 等关键字段。
- 将原始 DICOM 对象写入临时文件，再原子重命名为正式对象文件。
- 只有持久化成功后才返回成功状态。
- 记录接收结果和来源节点。

**C. Storage & Job Layer**

- 保存对象文件。
- 保存对象元数据、传输任务、状态、尝试次数和错误信息。
- 通过数据库索引定位对象，不将大体积 Pixel Data 存进关系数据库。
- 对数据库与文件系统不一致的情况提供启动扫描和恢复机制。

**D. Routing Layer**

- 根据来源 AE、目标、SOP Class、Study/Series 元数据及管理员配置的规则选择目标。
- 支持默认路由和明确的优先级。
- V1.0 不默认支持复杂脚本表达式。
- 每次路由决策记录规则 ID 和决策结果。

**E. Delivery Layer**

- 由 Worker 读取待发送任务。
- 向目标 DICOM 节点建立 Association。
- 使用 C-STORE SCU 发送对象。
- 处理成功、暂时失败、永久失败和未知结果。
- 实施有限并发、超时、指数退避和人工重发。

**F. Management & Observability Layer**

- 配置 AE 节点、路由规则和系统参数。
- 查看任务、对象、错误、队列深度和节点健康。
- 提供审计记录、日志和健康检查。
- 管理接口需要认证和授权。

---

## 5. 数据流与技术流程

### 5.1 启动流程

1. 加载配置文件和环境变量。
2. 验证目录权限、磁盘可用空间和数据库版本。
3. 初始化数据库连接并执行迁移检查。
4. 检查 Spool 临时文件和正式文件。
5. 扫描数据库中处于待处理或发送中的任务。
6. 将异常退出前遗留的 `IN_PROGRESS` 任务恢复为可重试状态。
7. 启动 DICOM Listener。
8. 启动 Queue Scheduler 和 Delivery Workers。
9. 启动 Management API。
10. 输出健康状态。

启动时不得静默删除无法识别的文件；应隔离并记录。

### 5.2 DICOM 接收流程

```mermaid
sequenceDiagram
    participant S as Sending DICOM Node
    participant G as Gateway Storage SCP
    participant V as Validator
    participant F as Spool Storage
    participant DB as Job Repository
    S->>G: Association Request
    G-->>S: Association Accept / Reject
    S->>G: C-STORE Request
    G->>V: Validate Dataset & UIDs
    V-->>G: Validation Result
    G->>F: Write temporary object
    F->>F: Flush / fsync / atomic rename
    G->>DB: Create object & routing job
    DB-->>G: Commit
    G-->>S: C-STORE Success
```

必须明确：

- 文件写入失败、磁盘空间不足、校验失败或数据库无法记录任务时，不得返回虚假的成功响应。
- 研究并验证 DICOM C-STORE 状态码与具体失败场景的映射。
- 设计文件落盘成功但数据库提交失败、数据库提交成功但进程崩溃等边界情况。
- 不要在 C-STORE 处理路径中执行长时间的远端转发；接收和发送应解耦。
- 若数据库事务和文件系统操作无法原子提交，使用可恢复的状态机和启动 reconciliation 扫描。

### 5.3 路由流程

1. 读取接收对象的来源 AE 和必要元数据。
2. 加载已启用的路由规则。
3. 按优先级匹配规则。
4. 得到一个或多个目标节点。
5. 为每个目标创建独立 Delivery Job。
6. 记录匹配规则、目标和路由结果。
7. 没有匹配目标时，根据配置进入 `NO_ROUTE` 或默认路由，不允许静默丢弃。

建议 V1.0 支持的匹配条件：

- 来源 Calling AE Title。
- SOP Class UID。
- Modality。
- Study Description（可选，必须考虑大小写和缺失值）。
- 指定目标节点。
- 默认规则。

不要将患者姓名、患者 ID 等敏感字段作为默认路由条件；如未来确有业务需要，必须进行隐私和安全评估。

### 5.4 发送流程

1. Worker 原子领取一个待发送任务。
2. 检查目标节点是否启用。
3. 建立 DICOM Association。
4. 协商目标支持的 Presentation Context。
5. 发送 C-STORE。
6. 检查返回状态。
7. 成功则标记 `DELIVERED`。
8. 可恢复错误则计算下次重试时间。
9. 永久错误或超过重试策略则标记 `FAILED` 或 `DEAD_LETTER`。
10. 写入发送尝试记录和审计事件。

**重要：** 网络断开时，发送方可能无法确认目标是否已经接收对象。此类情况应标记为结果未知并按至少一次语义重试；不能承诺 exactly-once。应记录 SOP Instance UID，便于运维排查重复对象。

### 5.5 重试策略

建议初始默认策略：

- 指数退避：例如 5 秒、15 秒、45 秒、2 分钟、5 分钟，之后逐步增加。
- 最大间隔、最大尝试次数均可配置。
- 随机抖动（jitter）避免大量任务同时重试。
- 不可恢复错误不进行无限自动重试。
- 支持管理员人工重试、暂停和恢复。
- 任务超过策略后进入 Dead Letter 状态，不删除源对象。
- 目标端恢复后，可按目标节点批量恢复待发送任务。

实际间隔应通过测试和客户工作负载验证，不应将示例数值视为行业标准。

---

## 6. 数据模型与状态机

### 6.1 核心实体

| 实体 | 主要字段 | 说明 |
|---|---|---|
| `dicom_node` | id, name, ae_title, host, port, role, enabled | 本地或远端 DICOM 节点 |
| `route_rule` | id, priority, conditions, destination_ids, enabled | 路由规则 |
| `dicom_object` | id, sop_instance_uid, sop_class_uid, study_uid, series_uid, modality, file_path, size, checksum | 接收对象索引 |
| `transfer_job` | id, object_id, destination_id, status, attempts, next_retry_at | 单个目标的传输任务 |
| `transfer_attempt` | id, job_id, started_at, ended_at, result, error_code, error_message | 发送尝试历史 |
| `audit_event` | id, actor, action, resource, timestamp, outcome | 管理和关键操作审计 |
| `system_setting` | key, value, updated_at | 非秘密系统设置 |

敏感配置（例如密码、私钥、共享密钥）不能以明文写入普通配置表或日志。V1.0 可使用操作系统 Secret Store、受限权限文件或部署环境提供的 Secret 注入机制。

### 6.2 传输任务状态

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

### 6.3 文件存储布局

建议按对象 UID 的哈希分片组织文件，不使用患者姓名或患者 ID 作为目录名。例如：

```text
data/
  spool/
    incoming/
    objects/
      ab/
        cd/
          <object-id>.dcm
    quarantine/
    temp/
  logs/
  backups/
```

要求：

- 原始文件名不能直接信任。
- 路径必须由 Gateway 自己生成，防止路径穿越。
- 写入临时文件后执行必要的 flush/fsync，再原子 rename。
- 计算 SHA-256 用于完整性检查；不要把哈希当作临床对象唯一标识。
- 配置磁盘容量阈值和低磁盘告警。
- 清理策略必须受保护，不能清理仍有未完成任务引用的对象。

---

## 7. 功能模块拆分

建议采用模块化单体（Modular Monolith），V1.0 不拆微服务。

| 模块 | 职责 | 交付优先级 |
|---|---|---|
| `core/config` | 配置加载、校验、版本化 | P0 |
| `core/lifecycle` | 启停、健康状态、资源管理 | P0 |
| `dicom/association` | Association、Presentation Context | P0 |
| `dicom/verification` | C-ECHO SCP/SCU | P0 |
| `dicom/storage_scp` | C-STORE 接收 | P0 |
| `dicom/storage_scu` | C-STORE 发送 | P0 |
| `ingestion/validator` | DICOM 元数据和对象校验 | P0 |
| `storage/spool` | 文件持久化、校验和、恢复扫描 | P0 |
| `jobs/repository` | 任务持久化和状态迁移 | P0 |
| `jobs/scheduler` | 任务领取、并发和调度 | P0 |
| `routing/engine` | 规则匹配和目标选择 | P0 |
| `delivery/worker` | 发送、错误分类、重试 | P0 |
| `nodes/registry` | 本地及远端 AE 节点管理 | P0 |
| `api/auth` | 管理认证和授权 | P0 |
| `api/admin` | 节点、规则、任务和系统 API | P0 |
| `observability/logging` | 结构化日志和关联 ID | P0 |
| `observability/metrics` | 队列、成功率、延迟、磁盘指标 | P1 |
| `admin-ui` | Web 管理控制台 | P1 |
| `backup/restore` | 配置、数据库和对象备份恢复 | P1 |
| `security/tls` | DICOM TLS 和管理 HTTPS | P1 |
| `licensing/client` | 本地 License 验签和状态 | P1 |
| `deployment/docker` | 容器部署和健康检查 | P0 |
| `deployment/native` | Linux 原生部署包/服务 | P1 |
| `diagnostics` | 诊断包、配置检查和连通性测试 | P1 |

P0 表示首个端到端可用版本不可缺少；P1 表示进入试点前应完成或明确限制。

---

## 8. 管理 API 与管理界面

### 8.1 最小 API 范围

| 方法 | 路径 | 用途 |
|---|---|---|
| GET | `/api/v1/health` | 健康检查 |
| GET/POST | `/api/v1/nodes` | 查询/创建节点 |
| GET/PATCH/DELETE | `/api/v1/nodes/{id}` | 节点管理 |
| POST | `/api/v1/nodes/{id}/echo` | 对远端执行 C-ECHO |
| GET/POST | `/api/v1/routes` | 查询/创建路由规则 |
| PATCH/DELETE | `/api/v1/routes/{id}` | 修改/删除规则 |
| GET | `/api/v1/objects` | 查询接收对象 |
| GET | `/api/v1/jobs` | 查询传输任务 |
| GET | `/api/v1/jobs/{id}` | 查询任务详情 |
| POST | `/api/v1/jobs/{id}/retry` | 人工重试 |
| POST | `/api/v1/jobs/{id}/cancel` | 取消尚未发送的任务 |
| GET | `/api/v1/metrics` | 指标（按部署策略保护） |
| GET | `/api/v1/audit-events` | 审计查询 |

所有写操作应有输入校验、认证、授权、审计和错误响应规范。不要将未认证的管理 API 暴露到公网。

### 8.2 管理界面页面

1. Dashboard：Gateway 状态、队列积压、发送成功率、磁盘空间。
2. DICOM Nodes：本地 AE、远端 AE、连接测试。
3. Routing Rules：规则、优先级、目标。
4. Transfers：任务列表、筛选、详情、重试。
5. Objects：对象元数据、来源、存储状态。
6. Logs & Audit：错误日志和操作记录。
7. Settings：监听端口、Spool 路径、并发、重试策略。
8. License：授权状态、节点标识、有效期和离线激活流程（如该版本已启用）。

---

## 9. 安全、隐私与医疗数据保护

Gateway 会处理可能包含 PHI/PII 的 DICOM 数据。安全能力必须从第一版设计，而不是上线后补救。

### 9.1 最低安全要求

- 管理 API 必须认证；管理员和只读角色权限分离。
- 默认仅监听 localhost 或受控管理网卡；DICOM Listener 的暴露范围由部署者明确配置。
- DICOM 网络应部署在受控网络、VPN 或专用网络中。
- 支持 TLS 的场景需明确证书验证、信任链和证书轮换流程；未启用 TLS 时必须在部署文档中说明网络安全边界。
- 配置文件、数据库、Spool、备份和日志使用最小文件系统权限。
- 日志不得记录患者姓名、患者 ID、完整 DICOM Dataset、Pixel Data、认证令牌或私钥。
- 仅在确有诊断需要时记录 UID，并提供日志访问控制和保留策略。
- 防止 API 越权、路径穿越、任意文件读取、注入和拒绝服务。
- 对 Association 数、对象大小、并发、超时和磁盘使用设置上限。
- 提供安全更新和依赖漏洞扫描流程。
- 不在公开 GitHub 仓库提交真实患者数据、客户配置、证书、私钥、数据库、日志或备份。

### 9.2 GitHub 公共仓库规则

公开仓库只放：

- 源代码。
- 文档和架构图。
- 自动化测试代码。
- 合成 DICOM 测试样本，或经过严格审查的公开测试数据及其许可证说明。
- `.env.example` 和不含秘密的配置模板。
- Dockerfile、CI 工作流和部署模板。

必须加入：

```text
.gitignore
.env.example
SECURITY.md
LICENSE
CONTRIBUTING.md
README.md
```

建议在 GitHub 启用 Secret Scanning、Dependabot 和分支保护。任何真实患者数据都不要进入公开仓库，即使已删除 Git 当前版本，也可能仍存在于历史提交中。

---

## 10. 功能测试与验证策略

测试必须覆盖协议互操作、数据完整性、可靠性、安全性和部署恢复。不能只通过“本机能发送一张图”作为完成标准。

### 10.1 测试层次

| 测试层 | 测试内容 | 工具/方法 |
|---|---|---|
| 单元测试 | 路由规则、状态机、重试策略、配置校验 | pytest |
| DICOM 单元测试 | UID、Dataset、SOP Class、Transfer Syntax 处理 | pydicom |
| 协议集成测试 | C-ECHO、C-STORE SCP/SCU、Association 协商 | pynetdicom + DCMTK |
| 端到端测试 | Sender → Gateway → Destination | DCMTK 双端测试 |
| 故障注入 | 断网、目标宕机、磁盘满、进程终止、数据库异常 | 测试脚本/容器 |
| 数据完整性 | 文件 SHA-256、UID 和 Pixel Data 一致性 | 自动比较 |
| 性能测试 | 并发 Association、吞吐、队列积压和恢复时间 | 可重复基准测试 |
| 安全测试 | 认证、权限、输入边界、日志泄露、端口暴露 | 自动化与人工审查 |
| 部署测试 | 安装、升级、回滚、备份和恢复 | 干净环境验收 |
| 兼容性测试 | 不同厂商/版本 DICOM 节点 | 试点互操作矩阵 |

### 10.2 必须通过的功能用例

| ID | 场景 | 预期结果 |
|---|---|---|
| DICOM-001 | Sender 执行 C-ECHO | 返回正确成功状态 |
| DICOM-002 | 合法对象 C-STORE 到 Gateway | 成功响应，文件已持久化 |
| DICOM-003 | 不支持的 SOP Class | 按协商和协议规则拒绝，不伪装成功 |
| DICOM-004 | 不支持的 Transfer Syntax | 明确协商失败或按已验证策略处理 |
| DICOM-005 | 多个对象连续发送 | 每个对象均有独立结果和记录 |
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
| REC-004 | 磁盘空间不足 | 接收失败并产生告警，不返回虚假成功 |
| INT-001 | Gateway 转发前后比较对象 | 文件字节或规定范围内的数据一致 |
| SEC-001 | 未认证访问管理 API | 拒绝访问 |
| SEC-002 | 普通只读用户尝试修改路由 | 拒绝并记录审计 |
| SEC-003 | 日志检查 PHI 和秘密 | 不出现不应记录的敏感内容 |
| OPS-001 | 备份后在干净环境恢复 | 配置、任务索引和对象可恢复 |
| OPS-002 | 升级数据库 Schema | 迁移成功，失败时有回滚/恢复说明 |

### 10.3 数据完整性验证

对每个测试对象至少比较：

- SOP Instance UID。
- SOP Class UID。
- Study Instance UID。
- Series Instance UID。
- Transfer Syntax UID。
- 文件大小。
- SHA-256。
- Pixel Data 是否一致（若产品承诺不修改对象）。

如果 V1.0 不做转码或 Dataset 修改，优先采用原始 DICOM 文件无损存储和转发。若未来增加转码或脱敏，必须建立单独的变换流水线、审计和像素/元数据验证，不可混入基础转发逻辑。

### 10.4 性能验证方法

在没有真实客户基准数据前，不应宣称固定吞吐或支持的医院数量。先定义可重复的基准环境：

- 测试机 CPU、内存、磁盘型号和文件系统。
- 网络带宽、延迟和丢包情况。
- 对象大小分布、SOP Class、Transfer Syntax。
- 并发 Association 数。
- 每个 Association 的对象数。
- 同时发送的目标数。

记录：

- 接收对象/秒。
- 接收 MB/s。
- 端到端传输延迟（P50/P95/P99）。
- 队列积压量及清空时间。
- CPU、内存、磁盘 IOPS 和网络占用。
- 失败率及重试率。

性能门槛应在完成第一轮基准测试后设定，并随版本回归。不要用合成小文件结果推断临床环境表现。

---

## 11. 开发阶段与里程碑

以下按一名开发者、以可运行软件为目标进行规划。时间是估算，不是承诺；遇到 DICOM 互操作问题时应优先解决正确性。

### Phase 0 — 工程基线与技术验证

**目标：** 建立可重复开发环境，验证核心库可行性。

任务：

- 建立 GitHub 仓库和分支策略。
- 初始化 Python 项目结构、依赖锁定和 CI。
- 验证 pynetdicom C-ECHO、C-STORE SCP/SCU。
- 使用 DCMTK 完成双端互通。
- 定义配置格式、日志格式和错误码。
- 准备合成 DICOM 测试样本。

验收：

- CI 可自动执行测试。
- DCMTK 能向 Gateway 发送对象。
- Gateway 能向独立目标发送对象。
- 测试对象的 UID、文件大小和 SHA-256 可核对。

### Phase 1 — DICOM Connectivity MVP

**目标：** 完成最小可用的 DICOM 收发。

任务：

- 本地 AE 配置。
- 远端节点配置。
- C-ECHO SCP/SCU。
- C-STORE SCP。
- C-STORE SCU。
- Association 超时和资源限制。
- 基础配置校验和结构化日志。

验收：

- 独立 DICOM 工具可完成 C-ECHO。
- 可接收并发送至少一组受支持的测试对象。
- 不支持的 Presentation Context 有明确结果。
- 不出现虚假成功响应。

### Phase 2 — Durable Spool & Job Engine

**目标：** 使影像接收和转发具备持久化、重试和崩溃恢复能力。

任务：

- 文件 Spool 和原子写入。
- 数据库模型和迁移。
- 对象元数据索引。
- 任务状态机。
- Worker 和任务领取机制。
- 重试、退避、人工重发。
- 启动 reconciliation。
- 磁盘空间保护。

验收：

- 目标离线时任务不丢失。
- 进程被终止并重启后任务恢复。
- 文件和数据库不一致能检测并隔离。
- 所有失败均可查询和追踪。

### Phase 3 — Routing Engine

**目标：** 支持按规则向一个或多个目标转发。

任务：

- 节点注册表。
- 规则匹配和优先级。
- 默认路由及无路由状态。
- 多目标独立任务。
- 路由决策日志。
- 路由规则变更审计。

验收：

- 单规则、多规则、冲突、无匹配等用例全部通过。
- 多目标中一个失败不影响其他目标的任务状态。
- 路由变更不会静默修改已经完成的历史记录。

### Phase 4 — Management API & Admin UI

**目标：** 让管理员可以配置和运维 Gateway。

任务：

- API 认证和角色权限。
- 节点和路由管理 API。
- 任务查询、详情、重试和取消。
- Dashboard、节点管理、规则管理和传输列表。
- 操作审计。
- 配置导入导出。

验收：

- 未认证用户不能访问管理接口。
- 只读角色不能执行写操作。
- 关键管理操作可追溯。
- UI 展示状态与数据库状态一致。

### Phase 5 — Security, Observability & Deployment

**目标：** 达到可控试点部署水平。

任务：

- 安全配置基线。
- TLS 支持范围和证书管理（按目标环境验证）。
- 指标和健康检查。
- 磁盘、队列和错误告警。
- Docker 部署。
- Linux 原生部署方案。
- 备份、恢复、升级和回滚文档。
- License 本地验签集成（如纳入首发商业版本）。

验收：

- 在干净机器上按文档完成部署。
- 完成备份和恢复演练。
- 安全检查无已知高危问题未处置。
- 重启、断网、磁盘告警等运维场景有明确行为。

### Phase 6 — Pilot & Release Candidate

**目标：** 用真实但经客户授权的测试环境验证互操作性。

任务：

- 与至少两种独立 DICOM 实现互通。
- 建立客户节点兼容性矩阵。
- 执行长时间稳定性测试。
- 验证升级和回滚。
- 修复阻断性缺陷。
- 准备安装、运维、故障排查和安全文档。

验收：

- 所有 P0 测试通过。
- 没有未解决的 Critical/High 缺陷。
- 可靠性、性能和兼容性限制已书面披露。
- 客户明确批准试点数据和网络使用方式。

---

## 12. 建议的代码仓库结构

```text
imagingflow-gateway/
├── README.md
├── LICENSE
├── SECURITY.md
├── CONTRIBUTING.md
├── pyproject.toml
├── uv.lock
├── .gitignore
├── .env.example
├── docs/
│   ├── architecture/
│   ├── dicom-support-matrix.md
│   ├── deployment.md
│   ├── security.md
│   ├── operations.md
│   ├── troubleshooting.md
│   └── test-plan.md
├── src/
│   └── imagingflow_gateway/
│       ├── main.py
│       ├── core/
│       ├── dicom/
│       │   ├── association/
│       │   ├── verification/
│       │   ├── storage_scp/
│       │   └── storage_scu/
│       ├── ingestion/
│       ├── storage/
│       ├── jobs/
│       ├── routing/
│       ├── delivery/
│       ├── nodes/
│       ├── api/
│       ├── security/
│       ├── observability/
│       └── licensing/
├── migrations/
├── tests/
│   ├── unit/
│   ├── integration/
│   ├── e2e/
│   ├── reliability/
│   ├── security/
│   └── fixtures/
├── deployment/
│   ├── docker/
│   ├── systemd/
│   └── examples/
└── scripts/
    ├── dev/
    ├── test/
    └── diagnostics/
```

可按实际框架调整目录，但应保持 DICOM 协议、业务流程、持久化、API 和部署职责分离。

---

## 13. GitHub 工作流与代码质量门槛

### 13.1 分支策略

- `main`：始终保持可构建、可测试。
- `develop`：可选；单人开发也可直接使用短生命周期 feature branch。
- `feature/<name>`：单一功能开发。
- `fix/<name>`：缺陷修复。
- `release/vX.Y.Z`：发布准备。

每个阶段使用 Git tag 标记，例如 `v0.1.0-connectivity-mvp`。

### 13.2 每个 Pull Request 必须满足

- 自动化测试通过。
- Ruff 检查通过。
- 新功能有测试。
- DICOM 行为变化更新支持矩阵。
- 配置变化更新示例文档。
- 不包含患者数据、密钥、证书或真实环境配置。
- 对持久化、路由、重试和权限的变化说明失败场景。
- 不以注释或 TODO 代替未完成的关键功能。

### 13.3 Definition of Done

一个功能只有同时满足以下条件才算完成：

1. 代码已合并到主分支。
2. 自动化测试覆盖正常和失败路径。
3. 日志和错误状态可解释。
4. 文档已更新。
5. 相关回归测试通过。
6. 无未处理的高危安全问题。
7. 已在目标部署方式下验证。

---

## 14. 版本路线图

| 版本 | 主要目标 | 交付内容 |
|---|---|---|
| 0.1 | Connectivity MVP | C-ECHO、C-STORE SCP/SCU |
| 0.2 | Durable Transfer | Spool、任务队列、重试、恢复 |
| 0.3 | Routing | 节点注册、规则、多目标 |
| 0.4 | Management | API、基础管理 UI、审计 |
| 0.5 | Operational Beta | 部署、安全、指标、备份恢复 |
| 0.9 | Release Candidate | 互操作、稳定性、性能和安全验证 |
| 1.0 | First Production Release | 文档、安装包、授权、支持流程 |

版本号表示交付范围，不代表临床认证或法规合规状态。

---

## 15. 关键风险与应对

| 风险 | 影响 | 应对措施 |
|---|---|---|
| DICOM 厂商实现差异 | 互操作失败 | 建立真实设备/软件兼容性矩阵 |
| 接收成功但任务未持久化 | 数据丢失 | 先落盘、状态机、启动 reconciliation |
| 目标端结果未知 | 重复发送或状态不确定 | 至少一次语义、UID 追踪、明确 UNKNOWN 状态 |
| 磁盘耗尽 | 接收失败 | 预留空间、阈值告警、拒绝策略 |
| 大对象或高并发导致资源耗尽 | 服务不稳定 | 对象大小、Association、并发和超时限制 |
| SQLite 并发瓶颈 | 队列性能下降 | 单节点边界、压测、必要时迁移 PostgreSQL |
| DICOM 元数据含 PHI | 隐私泄露 | 最小化日志、访问控制、保留策略 |
| 公共仓库误提交敏感数据 | 严重数据泄露 | Secret Scanning、提交前检查、测试数据治理 |
| 功能范围膨胀 | 延迟发布 | 严格遵守 V1.0 范围 |
| 过早承诺性能 | 商业信誉风险 | 以公开、可复现基准数据为准 |

---

## 16. 首轮开发任务清单

按以下顺序启动，不要一开始同时开发 UI、License、复杂路由和 DICOMweb。

### Sprint 0：工程初始化

- [ ] 创建 GitHub 仓库。
- [ ] 建立 Python 项目、依赖锁文件和 CI。
- [ ] 加入 README、LICENSE、SECURITY、.gitignore。
- [ ] 建立测试目录和合成 DICOM fixtures。
- [ ] 固定 pynetdicom、pydicom 版本。
- [ ] 运行最小 C-ECHO PoC。

### Sprint 1：DICOM 基础通信

- [ ] 实现本地 AE 配置。
- [ ] 实现 C-ECHO SCP。
- [ ] 实现 C-ECHO SCU。
- [ ] 实现 C-STORE SCP。
- [ ] 使用 DCMTK 验证接收。
- [ ] 实现 C-STORE SCU。
- [ ] 使用 DCMTK 验证发送。
- [ ] 建立 SOP Class / Transfer Syntax 支持矩阵。

### Sprint 2：可靠接收

- [ ] 实现 Spool 目录管理。
- [ ] 实现临时文件写入和原子 rename。
- [ ] 实现对象 UID 和元数据提取。
- [ ] 实现 SHA-256 校验。
- [ ] 实现对象数据库记录。
- [ ] 测试磁盘满、权限不足和进程中断。
- [ ] 验证成功 C-STORE 响应的持久化前提。

### Sprint 3：任务队列与转发

- [ ] 实现任务状态机。
- [ ] 实现 Worker。
- [ ] 实现远端 C-STORE。
- [ ] 实现错误分类。
- [ ] 实现指数退避和最大重试次数。
- [ ] 实现人工重试。
- [ ] 实现进程重启恢复。
- [ ] 完成 Sender → Gateway → Destination 端到端测试。

### Sprint 4：规则路由与运维 API

- [ ] 实现远端节点注册。
- [ ] 实现路由规则和优先级。
- [ ] 实现多目标独立任务。
- [ ] 实现节点 C-ECHO 测试 API。
- [ ] 实现任务查询和重试 API。
- [ ] 实现认证和角色权限。
- [ ] 实现审计记录。

---

## 17. 每阶段审查与偏离控制

建议把本文件作为项目的 Baseline。每次完成一个 Sprint 或重要 PR 后，提供以下材料进行审查：

1. GitHub 仓库 URL。
2. 当前分支、最新 commit SHA 或 Pull Request URL。
3. 本阶段计划完成的功能。
4. 实际完成的功能。
5. 自动化测试结果和失败日志。
6. 已知问题、未完成项和技术决策。
7. 如有架构变化，说明原因和影响范围。

审查将重点检查：

- 是否偏离本技术方案的范围和架构。
- DICOM 服务角色、SOP Class 和 Transfer Syntax 是否正确。
- C-STORE 成功响应是否建立在持久化成功之上。
- 队列、重试和崩溃恢复是否可靠。
- 是否存在静默丢失、重复处理或状态不一致风险。
- 是否泄露 PHI、密钥或客户环境信息。
- 测试是否真正验证协议和数据，而不是只验证函数返回值。
- 是否出现过早引入微服务、复杂 UI 或非必要功能的情况。

### 偏离等级

- **P0 — 阻断：** 数据丢失、虚假成功响应、未授权访问、敏感数据泄露、关键 DICOM 协议错误。
- **P1 — 重大：** 关键恢复能力缺失、任务状态错误、路由错误、重要测试缺失。
- **P2 — 一般：** 文档不一致、可维护性问题、非关键功能偏离。
- **P3 — 建议：** 可选优化，不影响当前阶段验收。

每次审查输出：

- 计划符合度。
- 已完成项与未完成项。
- 新增偏离及严重程度。
- 代码缺陷和证据位置（文件、类、函数、行号或 commit）。
- 必须修复项。
- 可延后优化项。
- 下一阶段准入结论：通过 / 有条件通过 / 不通过。

---

## 18. 公开仓库与商业产品边界

你计划公开 GitHub 源代码，这有助于建立技术可信度，但应在第一天确定开源策略。

需要先决定：

- 采用何种开源许可证（例如 Apache-2.0、MIT 或其他适合的许可证）。
- 哪些模块开源，哪些商业模块保留。
- License Server、签名私钥、客户部署配置和商业服务代码的边界。
- 商标、产品名称、文档和贡献者许可策略。
- 第三方依赖许可证兼容性。

**不要把私钥、生产 License、真实客户数据或内部商业秘密放入公开仓库。** 如果打算采用开源核心 + 商业授权，应在发布第一个公开版本前确定许可证和模块边界；仅在 README 中写“禁止商用”并不等于形成有效的开源许可证策略。

---

## 19. V1.0 发布准入标准

只有满足以下条件才建议标记为 V1.0：

- [ ] DICOM C-ECHO 和 C-STORE 收发测试通过。
- [ ] 支持的 SOP Class 与 Transfer Syntax 有公开、准确的矩阵。
- [ ] 对象持久化和数据完整性测试通过。
- [ ] 目标离线、进程退出、机器重启和磁盘不足场景验证通过。
- [ ] 路由规则和多目标行为测试通过。
- [ ] 管理接口有认证、授权和审计。
- [ ] 日志不泄露不必要的 PHI 或秘密。
- [ ] 安装、升级、备份、恢复和回滚文档可执行。
- [ ] 通过至少两种独立 DICOM 实现的互操作测试。
- [ ] 没有未解决的 Critical/High 缺陷。
- [ ] 性能测试方法、环境和结果可复现。
- [ ] 已知限制和不支持的场景明确披露。

V1.0 不是“所有医院、所有厂商、所有 DICOM 对象都兼容”的承诺。产品支持范围必须由测试证据定义。

---

## 20. 开发启动时的第一条原则

**先完成一个可验证的端到端闭环：**

```text
DCMTK Sender
    → ImagingFlow Gateway Storage SCP
    → Durable Spool
    → Persistent Transfer Job
    → Routing / Worker
    → ImagingFlow Gateway Storage SCU
    → DCMTK Destination
    → UID + File Hash + Transfer Result Verification
```

这个闭环可靠后，再增加管理界面、授权、安装包和商业化能力。

**不要先做漂亮的 Dashboard。先证明影像不会因为网络中断、进程崩溃或目标端离线而静默丢失。**
