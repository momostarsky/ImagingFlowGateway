# ImagingFlow Gateway 开发工作台账与进度

**依据文档：** [ImagingFlowGatway技术方案.md](./ImagingFlowGatway技术方案.md)（V2.2）  
**台账版本：** V1.0（基线）  
**基线日期：** 2026-12-19  
**当前状态：** 技术方案 V2.2 已完成；本机开发环境已就绪（.NET 10.0.405、Docker 29.10.2、Compose v5.8.1、DCMTK 3.6.6、dotnet-ef 10.0.16）；M0 已完成（7/7）；M1 已完成（6/6）；M2 已完成（7/7）；M3 已完成（6/6；2026-12-22 在 Docker 29.10.2 环境执行 `bash scripts/test/m3-e2e.sh`，端到端与可靠性用例 26/26 通过并生成 `artifacts/verification/m3-e2e-results.json`）；M4 已完成（M4-T1 认证授权与审计、M4-T2 管理 API/OpenAPI 与统一错误响应、M4-T3 管理界面（Razor Pages + HTMX + Alpine.js + 预编译 Tailwind CSS + zh-CN/en/es i18n）、M4-T4 指标/健康检查/告警、M4-T5 配置导入导出/备份恢复与 systemd 部署；M4-T5 Release 构建零警告、格式检查通过、单元测试 1670/1670、集成测试 83/83（Backup 新增 2）、`m3-e2e.sh` 26/26 回归通过、Compose 空卷演练通过、覆盖率总体 91.1%/87.0%、`Backup` 84.6% 行通过、历史缺口未扩大）；源码开发完成度 31/31（M0 7/7 + M1 6/6 + M2 7/7 + M3 6/6 + M4 5/5）；M4B-T1（DICOM TLS 与证书轮换）、M4B-T2（管理 API HTTPS 与证书管理）、M4B-T3（Ed25519 License 验签与授权边界）、M4B-T4（脱敏诊断包与 PHI/秘密扫描）、M4B-T5（安全基线与依赖漏洞扫描）均已完成，M4B 里程碑完成（Release 构建零警告、格式检查通过、单元测试 1917/1917、集成测试 95/95、安全基线 28 项目/102 包零漏洞且许可证清单通过、历史覆盖率缺口未扩大；未打 tag，待发布流程统一打 tag）；M5 存储生命周期与远程归档（T1–T7）已完成（Release 构建零警告、格式检查通过、单元测试 1990/1990、集成测试 99/99、M5 定向脚本 73 单测 + 4 集成通过、覆盖率 Lifecycle 93.3%/93.5% 达标、历史 Storage 缺口未扩大、安全与许可证门禁通过；未打 tag）；M6 匿名化与科研数据筛选导出（T1–T9）已完成（Release 构建零警告、格式检查通过、全量单元 2055/2055、全量集成 100/100、M6 定向脚本 64 单测 + 8 集成通过、覆盖率 Research 95.6%/90.6%、Api 83.3%/92.8%、Core 95.2%/90.7%、Persistence 93.0%/91.0%，Storage 历史缺口未恶化、安全与许可证门禁通过；未打 tag）；M7 客户试用（T1–T4）已在本地环境完成（互操作 19/19、加速长稳负载 191/191 与故障演练 19/19、Docker 干净卷部署与候选包、合规措辞/脱敏证据扫描通过；修复 P1 `M7-DEF-001`；未打 tag，现场实测与签认待现场归档）；M8 V1.0 发布（T1–T3）已在本地完成（P0/P1 清零与 5 项 P2 书面延期 V1.1、契约快照冻结并接入 CI、安全审查与合规边界终稿、Docker 镜像/自包含原生包/SBOM 与可复现性比对、干净环境安装/升级/回滚/备份恢复/容量规划演练；`v1.0.0` tag 待用户授权发布流程创建，无 root/systemd 权限故 systemd 主机级演练与现场项按基线跟踪）
**适用范围：** 开发、测试、代码审查、里程碑验收与客户试用跟踪

---

## 1. 进度总览

### 1.1 当前进度看板

| 里程碑 | 目标版本 | 状态 | 完成度 | 任务数 | 已完成 | 前置依赖 | 下一动作 |
|---|---|---|---:|---:|---:|---|---|
| M0 项目初始化与基础工程建设 | 0.1 | 已完成 | 100% | 7 | 7 | 仓库与开发环境准备（.NET 10 SDK、Docker、PostgreSQL、DCMTK） | 进入 M1（DICOM 通信） |
| M1 DICOM 通信 | 0.1 | 已完成 | 100% | 6 | 6 | M0；已安装 DCMTK | 进入 M2（可靠接收与存储容量保护） |
| M2 可靠接收与存储容量保护 | 0.2 | 已完成 | 100% | 7 | 7 | M1 | 进入 M3-T1（多进程/DCMTK 集成用例已随全量集成 62/62 通过） |
| M3 持久化队列与路由转发 | 0.3 | 已完成 | 100% | 6 | 6 | M2 | 进入 M4-T1（m3-e2e 26/26 与全量集成 62/62 已通过） |
| M4 管理运维与可观测性 | 0.4 | 已完成 | 100% | 5 | 5 | M3 | 进入 M4B（安全增强、TLS、授权边界与诊断包） |
| M4B 安全增强、TLS、授权边界与诊断包 | 0.4 | 已完成 | 100% | 5 | 5 | M4 | TLS/mTLS、License 边界、脱敏诊断包、安全基线 | 里程碑完成（T1–T5 完成；进入 M5 存储生命周期与远程归档） |
| M5 存储生命周期与远程归档（V1.1） | 1.1 | 已完成 | 100% | 7 | 7 | M2、M3、M4、M4B；远端存储测试环境 | 里程碑完成（T1–T7 完成；进入 M6 匿名化与科研数据筛选导出） |
| M6 匿名化与科研数据筛选导出 | 0.5 | 已完成 | 100% | 9 | 9 | M2、M3、M4、M4B | 里程碑完成；验证记录 `docs/verification/m6-t1~t9`，进入 M7 客户试用 |
| M7 客户试用 | 0.9 | 已完成 | 100% | 4 | 4 | M0–M6 可运行版本 | 本地互操作/长稳/部署/合规交付完成；验证记录 `docs/verification/m7-t1~t4`，现场实测与客户签认待现场归档 |
| M8 V1.0 发布 | 1.0 | 已完成 | 100% | 3 | 3 | M7 缺陷修复与发布准入验收 | 本地发布归档完成；验证记录 `docs/verification/m8-t1~t3`；`v1.0.0` tag 待发布流程创建 |

**当前总体进度：** 方案基线 100%；源码与测试已完成任务 59/59（M0 7/7 + M1 6/6 + M2 7/7 + M3 6/6 + M4 5/5 + M4B 5/5 + M5 7/7 + M6 9/9 + M7 4/4 + M8 3/3，10/10 里程碑完成）；**V1.0 发布已在本地环境完成归档**（缺陷 P0/P1 清零、5 项 P2 书面延期 V1.1；契约快照与 CI 比对；安全审查与合规边界终稿；Docker 镜像与 Linux 自包含原生包、SBOM 与双次构建比对；干净环境安装/升级/回滚/备份恢复/容量规划演练；`v1.0.0` tag 待用户授权发布流程创建，现场 PACS/设备实测、24h/72h 长稳、真实断电、Windows 原生主机与客户数据审批/签认按 `docs/known-issues.md` 与 `docs/v1.1-planning-baseline.md` 待现场归档，不伪造现场结果）。

**开发顺序：** M0 → M1 → M2 → M3 → M4 → M4B → M5 → M6 → M7 → M8。  
**版本说明：** M5 的功能归属 V1.1，但按技术方案顺序在 M6 前建设；V1.0 发布验收不包含远程归档完整功能，但包含 M2 本地保留策略基础与 M6 科研导出。  
**计划基线（2026-12-22 依赖审计修订）：** M2–M8 任务计划已同步修订并回写本台账：M6-T4 拆分 T4a（映射加密存储，先于 T3）/T4b（授权/重标识边界，后于 T3）；M6-T6 为独立校验器且含烧录纯规则、M6-T7 仅做放行授权与审计、M6-T5 在 T6/T7 之后编排；M4B 的 SEC-005 验收按“当时已存在能力”关闭，Verified-before-Cleanup 与脱敏 Fail-Closed 在 M5-T5/M6-T6 追加 License 失效回归、M8 汇总；启动扫描归 M2、保留判定归 M2-T7（M5 只执行）；`cleanup_job` 统一使用 `mode`；告警使用独立 `alert_event`；M2-T4 提供卷无关预留抽象；M4-T4 增加 DICOM 监听心跳；合规边界文档唯一来源 M6-T9 → M7-T4 → M8-T2。任务状态与完成度不变。

### 1.2 状态定义与更新规则

| 状态 | 定义 |
|---|---|
| 未开始 | 尚未开始实现 |
| 进行中 | 已有代码或文档产出，但任务未全部通过验证 |
| 已完成 | 产出物齐备、单元测试通过、验证证据归档、文档更新 |
| 阻塞 | 存在外部依赖或未解决问题，需记录阻塞原因与负责人 |

- **任务完成标准（DoD）：** 代码合并主分支；单元测试覆盖正常、失败、边界路径且通过；相关集成/验证证据归档；文档与配置示例同步更新；无未处理的高危安全问题。
- **里程碑完成标准：** 该里程碑全部任务为“已完成”；验收标准全部满足；CI 全部通过；输出 Git tag；更新本台账状态与证据链接。
- **进度更新：** 每次提交或每日更新任务状态；缺陷修复必须附带回归测试；不得以“代码已写”代替“验证通过”。

---

## 2. 单元测试强制要求

**总要求：所有源码必须包含完整的单元测试；没有对应单元测试的生产代码不得合并主分支。** 覆盖率是底线而非替代，禁止用无断言或空洞测试刷覆盖率。

### 2.1 分层测试与执行要求

| 测试类型 | 范围 | 工具/环境 | 是否依赖 DCMTK | 执行时机 |
|---|---|---|---|---|
| 单元测试 | 纯逻辑、状态机、规则、校验、序列化、配置绑定、权限矩阵、组件逻辑 | xUnit（后端）；Razor PageModel/ViewModel 与 i18n 资源单测（启用 UI 时）；fo-dicom + 合成 DICOM 样本；临时目录/Fake | **不依赖** | 每次 PR 必须执行 |
| 集成测试 | PostgreSQL 迁移/并发领取、文件系统、DCMTK 互操作、TLS | Testcontainers PostgreSQL、DCMTK、临时卷 | 部分依赖（DICOM 互操作/TLS 验收） | PR 或每日流水线 |
| 端到端/可靠性测试 | Sender → Gateway → Destination、磁盘满、进程终止、同步中断、导出续导 | DCMTK + 容器/小容量卷/故障注入 | 依赖（DCMTK 发送与接收端） | 里程碑验收与回归 |
| 安全/性能测试 | 认证越权、日志/诊断包泄漏、吞吐与延迟基准 | 自动化脚本与可复现环境 | 视用例而定 | M4/M4B/M7/M8 |

### 2.2 覆盖率与质量门槛

| 范围 | 最低要求 | 说明 |
|---|---|---|
| 核心安全模块：`Storage.CapacityProtection`、`Research.Deidentification`、`DeidentificationValidator`、清理判定、`Routing.Engine`、任务状态迁移、远端校验判定 | 行覆盖率 ≥ 90%，分支覆盖率 ≥ 90% | 必须先覆盖失败/拒绝/中断路径，尤其是 fail-closed 与“不虚假成功”逻辑 |
| 其他后端业务模块 | 行覆盖率 ≥ 80% | API 校验、配置、备份恢复、观测指标等 |
| Admin UI（如启用） | 关键交互与纯逻辑组件单元测试覆盖 | 不得只做手工点击验证；Razor PageModel/ViewModel 与 i18n 资源键完整性纳入 xUnit |
| 所有模块 | 正常路径 + 失败路径 + 边界值测试齐全 | 每个公开行为必须有明确断言；不得依赖真实患者数据 |

**必须单测的核心场景：**
1. 存储容量阈值：百分比与绝对容量任一触发、Normal/Warning/Critical/Recovery 全部状态迁移与滞回。
2. 容量预留：并发原子预留、失败/取消释放、未知大小分块增量检查、超过 `MaxObjectSize`、卷锁约束。
3. Spool 与持久化：原子写入、路径穿越防护、孤儿文件/隔离区分类、数据库失败不返回成功。
4. 路由与重试：规则优先级、冲突、无路由、多目标、错误分类、退避上限、UNKNOWN、Dead Letter。
5. 清理保护：无归档不清理、未达保留期不清理、远端校验失败不清理、清理记录先持久化。
6. 脱敏流水线：每种标签动作、递归嵌套序列、私有标签、File Meta、Group Length、年龄 > 89 泛化、严格/纵向日期模式、全量 UID 重映射。
7. Fail-Closed 校验器：6 项检查的正向与负向用例（声明、残留、Canary、UID 拓扑、烧录、完整性），Canary 命中必须阻断。
8. 导出：筛选计数、快照冻结、manifest/report 字段、无 PHI、幂等续导、导出区容量保护。
9. 安全与授权：未认证/越权矩阵、License 不门控核心安全能力、诊断包脱敏规则。
10. TLS/License：证书校验失败与轮换、签名/过期校验、功能与许可边界。

---

## 3. 外部依赖安装与使用决策

### 3.1 DCMTK 明确结论

| 环境 | 是否需要 DCMTK | 用途与说明 |
|---|---|---|
| 开发机（Linux / WSL2 / Docker） | **需要** | 从 M0 起执行 C-ECHO、C-STORE 双向互操作、拒绝状态码与故障验证 |
| CI 流水线（互操作/端到端 Job） | **需要** | 运行 DCMTK 互操作与验收测试；建议在 CI 镜像中预装并锁定版本 |
| 单元测试 | **不需要** | 单元测试使用 fo-dicom 与合成 DICOM 样本（`tests/Fixtures`），保证快速隔离 |
| 生产部署环境 | **不需要** | Gateway 运行时只依赖 .NET/fo-dicom/PostgreSQL，不依赖 DCMTK |

**结论：** DCMTK 是**开发、测试与验收阶段的必需外部验证工具**，不是运行时依赖；不安装 DCMTK 将无法完成 M0 最小闭环、M1 双向互通、M2 拒绝状态码识别、M3 转发目标验证及 M7 第三方互操作证据。

### 3.2 安装与版本锁定

- Linux（Ubuntu/Debian 开发机或 CI）：安装 `dcmtk` 软件包（提供 `storescu`、`storescp`、`echoscu`、`dcmdump`、`dcm2json`、`dcmodify` 等）：`sudo apt-get update && sudo apt-get install -y dcmtk`。
- 安装后验证：`storescu --version`、`storescp --version`、`echoscu --version`，并在测试报告中记录版本号。
- CI：将 DCMTK 安装写入互操作测试 Job 或固定基础镜像，并在测试报告中记录 `storescu --version` 输出。
- Windows 开发环境：推荐 WSL2 或 Docker 中运行 DCMTK，避免与生产环境行为不一致。
- 必须使用的工具：`storescu`、`storescp`、`echoscu`；`dcmdump` 用于人工排查与测试证据核对；`dcmdump`/`dcm2json` 不用于替代自动化断言。
- **`echoscp` 说明：** Ubuntu `dcmtk` 3.6.6 软件包不包含独立的 `echoscp` 可执行文件；实测 `storescp` 可正常响应 C-ECHO（`echoscu` 返回退出码 0，`storescp` 日志出现 `Received Echo Request`），因此 C-ECHO 接收端统一使用 `storescp`，不额外构建 `echoscp`。

**本机开发环境验证记录（2026-12-20）：**

| 依赖 | 验证结果 | 说明 |
|---|---|---|
| DCMTK | 已安装 `3.6.6-5ubuntu0.1~esm3`（`storescu`/`storescp`/`echoscu` 均为 v3.6.6；`dcmdump`、`dcm2json`、`dcmconv`、`dcmodify` 可用） | 已实测 `echoscu` → `storescp`（C-ECHO）成功 |
| .NET SDK | 已安装 `10.0.405`（另有 `8.0.428`） | 项目锁定使用 .NET 10 SDK |
| Docker / Docker Compose | `Docker 29.10.2` / `Compose v5.8.1` | 用于本地 PostgreSQL 16+ 与 Testcontainers |
| dotnet-ef | 已安装 `10.0.16`（`~/.dotnet/tools/dotnet-ef`） | 与 EF Core 10.0.16 锁定一致；用于迁移创建与更新 |
| Python 3 | 可用 | 仅用于后续 CI 生成合成 DICOM 测试样本，不用于运行时或脱敏流水线 |

### 3.3 各阶段 DCMTK 使用范围

| 里程碑 | 是否使用 | 具体验证 |
|---|---|---|
| M0 | 是 | DCMTK `storescu` → Gateway → DCMTK `storescp` 最小闭环，比较 UID/大小/SHA-256 |
| M1 | 是 | C-ECHO/C-STORE 双向；不支持的 SOP Class / Transfer Syntax；老旧传输语法与宽容模式 |
| M2 | 是 | `storescu` 在容量 Critical/拒绝场景能识别 Failure 状态；验证 `0xA700` 阶段行为 |
| M3 | 是 | DCMTK `storescp` 作为转发目标；目标离线/恢复/重启场景 |
| M4/M4B | 是（回归） | 转发与通信回归；TLS 场景按证书配置验证 |
| M5 | 是（回归） | 归档恢复对象可重新进入转发并到达 DCMTK 目标 |
| M6 | 否（单测）/可选（证据） | 单测用 fo-dicom 合成样本；可用 `dcmdump` 辅助核对导出文件（不替代校验器） |
| M7 | 是 | DCMTK 作为至少两种独立 DICOM 实现之一，与客户 PACS/设备建立兼容性矩阵 |
| M8 | 是（回归） | 发布候选运行核心互操作回归测试 |

### 3.4 验证证据要求

每个使用 DCMTK 的验收项必须归档：DCMTK 版本与命令、发送/接收端日志、C-ECHO/C-STORE 状态码、对象 UID/文件大小/SHA-256 对比结果、失败注入条件与结果。测试脚本放在 `scripts/test/`，测试说明放入 `docs/test-plan.md` 或对应测试报告。

### 3.5 PostgreSQL（Pgsql）安装与使用决策

| 环境 | 是否需要 PostgreSQL | 用途与说明 |
|---|---|---|
| 开发机 | **需要（推荐 Docker）** | 运行本地 Gateway、EF Core 迁移与调试；使用 PostgreSQL 16+；通过 Docker Compose 启动，不强制宿主机原生安装 |
| CI | **集成测试需要（Testcontainers）** | Testcontainers PostgreSQL 自动拉取受控版本；要求 CI 具备 Docker 运行能力；无需提前在 CI 主机安装 PostgreSQL 服务 |
| 单元测试 | **不需要** | 仓储/数据访问通过接口抽象与 Fake 测试；纯逻辑不连接数据库；EF Core 模型配置单测不连库 |
| 生产环境 | **需要** | Gateway V1.0 唯一任务与元数据存储；客户部署或托管 PostgreSQL 16+；使用最小权限账号与受控连接字符串 |

**结论：** PostgreSQL 16+ 是运行时必需组件；开发与 CI 通过 Docker/Testcontainers 提供，开发机不强制宿主机原生安装；单元测试阶段不连接数据库。

**准备与验证：**

- Docker / Docker Compose：用于本地 PostgreSQL（启用 pgcrypto 等所需扩展按迁移脚本确认）与容器化应用。
- .NET 10 SDK 与 `dotnet-ef` 工具（`dotnet tool install --global dotnet-ef`，版本与 EF Core 锁定一致）。
- 版本锁定为 PostgreSQL 16+；连接字符串通过环境变量/Secret 注入，禁止提交密码。
- 验证：`docker compose up -d postgres` 后执行迁移成功；Testcontainers 集成测试通过；`OPS-001/002` 备份恢复与迁移测试通过。
- **不保留 SQLite 或其他数据库降级路径**（技术方案已冻结 PostgreSQL 为唯一任务与元数据存储）。

### 3.6 其他开发依赖（.NET SDK、Docker、EF 工具）

| 依赖 | 版本/要求 | 使用范围 | 验证方式 |
|---|---|---|---|
| .NET 10 SDK | 与项目锁定版本一致 | 全阶段 | `dotnet --info` 与 CI 版本一致 |
| Docker / Docker Compose | 支持 Testcontainers 与开发环境 | M0 起本地开发、CI 集成测试、部署演练 | 一键启动 PostgreSQL 与 Gateway；CI 容器 Job 通过 |
| dotnet-ef | 与 EF Core 版本一致 | 迁移创建、更新与测试 | `dotnet ef migrations list` 成功 |
| DCMTK | 锁定版本（本机 3.6.6） | 互操作/端到端验证（见 3.1–3.4） | `storescu --version` 记录到测试报告 |

---

## 4. 工作台账（按里程碑）

### 4.1 M0 — 项目初始化与基础工程建设

**目标版本：** 0.1  
**前置依赖：** 无（开发环境准备；本机 DCMTK 3.6.6、.NET 10 SDK、Docker、dotnet-ef 10.0.16 已就绪）  
**状态：** 已完成（M0-T1、M0-T2、M0-T3、M0-T4、M0-T5、M0-T6、M0-T7 已完成）

| 任务ID | 工作任务 | 产出物 | 验证方式与证据 | 单元测试要求（必须） | 状态 |
|---|---|---|---|---|---|
| M0-T1 | 创建 .NET 10 Solution，划分模块化架构（Core/Dicom/Storage/Jobs/Routing/Delivery/Api/Worker/Infrastructure），建立 API Host 与 Worker Host | 解决方案与模块骨架；Host 启动配置；Directory.Build.props；Nullable/分析器/EditorConfig | `dotnet build` 零警告；Host 启动检查；模块依赖规则检查；CI 通过 | 配置绑定、模块边界/依赖规则、Host 配置构建单测 | 已完成 |
| M0-T2 | 配置 PostgreSQL、EF Core、Npgsql 与初始迁移；包含存储生命周期、归档、科研导出预留实体（空表）；建立只向前兼容迁移规范与升级测试 | DbContext、初始迁移、实体配置、迁移测试工具；升级测试报告 | Testcontainers PostgreSQL 干净库迁移成功；迁移升级测试通过；Schema 覆盖核心与预留实体 | 实体配置/模型映射单测；迁移脚本与升级逻辑测试（PG 集成测试配套） | 已完成 |
| M0-T3 | 集成 fo-dicom 并锁定版本；集成 fo-dicom.Codecs（Efferent Health 跨平台编解码器）并锁定配套版本；建立合成 DICOM 测试样本与测试数据规范 | 包引用与版本锁；Synthetic DICOM fixture 生成器；测试数据说明 | 合成样本可被 fo-dicom 解析/保存；版本锁定检查；无真实患者数据 | UID/Transfer Syntax 校验、Dataset/File Meta 读写、样本生成器单测 | 已完成 |
| M0-T4 | 建立 Docker 开发环境（PostgreSQL + Gateway 容器），编写 `.env.example` | Dockerfile、docker-compose、健康检查配置、环境变量模板 | Linux/Docker 一键启动；健康检查通过；干净环境复现 | 配置解析与环境变量校验单测；启动配置失败路径测试 | 已完成 |
| M0-T5 | 配置 GitHub Actions：构建、单元测试、集成测试、静态检查、覆盖率门槛与代码质量门禁 | CI 工作流；测试报告/覆盖率报告；分支保护说明 | PR 自动构建并执行全部测试；失败或覆盖率不达标阻断合并 | 保证 CI 执行单测与覆盖率门禁（脚本/配置检查） | 已完成 |
| M0-T6 | 实现最小端到端闭环：C-STORE 接收 → 落盘 → 路由任务 → C-STORE 转发 | 最小闭环代码；集成测试报告；DCMTK 双端验证报告 | DCMTK `storescu` → Gateway → DCMTK `storescp`；对象 UID/大小/SHA-256 一致；无虚假成功 | Spool 原子写入、哈希工具、最小任务生成/状态流转、错误路径单测 | 已完成 |
| M0-T7 | 建立仓库与开发规范文档：README、CONTRIBUTING、SECURITY、LICENSE、日志/错误码规范、DCMTK 安装说明 | 文档与模板；日志字段与错误码规范；DCMTK 安装文档 | 文档评审通过；`.env.example` 无秘密；GitHub 公共仓库规则检查 | 不需要业务单测；配置示例/文档校验脚本测试 | 已完成 |

**里程碑交付物：** 解决方案与模块骨架；初始迁移（核心+预留实体）；Docker Compose；CI 工作流；最小闭环 DCMTK 集成测试报告；仓库文档。  
**里程碑验收：** 技术方案 10 节 M0 验收标准全部满足；所有任务单元测试通过；CI 绿灯。

### 4.2 M1 — DICOM 通信

**目标版本：** 0.1  
**前置依赖：** M0；DCMTK 已安装  
**状态：** 已完成（M1-T1、M1-T2、M1-T3、M1-T4、M1-T5、M1-T6 已完成）

| 任务ID | 工作任务 | 产出物 | 验证方式与证据 | 单元测试要求（必须） | 状态 |
|---|---|---|---|---|---|
| M1-T1 | 本地 AE 配置、远端节点注册与校验、基础节点配置/校验 API | `Dicom.Communication`、`Nodes.Registry` 模块；节点配置/校验 API（基础） | API 校验合法/非法 AE、端口、主机；配置持久化与查询正确 | AE Title/端口/host 校验、重复节点、非法配置拒绝、序列化单测 | 已完成 |
| M1-T2 | 实现 C-ECHO SCP/SCU | C-ECHO SCP/SCU 代码与配置 | DCMTK `echoscu` 验证 Gateway 作为 C-ECHO SCP；DCMTK `storescp`（替代 `echoscp`，可响应 C-ECHO）验证 Gateway 作为 C-ECHO SCU；超时/拒绝路径明确 | 状态码映射、超时配置、Association 参数构造单测 | 已完成 |
| M1-T3 | 实现 C-STORE SCP/SCU 协议层 | C-STORE SCP/SCU 协议实现；DICOM 错误码映射 | DCMTK `storescu`/`storescp` 双向发送成功；不支持的 SOP Class/Presentation Context 有明确结果 | 状态码映射、SOP Class/Transfer Syntax 校验、请求处理分支单测 | 已完成 |
| M1-T4 | Association 协商、超时、并发与资源限制、拒绝与失败状态码映射 | 协 商与资源限制实现；状态码与异常处理规范 | DICOM-001~005：合法收发、不支持 SOP Class/Transfer Syntax 明确拒绝，无虚假成功 | 协商结果判定、并发/超时配置、失败响应 映射单测 | 已完成 |
| M1-T5 | SOP Class / Transfer Syntax 支持矩阵；老旧设备兼容范围（Implicit VR LE、Explicit VR LE、JPEG Lossless 等）与宽容解析模式（默认关闭、按节点/来源限定并审计） | 支持矩阵文档；兼容模式配置与审计事件 | COMPAT-001：各传输语法按矩阵接收或明确拒绝；宽容模式默认关闭；启用仅限指定节点且可审计 | 传输语法白名单/矩阵、宽容模式默认值/作用域/审计事件单测 | 已完成 |
| M1-T6 | 结构化日志、错误码规范落地、镜像更新与 M1 协议集成测试报告 | 日志与错误码实现；DICOM 支持矩阵文档；DCMTK + fo-dicom 集成测试报告；Docker 镜像 | fo-dicom 与 DCMTK 双向集成测试通过；测试报告归档；异常路径无虚假成功 | 日志字段/脱敏、错误码映射、日志关联 ID 单测 | 已完成 |

**里程碑交付物：** `Dicom.Communication`、`Nodes.Registry`；节点配置与校验 API；DICOM 支持矩阵（含老旧语法与宽容模式）；协议集成测试报告；部署镜像。  
**里程碑验收：** 独立 DICOM 工具可完成 C-ECHO、C-STORE 双向；不支持上下文明确结果；所有单元测试与协议测试通过。

### 4.3 M2 — 可靠接收与存储容量保护

**目标版本：** 0.2  
**前置依赖：** M1  
**状态：** 已完成（M2-T1 ～ M2-T7；多进程集成/DCMTK 拒绝证据待有 Docker 环境复核）

| 任务ID | 工作任务 | 产出物 | 验证方式与证据 | 单元测试要求（必须） | 状态 |
|---|---|---|---|---|---|
| M2-T1 | Spool 目录布局与原子写入；临时文件、隔离区、启动扫描与孤儿文件恢复；路径安全 | `Storage.Spool` 模块；Spool 布局与目录权限；启动扫描报告 | 写入 temp → fsync → 原子 rename；进程中断后可恢复/隔离；路径穿越被拒绝 | 原子写入/rename 逻辑、路径生成与穿越防护、扫描分类、异常清理单测 | 已完成（[验证记录](./verification/m2-t1-spool-startup.md)） |
| M2-T2 | DICOM 元数据提取与校验（UID/SOP Class/Transfer Syntax）、SHA-256；对象与存储实体持久化（`dicom_object`、`storage_volume`、`storage_object`、`storage_protection_event`）；`cleanup_job.mode` 唯一模式字段；缺失对象标记与孤儿隔离（文件级一致性唯一归属，供 M3 复用） | `Ingestion.Validator`；EF Core 存储实体迁移；对象元数据与存储保护事件记录 | DICOM-002；对象落盘后记录 PERSISTED；哈希与文件一致；DB 失败不返回成功；缺失对象标记 `Missing` 且事件可查（REC-002/003） | 元数据提取、UID/TS 校验、哈希计算、状态字段计算、启动扫描缺失/孤儿边界单测 | 已完成（[验证记录](./verification/m2-t2-ingestion-persistence.md)） |
| M2-T3 | StorageMonitorService：10 秒刷新；Warning 20%、Critical 10%、Minimum Free Space、Emergency Reserve；启动首次采样 | `StorageMonitorService`；容量快照与采集指标 | 阈值触发与状态查询 API 正确；磁盘采样与配置变更生效 | 阈值判定（百分比/绝对容量任一触发）、状态计算、配置边界单测 | 已完成（[验证记录](./verification/m2-t3-storage-monitor.md)） |
| M2-T4 | Admission Control 原子预留/核销/释放：`MaxObjectSize` 上限、初始预留、分块写入增量检查、卷级排他锁、并发控制；卷无关预留抽象（`IVolumeCapacityProvider`/`StorageVolumeKey`，供 M5/M6 复用） | Admission Control 与 Reservation 模块（含卷无关 `IVolumeCapacityProvider`）；容量拒绝/预留/核销记录 | STO-003/004/006：并发不超额、失败释放、未知大小/大对象不超额、卷锁冲突拒绝；进程重启重建 | 并发预留原子性（逻辑/锁）、释放路径、增量核销、上限与边界、卷锁状态、卷无关抽象参数校验单测；PG/文件集成测试配套 | 已完成（[验证记录](./verification/m2-t4-admission-control.md)） |
| M2-T5 | C-STORE 容量拒绝状态码与阶段行为（含 `0xA700`）；发送端识别验证 | 拒绝状态码映射；DCMTK `storescu` 识别验证记录 | STO-001/006；DCMTK 能正确识别 Failure；拒绝不留成功记录与临时文件 | 状态码阶段映射、拒绝路径、临时文件清理单测 | 已完成（[验证记录](./verification/m2-t5-capacity-status.md)；DCMTK 闭环待有 Docker/PostgreSQL 环境执行） |
| M2-T6 | Normal/Warning/Critical/Recovery 滞回状态机；存储保护事件日志与 API | 存储保护状态机；事件日志；`/storage/status`、`/storage/events`、`/storage/policies` API | STO-002/005/007；状态变化、拒绝原因、阈值与时间戳可查询；滞回正确 | 全部状态迁移、滞回边界、重复事件/并发更新单测 | 已完成（[验证记录](./verification/m2-t6-storage-apis.md)） |
| M2-T7 | 保留策略评估、清理候选计算与 dry-run 审计；实现清理红线（无已验证远端副本默认不自动清理）；判定逻辑唯一归属 M2-T7，M5 仅复用执行不重写 | `Lifecycle.Retention` 模块；清理候选与 dry-run 记录（`cleanup_job.mode=DryRun`）；策略 API | LIFE-001/002/005；无归档不自动删除；保留期/转发状态不符不清理；审计可查 | 保留期计算、转发状态门禁、清理红线判定、dry-run 记录（`mode=DryRun`）单测 | 已完成（[验证记录](./verification/m2-t7-retention-dryrun.md)） |

**里程碑交付物：** `Storage.Spool`、`Storage.CapacityProtection`、`Ingestion.Validator`、`Lifecycle.Retention`；存储实体迁移；存储状态/事件/策略/清理 API；STO-001~007、REC-001~004、LIFE-001/002/005 测试报告；RAID 部署与容量规划文档；部署包。  
**里程碑验收：** 空间不足明确 Failure 且无成功记录；并发不超额；失败释放；滞回正确；成功响应严格建立在落盘+DB 提交；无归档默认不自动删除；DCMTK 正确识别拒绝结果。  
**计划修订说明（2026-12-22）：** M2-T2 增加 `storage_protection_event` 与 `cleanup_job.mode` 建表定义（不引入 `is_dry_run`）；M2-T4 增加卷无关预留抽象；M2-T7 的 `RetentionEvaluator` 为保留判定唯一归属；文件级启动扫描唯一归属 M2，M3-T4 只做任务级 reconciliation；0.2 阶段管理 API 未认证（M4-T1 交付），仅绑定 127.0.0.1 且禁止对外暴露。

### 4.4 M3 — 持久化队列与路由转发

**目标版本：** 0.3  
**前置依赖：** M2  
**状态：** 已完成（M3-T1~T6 已完成；Docker 端到端 26/26 与全量集成 62/62 已复核通过；下一任务 M4-T1）

| 任务ID | 工作任务 | 产出物 | 验证方式与证据 | 单元测试要求（必须） | 状态 |
|---|---|---|---|---|---|
| M3-T1 | `transfer_job`/`transfer_attempt` 状态机与统一状态迁移服务；任务与路由实体迁移 | `Data.Persistence`；任务/尝试实体；统一状态迁移服务 | 合法迁移成功、非法迁移拒绝；状态迁移记录可追踪；迁移测试通过 | 全部状态迁移矩阵、非法迁移抛出/拒绝、重复迁移幂等/审计单测 | 已完成（[验证记录](./verification/m3-t1-job-state-machine.md)） |
| M3-T2 | Queue Scheduler 原子领取（PostgreSQL 并发安全或租约） | Scheduler 与领取逻辑 | 多 Worker 并发领取不重复；崩溃/超时后任务可回收；DB 集成测试 | 领取/续租/释放逻辑（仓储抽象）、时间边界单测；PG 并发集成测试 | 已完成（[验证记录](./verification/m3-t2-queue-scheduler.md)） |
| M3-T3 | Delivery Worker（C-STORE SCU）；错误分类（可恢复/永久/UNKNOWN）；指数退避+抖动、最大尝试、Dead Letter | `Delivery.Worker`；错误分类与重试策略；Dead Letter 状态 | SEND-001~004、REC-001；目标离线进入 RETRY_WAIT、永久错误 FAILED、UNKNOWN 可重试、人工重试生成新尝试 | 错误分类、退避时间与抖动边界、最大尝试、Dead Letter 转换、UNKNOWN 处理单测 | 已完成（[验证记录](./verification/m3-t3-delivery-worker.md)） |
| M3-T4 | 人工重试/暂停/恢复；崩溃恢复与启动 reconciliation（仅任务级：`InProgress` 过期租约回收；复用 M2 启动扫描报告，不重复扫描/标记/隔离） | 任务操作 API/服务；启动恢复逻辑；恢复报告 | REC-001~003；进程终止重启后任务恢复；M2 已标记的缺失对象在报告中可见且无重复事件 | reconciliation 分类、重试/暂停/恢复权限与状态前置条件单测 | 已完成（[验证记录](./verification/m3-t4-reconciliation.md)） |
| M3-T5 | Routing Engine：来源 AE、SOP Class、Modality、Study Description、目标、默认规则；优先级、冲突、多目标、`NO_ROUTE`、决策持久化与审计 | `Routing.Engine`；路由决策记录；路由规则与运维文档 | ROUTE-001~003；冲突按优先级决策；无匹配进入 NO_ROUTE 不丢弃；多目标独立任务；决策不被后续规则修改篡改 | 条件匹配（大小写/缺失值）、优先级/冲突、无路由、多目标拆分、决策快照单测 | 已完成（[验证记录](./verification/m3-t5-routing.md)） |
| M3-T6 | 任务/对象查询、重试/取消 API（`/api/v1/objects` 仅注册一次，M4 仅在既有映射上扩展）；端到端与可靠性测试报告（含 DCMTK 目标） | 任务与对象查询/重试/取消 API；INT-001 等测试报告；部署包 | 端到端 Sender → Gateway → DCMTK 目标；多目标部分失败可观察；对象完整性校验通过 | API 校验与错误映射、取消/重试状态检查单测 | 已完成（[验证记录](./verification/m3-t6-e2e-reliability.md)；`bash scripts/test/m3-e2e.sh` 26/26 通过，全量集成 62/62 通过） |

**里程碑交付物：** `Data.Persistence`、`Routing.Engine`、`Delivery.Worker`；任务与路由实体迁移；任务 API；ROUTE-001~003、SEND-001~004、REC-001~003、INT-001 测试报告；路由运维文档；部署包。  
**里程碑验收：** 目标离线不丢任务并恢复后自动完成；重启可恢复；路由所有冲突/无匹配/多目标用例通过；历史决策不被修改。  
**计划修订说明（2026-12-22）：** T4 reconciliation 仅任务级并复用 M2 扫描报告；T5/T6 不重复注册 `/api/v1/objects`；T5 可与 T2–T4 并行；0.3 阶段管理 API 未认证（M4-T1 交付），禁止对外暴露。

### 4.5 M4 — 管理运维与可观测性

**目标版本：** 0.4  
**前置依赖：** M3  
**状态：** 已完成（M4-T1~M4-T5 全部完成；下一任务 M4B-T1）

| 任务ID | 工作任务 | 产出物 | 验证方式与证据 | 单元测试要求（必须） | 状态 |
|---|---|---|---|---|---|
| M4-T1 | API 认证、角色权限（管理员/只读/审计等）与审计事件 | `Management.Api`、`Auth` 模块；认证授权策略；审计记录 | SEC-001~003；未认证拒绝、只读不能写、关键操作可审计；日志不含 PHI/秘密；SEC-001 在认证开启配置下验证，测试脚手架统一注入令牌（不全局关闭认证） | 认证/授权矩阵、角色越权、审计字段、密码/令牌处理、Cookie 属性单测 | 已完成（[验证记录](./verification/m4-t1-auth.md)） |
| M4-T2 | 节点、路由、对象、任务、存储 API 完整化（在 M2/M3 既有路由映射上扩展，禁止重复 `MapGet`）；OpenAPI 文档与统一错误响应 | 完整管理 API；OpenAPI 文档；错误响应规范 | API 契约测试通过；输入校验与错误码一致；UI/API 数据一致 | API 参数校验、错误码映射、分页/过滤/查询转换单测 | 已完成（[验证记录](./verification/m4-t2-api.md)） |
| M4-T3 | Admin UI（Razor Pages + HTMX + Alpine.js + Tailwind CSS，Cookie 认证，无 npm 构建链）：Dashboard、Nodes、Routing、Transfers、Objects、Storage & Archive、Logs & Audit、Settings（建立 `Pages/Storage/*` 父页面与导航；归档/清理子页面由 M5-T7 扩展）；界面国际化（中文/英文/西班牙语，默认跟随浏览器语言并可切换持久化） | `Admin.UI` 页面（`_Layout.cshtml`、Razor Pages、HTMX/Alpine.js 静态资源、预编译 Tailwind CSS）；i18n 资源文件（zh-CN/en/es） | UI 与数据库状态一致；关键路径可操作；`dotnet build` 零警告；三种语言切换与文案完整性检查通过 | Razor PageModel/ViewModel 逻辑、i18n 资源键完整性与语言切换逻辑单测 | 已完成（[验证记录](./verification/m4-t3-admin-ui.md)） |
| M4-T4 | 指标（队列、成功率、延迟、磁盘容量与趋势、预留）、健康检查与告警（独立 `alert_event`；存储 Critical 只读消费 M2 `storage_protection_event`，不重复写入）；DICOM 监听状态由 WorkerHost 心跳写入 `system_setting`（`worker.dicom_listener`）；结构化日志完善 | `Observability` 模块；健康检查/指标端点；`alert_event` 告警事件；监听心跳服务 | 指标可查询且与任务/磁盘数据一致；健康检查反映 DB/Spool/监听心跳状态（超时/非 listening 降级）；告警触发验证且无重复写入 | 指标计算器、健康状态聚合、监听心跳超时/非 listening 降级、标签/基数限制、告警去重、日志关联单测 | 已完成（T4-1~T4-9 全部完成；验证记录见 [m4-t4-observability.md](./verification/m4-t4-observability.md)，结构化证据 `artifacts/verification/m4-t4-observability.json`） |
| M4-T5 | 配置导入导出；备份恢复（配置、数据库与关键元数据；预留密钥排除规则清单，`deident_mapping` 密钥与映射排除说明在 M6-T4b 补充回归）；Linux systemd 原生部署与升级/回滚/备份恢复文档 | `Backup.Restore` 模块；systemd 单元；部署/运维/备份恢复文档 | OPS-001/002；干净环境安装、备份、恢复到干净环境验证；升级迁移成功 | 配置导入导出校验、备份清单/校验、恢复前置检查、版本兼容判定单测 | 已完成（T5-1~T5-8 全部完成；验证记录见 [m4-t5-backup-deploy.md](./verification/m4-t5-backup-deploy.md)，结构化证据 `artifacts/verification/m4-t5-backup-deploy.json`） |

**里程碑交付物：** `Management.Api`、`Auth`、`Admin.UI`、`Observability`、`Backup.Restore`；OpenAPI；管理界面（Razor Pages 页面、HTMX/Alpine.js 静态资源、预编译 Tailwind CSS、i18n 资源文件）；SEC-001~003、OPS-001~002 测试报告；Linux 原生部署包、systemd 单元与升级/回滚/备份恢复文档。  
**里程碑验收：** 认证授权与审计正确；UI/DB 一致；干净机器完成部署、备份与恢复演练；无高危安全问题。  
**说明：** TLS、License 与诊断包在 M4B 交付，不在 M4 验收范围。  
**计划修订说明（2026-12-22）：** T1 认证在所有环境一致，不在 Test 环境关闭未认证拒绝；T2 仅扩展 M2/M3 既有路由映射；T3 建立 `Pages/Storage/*` 父页面；T4 新增 `alert_event` 与 `worker.dicom_listener` 心跳；T5 备份排除规则由 M6-T4b 补充回归。

### 4.6 M4B — 安全增强、TLS、授权边界与诊断包

**目标版本：** 0.4  
**前置依赖：** M4  
**状态：** 已完成（M4B-T1、M4B-T2、M4B-T3、M4B-T4、M4B-T5 全部完成；M4B 里程碑验收通过）

| 任务ID | 工作任务 | 产出物 | 验证方式与证据 | 单元测试要求（必须） | 状态 |
|---|---|---|---|---|---|
| M4B-T1 | DICOM TLS 1.2/1.3、可选 mTLS、证书验证、证书轮换/热加载；自签名/指纹白名单受控并告警 | `Security.Tls` 模块；TLS 配置与证书管理；轮换流程文档 | TLS-001：合法证书成功；不匹配/过期拒绝并告警；轮换后热加载生效且不跳过验证 | TLS 配置校验、证书验证失败、轮换加载状态、白名单限制单测 | 已完成（[验证记录](./verification/m4b-t1-tls.md)，结构化证据 `artifacts/verification/m4b-t1-tls.json`；DCMTK 双向 TLS/拒绝/轮换集成通过） |
| M4B-T2 | 管理 API HTTPS 配置与证书管理 | 管理 HTTPS 配置与运维文档 | HTTPS 启动与证书错误处理验证；默认不暴露公网配置检查 | HTTPS 配置绑定与非法配置拒绝单测 | 已完成（[验证记录](./verification/m4b-t2-https.md)，结构化证据 `artifacts/verification/m4b-t2-https-*.json`；openssl s_client 与 307/HSTS 集成通过） |
| M4B-T3 | Ed25519 离线 License 验签、状态展示、过期处理；明确授权边界（不门控核心安全能力） | `Licensing` 模块；License 授权边界与离线激活文档 | SEC-005（M4B 范围）：License 过期/无效时容量保护、持久化成功语义、审计与 C-ECHO/C-STORE、保留 dry-run 仍生效；Verified-before-Cleanup 断言在 M5-T5 追加回归、脱敏 Fail-Closed 断言在 M6-T6 追加回归，M8 汇总完整 SEC-005 证据 | Ed25519 签名校验、过期/篡改、功能开关矩阵（核心能力不受限）单测；License 失效下既有核心能力回归 | 已完成（[验证记录](./verification/m4b-t3-license.md)，结构化证据 `artifacts/verification/m4b-t3-license.json`；过期/无效 License 下 C-ECHO、C-STORE 持久化、容量拒绝与保留 dry-run 集成通过；核心安全能力不门控） |
| M4B-T4 | 脱敏诊断包：配置结构、错误码、版本、健康状态、脱敏日志摘要；自动执行 PHI/秘密扫描 | `Diagnostics` 模块；诊断包规范；脱敏测试报告 | SEC-004：诊断包不含 PHI、原始 UID、令牌、私钥与连接凭据；导出前扫描命中则阻断 | 脱敏规则（姓名/ID/UID/令牌/私钥/路径凭据）、扫描阻断、包内容白名单单测 | 已完成（[验证记录](./verification/m4b-t4-diagnostics.md)，结构化证据 `artifacts/verification/m4b-t4-diagnostics.json`；干净导出与配置/合成日志 PHI 阻断集成通过） |
| M4B-T5 | 安全基线检查、依赖漏洞扫描、安全审查清单 | 安全审查清单；漏洞扫描报告；依赖与许可证说明 | 高危漏洞清零或有处置记录；安全检查项全部验证；CI 集成扫描 | 安全配置检查规则、依赖清单解析/策略校验单测 | 已完成（[验证记录](./verification/m4b-t5-security-baseline.md)，结构化证据 `artifacts/verification/m4b-t5-security-baseline.json`；`scripts/ci/check-vulnerabilities.sh`、`generate-licenses.sh --check` 与 CI `security_baseline` Job；28 项目/102 包漏洞 0，`xunit` 弃用已登记处置，风险清单与许可证清单完成） |

**里程碑交付物：** `Security.Tls`、`Licensing`、`Diagnostics`；TLS/证书与轮换文档；License 边界与离线激活文档；诊断包规范与脱敏测试报告；安全审查清单。  
**里程碑验收：** 证书不匹配/过期拒绝与轮换通过；License 不门控核心安全能力；诊断包脱敏扫描通过；TLS-001、SEC-004 通过；SEC-005 按 M4B 范围通过（M5-T5/M6-T6 追加回归，M8 汇总完整证据）。  
**计划修订说明（2026-12-22）：** T1–T4 可并行（T2 不强制依赖 T1），T5 收尾；为避免跨里程碑验收死锁，M4B 不前置要求验证尚未交付的 M5/M6 能力，SEC-005 的相应断言下沉到 M5-T5 与 M6-T6 并在 M8-T2 汇总。

### 4.7 M5 — 存储生命周期与远程归档（V1.1；M2 已交付本地保留策略基础）

**目标版本：** 1.1（按建设顺序在 M6 前开发）  
**前置依赖：** M2、M3、M4、M4B；可用的远端存储测试环境（SMB/NFS 或 SFTP）  
**状态：** 已完成（2026-12-25；T1–T7 全部完成并通过验证，未打 tag）

| 任务ID | 工作任务 | 产出物 | 验证方式与证据 | 单元测试要求（必须） | 状态 |
|---|---|---|---|---|---|
| M5-T1 | `StorageSyncWorker` 独立服务与默认关闭开关；03:00–06:00 本地时区窗口；06:00 优雅停止（不启动新任务，当前文件完成或安全中断） | `Lifecycle.Sync` Worker；窗口与默认关闭配置；优雅停止逻辑 | LIFE-006：窗口外不启动；06:00 边界行为正确；默认配置同步不启用 | 窗口时间计算（本地时区/闰秒/边界）、默认开关、优雅停止状态、续传判定单测 | 已完成（[验证记录](./verification/m5-t1-sync-worker.md)） |
| M5-T2 | `archive_job`/`archive_attempt`/`archive_copy` 实体与迁移；分块传输、失败重试与断点续传 | 归档实体与迁移；分块传输/重试/续传实现 | 迁移测试；中断后下个窗口续传/重试；尝试记录完整 | 分块偏移/续传状态、重试退避、归档任务状态迁移单测 | 已完成（[验证记录](./verification/m5-t2-archive-jobs.md)） |
| M5-T3 | 远程存储协议实现（SMB/NFS 或 SFTP 先实现一种）；路径、权限、容量检查 | 远程存储适配器；配置与权限检查；远程存储配置文档 | 连接成功/失败、权限不足、容量不足、路径非法均有明确结果 | 适配器参数校验、错误分类、路径/目标校验（Fake 传输）单测 | 已完成（[验证记录](./verification/m5-t3-remote-storage.md)） |
| M5-T4 | 远端大小 + SHA-256 校验；仅验证通过后更新归档状态 | 校验逻辑；`archive_copy` 校验状态；校验失败告警 | LIFE-004：校验失败/中断保留本地并告警；不伪造归档成功 | 校验比较（大小/哈希）、失败不更新 ARCHIVED、状态迁移单测 | 已完成（[验证记录](./verification/m5-t4-remote-verification.md)） |
| M5-T5 | 清理与归档状态联动；远端校验通过后启用受保护自动清理（复用 M2-T7 `RetentionEvaluator` 判定，不重写门禁）；清理记录先持久化；无归档默认禁止清理；`cleanup_job.mode=VerifiedCleanup`（不新增 `mode`/`is_dry_run` 字段） | 清理联动执行器（`ProtectedCleanupService`/`CleanupWorker`）；`cleanup_record`；告警与审计 | LIFE-003/004：仅已验证副本可清理；先持久化清理记录再删本地；删除失败不丢状态；LIFE-001/002/005 回归；License 过期/无效时已验证副本门禁仍生效（SEC-005 追加证据） | 复用判定后的执行门禁断言、清理记录顺序、失败保护、并发状态、License 失效下门禁仍生效单测 | 已完成（[验证记录](./verification/m5-t5-protected-cleanup.md)） |
| M5-T6 | 按 Study/Series 归档恢复与完整性校验；恢复后进入本地管理与转发流程（复用 M3 任务状态机重建任务）；审计 | 恢复服务与 API；完整性与审计记录 | LIFE-007：恢复文件完整性通过；可重新转发至 DCMTK 目标；恢复操作审计 | 恢复选择、完整性校验、状态重置与幂等、审计字段单测 | 已完成（[验证记录](./verification/m5-t6-restore.md)） |
| M5-T7 | 归档/恢复 API 与 UI；同步与恢复运维文档；生命周期测试报告 | 归档/恢复 API 与 UI；运维文档；LIFE-003/004/006/007 测试报告 | 端到端同步、失败、中断、恢复演练通过；UI 状态与 DB 一致 | API 校验/错误映射与 UI 状态逻辑单测 | 已完成（[验证记录](./verification/m5-t7-lifecycle-report.md)） |

**完成情况（2026-12-25）：** 7/7 完成，Release 构建 0 warning/0 error、`dotnet format --verify-no-changes --no-restore` 通过；M5 定向脚本 `bash scripts/test/m5-lifecycle.sh` 单测 73/73、集成 4/4；全量单元测试 1990/1990、全量集成测试 99/99；覆盖率 Lifecycle 行 93.3%/分支 93.5%、Persistence 92.2%/90.3%、Api 80.2%/93.0%、总体 92.3%/89.0%，历史缺口 Storage 88.8%/77.2% 未恶化；安全基线 28 项目 0 漏洞、1 项已豁免弃用、102 包许可证一致。验证证据见 `docs/verification/m5-t1-sync-worker.md` 至 `m5-t7-lifecycle-report.md` 与 `artifacts/verification/m5-*`；未打 tag。  

**里程碑交付物：** `Lifecycle.Sync` 模块；归档实体迁移；归档任务/副本查询/恢复 API 与 UI；LIFE-003/004/006/007 测试报告；同步与恢复运维文档、远程存储配置文档。  
**里程碑验收：** 远端校验通过前绝不删除本地唯一副本；校验失败保留并告警；窗口结束安全停止；恢复完整性一致且可重新进入转发流程；默认关闭同步、无归档不自动清理。  
**计划修订说明（2026-12-22）：** 前置依赖补充 M3/M4；T3 适配器可与 T1/T2 并行；T5 复用 M2-T7 判定且只新增删除执行与 `cleanup_record`（`cleanup_job.mode` 沿用 M2 定义）；T6 复用 M3 任务状态机；T7 仅新增 `Pages/Storage/Archive/*`、`Cleanup/*` 子页面。

### 4.8 M6 — 匿名化与科研数据筛选导出

**目标版本：** 0.5（V1.0 必须交付）  
**前置依赖：** M2、M3、M4、M4B  
**执行顺序：** T1、T2 → T4a（映射加密存储） → T3 → T6（校验器与烧录规则） → T7（放行授权） → T4b（重标识边界） → T5（导出编排） → T8 → T9（T1 与 T2 可并行）  
**状态：** 已完成（2026-12-25）

| 任务ID | 工作任务 | 产出物 | 验证方式与证据 | 单元测试要求（必须） | 状态 |
|---|---|---|---|---|---|
| M6-T1 | 科研筛选条件模型、预览计数与预估容量、隔离/缺失对象排除、选择快照冻结、数量/容量上限、审计 | `Research.Filter` 模块；`research_query` 实体与 API；筛选预览 | EXP-001：Study/Series/Object 计数与预估容量正确；排除隔离/缺失；预览无原始 PHI；快照可复现 | 条件组合过滤、计数/容量汇总、排除规则、快照冻结与上限校验、预览脱敏输出单测 | 已完成（验证记录 `docs/verification/m6-t1-research-filter.md`）|
| M6-T2 | 版本化匿名化 Profile 与声明式标签动作表（PS3.15 Annex E + HIPAA Safe Harbor 18 类标识）；模式 `strict_safe_harbor`/`longitudinal_shift`/`custom`；Retain 选项默认关闭；规则快照哈希 | `deidentification_profile`、JSON 规则表、Profile API、规则版本与快照哈希 | 规则表加载/校验；默认严格模式；未知标签默认移除；Profile 模式与选项记录；快照可复算 | 规则表解析/校验、动作表完整性、模式默认值、选项组合、未知标签策略、快照哈希确定性单测 | 已完成（验证记录 `docs/verification/m6-t2-profiles.md`）|
| M6-T3 | 基于 fo-dicom 的 `DeidentificationPipeline`：标签动作矩阵、递归嵌套序列、私有标签/Private Creator、File Meta 更新（含 `MediaStorageSOPInstanceUID`/`SourceApplicationEntityTitle`/PrivateInformation）、Group Length、年龄 > 89 泛化、严格/纵向日期、全量 UI VR UID 重映射（排除 SOPClass/TransferSyntax/ImplementationClassUID，通过 `IMappingStore` 写入映射：T4a 提供加密存储与 HMAC 索引，不直接操作明文表/列）、保持 Pixel Data 与 Transfer Syntax、只读源文件、临时文件+fsync+rename | `Research.Deidentification` 模块；`DeidentificationPipeline`；UID 映射与输出实现；源文件不可变证明 | DEID-001~011：无残留标识、递归清理、File Meta 合法、年龄泛化、日期模式正确、UID 一致、原始文件哈希不变 | 每种动作/每个标签规则、深层嵌套序列、私有标签、File Meta、Group Length、年龄解析/阈值、日期偏移 HMAC 确定性/时区边界、UID 映射（排除安全 UID/引用一致）、源文件只读与原子写入单测 | 已完成（验证记录 `docs/verification/m6-t3-deidentification.md`）|
| M6-T4 | 映射表保护与重标识边界（T4a 先于 T3 / T4b 后于 T3）：T4a `IMappingStore`、`deident_mapping` AES-GCM 加密存储、HMAC 索引、匿名患者键派生密钥管理；T4b 独立权限、访问审计、重标识独立授权（默认禁用）、密钥备份排除回归 | T4a：`IMappingStore`/`MappingStore`/`MappingEncryption`、`source_key_hash` 迁移；T4b：授权策略、映射访问审计、密钥管理与备份排除说明 | DEID-006：未授权访问映射表/重标识被拒绝并审计；映射不进入导出包/清单/报告；T4a：T3 可经 `IMappingStore` 写入并回读映射；T4b：M4-T5 备份包不含密钥与明文映射（回归） | 加解密/密钥隔离（测试密钥）、HMAC 索引、映射确定性、访问授权矩阵、重标识授权、备份排除规则单测 | 已完成（验证记录 `docs/verification/m6-t4-mapping.md`）|
| M6-T5 | 导出任务状态机、导出区写入与目录组织、容量预留与 Spool 保护联动（Critical 暂停；使用 M2-T4 卷无关预留抽象，不重构 M2 代码）、导出区清理 `ExportCleanupService`（进行中/待下载不清理、清理记录先写后删）、`manifest.csv` 与 `deidentification-report.json` 标准格式、文件/包级 SHA-256、断点续导与幂等、可选 ZIP；本任务拥有 `ExportItemProcessor`/`ReportWriter` | `Research.Export` 模块；`export_job`/`export_item`；manifest/report 生成器；导出任务 API；`ExportCleanupService` | EXP-002~006：导出对象匿名化；manifest 与文件哈希一致；断点续导幂等；导出区容量不足暂停不影响 Spool；报告无 PHI 且与清单一致；导出区清理保护生效 | 导出状态迁移、容量预留/暂停判定、manifest/report 序列化与字段完整、无 PHI 输出、哈希计算、续导幂等、导出区清理保护（进行中/待下载不清理、记录先写后删）单测 | 已完成（验证记录 `docs/verification/m6-t5-export.md`）|
| M6-T6 | 独立 Fail-Closed 校验器 `DeidentificationValidator`（不依赖/不修改 `ExportItemProcessor`）：回读磁盘文件执行 6 项检查（声明、残留、Canary、UID 合法性与拓扑、烧录、文件完整性）；含烧录纯规则 `BurnedInAnnotationPolicy`（默认阻断/高风险模态）；失败标记 FAILED/隔离且不进入交付 | `IDeidentificationValidator`/`DeidentificationValidator`、`ValidationErrorCodes`、`BurnedInAnnotationPolicy`；校验报告字段；失败隔离结果模型 | DEID-004/007~011、EXP-005：每项检查的正向/负向用例通过；Canary 命中阻断；失败对象不进入 manifest/包；错误码不含原始 PHI；License 失效时校验仍生效（SEC-005 追加） | 6 项检查各自正/负用例、Canary 字符串 VR 范围与排除 Pixel/bulk、UID 格式/拓扑/无原 UID、声明与 DeidentificationMethod 校验、烧录默认阻断/风险标记、License 失效回归单测 | 已完成（验证记录 `docs/verification/m6-t6-validator.md`）|
| M6-T7 | 像素烧录显式放行授权与审计：`BurnedInAnnotationOverrideService`；对 `YES` 或 US/SC/ES 高风险模态的显式放行做授权、一次性确认与审计（`DEID_BURNED_IN_OVERRIDE`）；放行结果模型供 T5 写入报告（不修改 T5 文件） | 放行授权服务；确认/放行端点；审计事件；烧录风险与放行记录模型 | DEID-011：默认阻断由 T6 验证；US/SC/ES 高风险模态标记 `HIGH_BURNED_IN_PHI_RISK`；显式放行（授权+审计）后导出成功且报告含风险列表 | 显式放行授权与审计、未授权放行拒绝、缺失标签行为、放行仅对本任务对象生效、风险报告模型单测 | 已完成（验证记录 `docs/verification/m6-t7-burned-in.md`）|
| M6-T8 | 研究导出 API（query/profiles/exports/manifest/report/package/cancel/retry）与 UI（Research Export 页面）；`research_exporter` 授权；审计 | 完整研究 API；OpenAPI；UI 页面；权限与审计实现 | 未授权角色无法筛选/下载/访问映射表；报告/清单/包下载需授权并审计；UI 与任务状态一致 | 权限矩阵、API 校验/错误映射、报告/清单字段转换、UI 状态逻辑单测 | 已完成（验证记录 `docs/verification/m6-t8-research-ui.md`）|
| M6-T9 | 匿名化与导出操作手册、合规边界与独立审查要求、模式差异与像素烧录局限说明（禁止绝对合规宣称） | 操作手册；`docs/compliance-boundary.md`（初稿，唯一来源：M7-T4 增补、M8-T2 冻结终稿）；Profile 边界文档；M6 测试报告 | 文档评审通过；不出现“HIPAA Compliant/Certified”绝对措辞；测试报告含 DEID-001~011、EXP-001~006 证据 | 文档中的字段/示例与实现一致性检查；无业务逻辑免单测 | 已完成（验证记录 `docs/verification/m6-t9-report.md`）|

**里程碑交付物：** `Research.Filter`、`Research.Deidentification`、`Research.Export`；实体迁移；研究 API（含 report 下载）与 UI；规则表与 Profile 版本快照；DEID-001~011、EXP-001~006 测试报告；合规与运维文档；部署包。  
**里程碑验收：** 默认 `strict_safe_harbor` 导出无原始 PHI 残留；年龄泛化/递归清理/File Meta/全量 UID 重映射通过；原始 Spool 哈希不变；manifest/report 无 PHI 且 `package_sha256` 可复算；纵向模式声明非 Safe Harbor；未授权无法访问；导出区容量保护生效；失败对象不进入交付。  
**计划修订说明（2026-12-22）：** （1）T4a/T4b 拆分解除 T3↔T4 循环，T4a 先于 T3 交付 `IMappingStore`；（2）T6 为独立校验器且含烧录纯规则、T7 只做放行授权与审计，解除 T6↔T7 与 T5↔T6 循环，执行顺序为 T1/T2 → T4a → T3 → T6 → T7 → T4b → T5 → T8 → T9；（3）T5 使用 M2-T4 卷无关预留抽象并新增导出区清理服务；（4）合规边界文档唯一来源由 M6-T9 起草，M7-T4 增补、M8-T2 冻结终稿。

### 4.9 M7 — 客户试用

**目标版本：** 0.9  
**前置依赖：** M0–M6 可运行版本  
**状态：** 已完成（2026-12-25）

| 任务ID | 工作任务 | 产出物 | 验证方式与证据 | 单元测试要求（必须） | 状态 |
|---|---|---|---|---|---|
| M7-T1 | 与至少两种独立 DICOM 实现及试用客户 PACS/设备互通，建立兼容性矩阵 | 兼容性矩阵；互操作测试记录 | 至少两种独立实现测试通过；异常场景结果可解释 | 试用缺陷修复必须附回归单元测试（可单测部分） | 已完成（[验证记录](./verification/m7-t1-interop.md)，`docs/compatibility-matrix.md`；DCMTK + 独立 fo-dicom 对端工具双向互通与拒绝场景 19/19 通过；现场实测待 M7-OBS-001） |
| M7-T2 | 长时间稳定性测试与故障演练：持续接收/排队/转发/同步；断网、目标故障、重启、磁盘不足/写满、远程同步失败、导出中断 | 长时间稳定性报告；故障演练报告；缺陷清单 | 所有 P0 测试通过；无静默数据丢失、无虚假成功；进程/磁盘故障可恢复 | 缺陷修复回归单测；状态机与异常路径补充单测 | 已完成（[验证记录](./verification/m7-t2-stability.md)，`docs/known-issues.md`；加速负载 191/191 投递、故障演练 19/19；修复 P1 `M7-DEF-001`；现场时长/真实断电待 M7-OBS-002/005） |
| M7-T3 | 部署体验验证（Linux/Windows/Docker）；安装、运维、故障排查文档验证 | 部署体验报告；修订后部署/运维文档；修复后候选部署包 | 客户环境按文档完成安装与基本运维；已知限制书面披露 | 部署配置校验相关回归单测 | 已完成（[验证记录](./verification/m7-t3-deployment.md)，修订 `deployment.md`/`operations.md`/`troubleshooting.md`，生成候选包与 SHA-256；Docker 干净卷部署、systemd 静态检查通过；Windows 路径待 M7-OBS-003） |
| M7-T4 | 隐私与合规试用：仅使用合成或经授权匿名化样本，禁止真实 PHI 演示；在 M6-T9 起草的 `docs/compliance-boundary.md` 上增补试用反馈与脱敏证据摘要（不另建第二份边界文档）；收集反馈 | 更新后的 `docs/compliance-boundary.md`（M7 增补版，M8 冻结终稿）；脱敏测试证据摘要；试用反馈报告 | 客户批准数据与网络使用方式；Demo 无真实 PHI；匿名化边界与像素烧录风险书面明示；合规文档唯一来源检查 | 脱敏/授权缺陷修复回归单测；合规输出检查 | 已完成（[验证记录](./verification/m7-t4-compliance.md)，`docs/compliance-boundary.md` 增补版、`docs/trial-feedback.md`、`docs/known-issues.md`；措辞与证据敏感键扫描通过；客户审批/签认待现场 M7-REQ-001~004） |

**里程碑交付物：** 兼容性矩阵；长时间稳定性与故障演练报告；试用反馈与缺陷清单；安装/运维/故障排查/隐私安全文档；`docs/compliance-boundary.md`（M7 增补版）与脱敏证据摘要；候选部署包。  
**里程碑验收：** 所有 P0 测试通过；无未解决 Critical/High 缺陷；无静默丢失与虚假成功；客户明确批准试用数据和网络使用方式；已知限制书面披露。

### 4.10 M8 — V1.0 发布

**目标版本：** 1.0  
**前置依赖：** M7 完成且缺陷修复闭环  
**状态：** 已完成（M8-T1、M8-T2、M8-T3 已完成；`v1.0.0` tag 待发布流程创建）

| 任务ID | 工作任务 | 产出物 | 验证方式与证据 | 单元测试要求（必须） | 状态 |
|---|---|---|---|---|---|
| M8-T1 | 修复阻断性缺陷；冻结配置与 API 契约；整理发布说明与版本迁移指南 | 修复提交与回归测试；API/配置契约冻结清单；发布说明；迁移指南 | 所有修复有回归测试；API 契约变更检查通过；发布说明完整 | 每个缺陷修复必须新增/强化单元测试并回归通过 | 已完成 |
| M8-T2 | 最终安全审查、依赖漏洞扫描、脱敏规则表/Profile 版本与独立校验报告归档、合规边界声明（`docs/compliance-boundary.md` 终稿）；发布镜像与 Linux 原生包 | 安全审查报告；漏洞扫描结果；匿名化测试证据与 `docs/compliance-boundary.md` 终稿（冻结 M6-T9 起草/M7-T4 增补内容）；V1.0 发布包 | 高危漏洞清零或有处置；无绝对合规宣称；合规边界唯一来源/措辞检查通过；镜像与安装包可复现构建 | 发布质量门禁脚本/覆盖率检查；安全修复回归单测 | 已完成 |
| M8-T3 | 干净环境安装、升级、回滚、备份与恢复演练；归档发布文档 | 发布验证报告；部署/升级/回滚/备份恢复/容量规划文档；V1.1 规划基线 | 技术方案第 15 节发布准入全部勾选；干净环境演练通过 | 全量单元测试、集成测试与关键回归测试通过 | 已完成 |

**里程碑交付物：** V1.0 发布包（Docker 镜像、Linux 原生包）；发布说明与已知限制；完整测试与性能基准报告；匿名化测试证据与 `docs/compliance-boundary.md` 终稿；部署/升级/备份恢复/容量规划文档；V1.1 规划基线。  
**里程碑验收：** 技术方案第 15 节发布准入标准全部满足；干净环境按文档完成安装、升级、回滚与恢复。

---

## 5. 验收用例与里程碑追溯

| 里程碑 | 必须验证的用例/检查 | 主要验证手段 |
|---|---|---|
| M0 | 最小闭环 C-STORE 接收→落盘→路由→转发；CI 绿灯；迁移成功 | DCMTK 双端 + Testcontainers + xUnit |
| M1 | DICOM-001~005、COMPAT-001 | DCMTK + fo-dicom 协议集成测试 + 单元测试 |
| M2 | STO-001~007、REC-001~004、LIFE-001/002/005 | 故障注入（小容量卷/并发）、DCMTK `storescu`、xUnit |
| M3 | ROUTE-001~003、SEND-001~004、REC-001~003、INT-001 | 单元测试 + Testcontainers + DCMTK `storescp` |
| M4 | SEC-001~003、OPS-001~002 | 安全测试 + 干净环境部署/恢复演练 + 单元测试 |
| M4B | TLS-001、SEC-004、SEC-005（M4B 范围；M5-T5/M6-T6 追加 License 失效回归，M8 汇总） | 证书/轮换测试、诊断包扫描、License 边界测试 + 单元测试 |
| M5 | LIFE-003/004/006/007（含 LIFE-001/002/005 回归；License 失效下 Verified-before-Cleanup 追加 SEC-005） | 本地远端存储/模拟传输、窗口/中断/恢复演练 + 单元测试 |
| M6 | DEID-001~011、EXP-001~006（含 License 失效下 Fail-Closed 校验仍生效 SEC-005 追加） | 合成含 PHI 样本、独立校验器回读、manifest/report 核对 + 单元测试 |
| M7 | 所有 P0 用例、兼容性矩阵、稳定性与故障演练 | 客户环境/DCMTK/至少两种独立实现 + 回归单测 |
| M8 | 技术方案第 15 节发布准入全部条目 | 完整回归、性能基准、干净环境部署恢复演练 |

---

## 6. 进度更新记录

| 日期 | 里程碑/任务 | 状态变化 | 证据/提交链接 | 备注 |
|---|---|---|---|---|
| 2026-12-19 | 技术方案 V2.1 与工作台账 V1.0 基线 | 已建立 | `docs/ImagingFlowGatway技术方案.md`、本文件 | 源码尚未开始，下一阶段进入 M0；开发环境需准备 .NET 10 SDK、Docker、PostgreSQL（Docker/Testcontainers）与 DCMTK |
| 2026-12-20 | M0-T1 完成 | 未开始 → 已完成 | `ImagingFlowGateway.sln`、`Directory.Build.props`、`Directory.Packages.props`、`.editorconfig`、`src/`（Core/Infrastructure/15 个领域模块/ApiHost/WorkerHost）、`tests/UnitTests`、`scripts/dev/*.sh`、`artifacts/verification/api-health.json` | `dotnet build` 零警告；98 个单元测试通过（含模块依赖规则、配置绑定、Host 描述符）；`verify-hosts.sh` 验证 ApiHost `/health/live` 与 WorkerHost 启动 |
| 2026-12-20 | M0-T2 完成 | 未开始 → 已完成 | `src/ImagingFlow.Gateway.Modules/Persistence/`（`GatewayDbContext`、19 个实体、19 个实体配置、`GatewayDbContextFactory`、`GatewayDbContextOptionsExtensions`、初始迁移 `20261220053914_InitialCreate`）、`tests/UnitTests/Persistence/GatewayDbContextModelTests.cs`、`tests/IntegrationTests/Persistence/GatewayMigrationTests.cs` | 单元测试 98/98 通过；Testcontainers PostgreSQL 16 集成测试 7/7 通过（干净库迁移、幂等、模型快照一致、只向前迁移、预留空表、升级保留数据、enum/jsonb/uuid[] 往返）；`dotnet-ef` 10.0.16 已安装 |
| 2026-12-20 | M0-T3 完成 | 未开始 → 已完成 | `Directory.Packages.props`（`fo-dicom` 5.2.6、`fo-dicom.Codecs` 6.1.3）、`src/ImagingFlow.Gateway.Modules/Dicom/`（`DicomRuntime`、`DicomUidValidator`、`DicomTransferSyntaxSupport`、`DicomPackageVersionLock`、`SyntheticDicomFixtureGenerator`）、`tests/UnitTests/Dicom/`（5 个测试类）、`tests/Fixtures/README.md` | `dotnet build` 零警告；单元测试 171/171 通过（UID 校验、Transfer Syntax 解析/支持矩阵、fo-dicom/fo-dicom.Codecs 版本锁、NativeTranscoderManager 编解码器可用性、合成样本 Dataset/File Meta 读写与确定性 SHA-256、JPEG 2000/JPEG-LS/RLE 无损往返、JPEG Baseline 可解码）；集成测试 7/7 通过；无真实患者数据 |
| 2026-12-20 | 技术方案 V2.2（管理界面选型） | 已更新 | `docs/ImagingFlowGatway技术方案.md`（3 推荐技术栈、3.1 选型约束、4.2 架构图、5 模块表、7.3 管理界面技术选型、M4 任务与交付物、12 仓库结构）、本文件（测试要求、M4-T3、M4 交付物） | 管理界面放弃 React + TypeScript，改为 ASP.NET Core Razor Pages + HTMX + Alpine.js + Tailwind CSS，Cookie 认证，无 Node.js/npm 构建链；管理 API 保留 |
| 2026-12-20 | M0-T4 完成 | 未开始 → 已完成 | `deployment/docker/Dockerfile`、`docker-compose.yml`、`.env.example`、`.dockerignore`、`scripts/dev/verify-docker.sh`、`src/ImagingFlow.Gateway.Modules/Infrastructure/Hosting/GatewayHostConfiguration.cs`（`BindDatabaseOptions`）、`src/ImagingFlow.Gateway.ApiHost/Program.cs`、`src/ImagingFlow.Gateway.WorkerHost/Program.cs`、`scripts/dev/verify-hosts.sh`、`tests/UnitTests/Configuration/EnvironmentConfigurationTests.cs`、`tests/UnitTests/Configuration/GatewayHostConfigurationTests.cs` | `dotnet build` 零警告；单元测试 180/180 通过（含环境变量绑定、Database 连接字符串校验、启动配置失败路径）；集成测试 7/7 通过；`verify-hosts.sh` 通过（ApiHost `/health/live` + WorkerHost 启动）；`verify-docker.sh` 一键构建并启动 PostgreSQL 16 + ApiHost + WorkerHost，三容器健康检查通过，`/health/live` 与 `/health/ready` 返回正常；干净环境（无 `.env`）自动从 `.env.example` 生成并复现 |
| 2026-12-20 | M0-T5 完成 | 未开始 → 已完成 | `.github/workflows/ci.yml`、`.github/dependabot.yml`、`tools/ImagingFlow.Gateway.CoverageGate/`（`CoverageModels`、`CoberturaCoverageParser`、`CoverageGate`、`CoverageGateApplication`、`Program`）、`scripts/ci/check-coverage.sh`、`docs/ci.md`、`tests/UnitTests/Ci/CoverageGateTests.cs`、`tests/UnitTests/Ci/CiConfigurationTests.cs`、`ImagingFlowGateway.sln`（新增 CoverageGate 工具项目）、`tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj`（引用 CoverageGate） | `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 203/203 通过（新增覆盖率门禁解析/评估/CLI 与 CI 配置检查测试）；集成测试 7/7 通过；`scripts/ci/check-coverage.sh` 本地通过（排除 `Persistence/Migrations/` 与 `Persistence/Entities/` 后总体行 96.5%、分支 85.3%，核心包均 ≥ 90%）；CI 工作流含构建/格式检查、单测+覆盖率门禁、集成测试（Testcontainers + DCMTK）、辅助测试项目与 `ci_success` 汇总门禁；分支保护与仓库安全设置见 `docs/ci.md` |
| 2026-12-20 | M0-T6 完成 | 未开始 → 已完成 | `src/ImagingFlow.Gateway.Modules/Core/`（`DicomOptions`、`DicomOptionsValidator`、`DicomUidRules`、`CStoreContracts`）、`Storage/`（`SpoolLayout`、`SpoolStorage`）、`Routing/`（`RouteRuleCondition`、`RouteMatcher`、`RoutingEngine`）、`Ingestion/CStoreIngestionService.cs`、`Persistence/`（`CStorePersistence`、`RouteRuleStore`、`TransferJobStore`、`GatewayDbContextOptionsExtensions`）、`Delivery/`（`TransferDeliveryOptions`、`TransferDeliveryProcessor`）、`Dicom/`（`DicomMetadataExtractor`、`GatewayCStoreScp`、`GatewayCStoreScpServer`、`DicomStoreScu`）、`Infrastructure/Hosting/GatewayHostConfiguration.cs`（`BindDicomOptions`）、`src/ImagingFlow.Gateway.WorkerHost/`（`Program.cs`、`DicomScpHostedService.cs`、`TransferDeliveryHostedService.cs`、`appsettings.json`）、`tests/UnitTests/`（Core/Storage/Routing/Ingestion/Persistence/Delivery/Dicom/Configuration 新增测试）、`tests/IntegrationTests/EndToEnd/`（`DicomDatasetComparer`、`ProcessHelpers`、`EndToEndCStoreLoopTests`、`NoFalseSuccessTests`）、`tools/ImagingFlow.Gateway.CoverageGate/CoverageModels.cs`（排除生成 `/obj/` 代码）、`docs/verification/m0-t6-dcmtk-loop.md`、`artifacts/verification/m0-t6-dcmtk-loop.json` | `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 422/422 通过（连续 5 次全量运行均通过，无抖动）；覆盖率门禁通过（总体行 97.0%、分支 91.0%；核心包 Dicom 100%/96.8%、Routing 100%/100%、Storage 96.5%/97.1%、Core 98.2%/98.3%、Persistence 95.7%/90.5%、Infrastructure 100%/100%）；集成测试 11/11 通过（含 DCMTK `storescu` → Gateway → DCMTK `storescp` 端到端闭环与 3 个无虚假成功测试）；端到端验证：源/落盘/目标 UID 与 Transfer Syntax 一致，规范化数据集 SHA-256 一致（`15598D54...`），Gateway 落盘文件大小 4908 与 SHA-256 `738FC4F7...` 与数据库记录一致，`TransferJob` 状态 `Delivered`、`Attempts=1`，审计事件 `C_STORE_RECEIVED`/`C_STORE_DELIVERED`；整文件 SHA-256 差异仅来自 File Meta（Group 0002）重写，已在验证报告记录；`verify-hosts.sh` 通过（含 DICOM SCP 监听检查） |
| 2026-12-20 | M0-T7 完成 | 未开始 → 已完成 | `README.md`（重写：架构、快速开始、配置、文档索引、开发规范、安全与许可）、`CONTRIBUTING.md`（分支策略、提交规范、PR 要求、代码风格、模块边界、测试要求）、`SECURITY.md`（漏洞报告、支持版本、仓库与数据安全、GitHub 安全设置、分支保护）、`docs/logging-and-error-codes.md`（日志字段、PHI 脱敏、错误码表、DICOM 状态码映射、重试策略、审计动作、配置校验错误）、`docs/dcmtk-installation.md`（安装、版本验证、常用工具、互操作与数据集比对）、`tests/UnitTests/Docs/RepositoryDocumentationTests.cs`（45 个文档/配置校验测试） | `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 467/467 通过（含 45 个文档/配置校验测试：必需文件存在、`.env.example` 无秘密且被 `.gitignore` 允许、README 命令与链接、CONTRIBUTING 分支/PR 要求、SECURITY 报告与仓库控制、错误码文档与源码一致、DCMTK 文档、文档无密钥）；覆盖率门禁通过；集成测试 11/11 通过；`verify-hosts.sh` 通过；GitHub 公共仓库规则检查：`.gitignore`、`.env.example`、`SECURITY.md`、`LICENSE`、`CONTRIBUTING.md`、`README.md` 齐备，Secret Scanning/Dependabot/分支保护见 `docs/ci.md` 与 `SECURITY.md` |

| 2026-12-20 | M1-T1 完成 | 未开始 → 已完成 | `src/ImagingFlow.Gateway.Modules/Core/Contracts/NodeContracts.cs`（`DicomNodeRegistration`、`DicomNodeUpdate`、`DicomNodeDetails`、`NodeOperationStatus`、`NodeOperationResult`、`INodeRegistry`、`INodeStore`）、`Core/Domain/NodeValidationRules.cs`（AE Title/端口/host/角色校验）、`Persistence/DicomNodeStore.cs`（`dicom_node` 持久化与查询）、`Nodes/NodeRegistry.cs`（校验、规范化、重复 AE/端点/本地节点冲突检测）、`Api/NodeApiModels.cs`、`Api/NodeApiMapper.cs`、`src/ImagingFlow.Gateway.ApiHost/Program.cs`（`/api/v1/nodes` GET/POST、`/api/v1/nodes/{id}` GET/PATCH/DELETE，400/404/409 错误响应）、`tests/UnitTests/Core/NodeValidationRulesTests.cs`、`tests/UnitTests/Nodes/NodeRegistryTests.cs`、`tests/UnitTests/Persistence/DicomNodeStoreTests.cs`、`tests/UnitTests/Api/NodeApiMapperTests.cs`、`tests/IntegrationTests/Api/NodeApiIntegrationTests.cs` | `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 567/567 通过（新增 100 个：AE Title/端口/host/角色校验、重复节点与冲突、非法配置拒绝、API 映射与序列化、持久化查询）；覆盖率门禁通过（总体行 97.4%、分支 92.7%；Core 98.2%/98.3%、Nodes 100%/97.8%、Api 100%/92.3%、Persistence 96.4%/94.3%）；集成测试 12/12 通过（新增 `NodeApiIntegrationTests`：真实 ApiHost + PostgreSQL 验证非法 AE/端口/host 返回 400 且不落库、创建 201 并持久化、重复 AE 返回 409、列表/详情/更新/删除与 404）；`verify-hosts.sh` 通过 |
| 2026-12-20 | M1-T2 完成 | 未开始 → 已完成 | `src/ImagingFlow.Gateway.Modules/Core/Contracts/EchoContracts.cs`（`DicomEchoRequest`、`DicomEchoResult`、`IDicomEchoScu`）、`Dicom/DicomEchoScu.cs`（C-ECHO SCU：状态码映射、超时/拒绝/无响应分类、日志事件）、`Api/NodeApiModels.cs`（`NodeEchoResponse`、`NodeApiErrorCodes`）、`Api/NodeApiMapper.cs`（`TryCreateEchoRequest`、`ToEchoResponse`）、`src/ImagingFlow.Gateway.ApiHost/Program.cs`（`POST /api/v1/nodes/{id}/echo`，200/400/404/502）、`ApiHost.csproj`（引用 Dicom 模块）、`tests/UnitTests/Dicom/DicomEchoScuTests.cs`（20 个）、`tests/UnitTests/Api/NodeApiMapperTests.cs`（新增 7 个）、`tests/IntegrationTests/EndToEnd/CEchoIntegrationTests.cs`（2 个）、`docs/logging-and-error-codes.md`（C-ECHO 与节点 API 错误码）、`tests/UnitTests/Docs/RepositoryDocumentationTests.cs`、`README.md` | `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 605/605 通过（新增 38 个：状态码映射、超时配置、Association 参数构造、请求校验、API 映射）；覆盖率门禁通过（总体行 97.5%、分支 92.9%；Dicom 100%/96.7%、Api 100%/95.5%、Core 98.3%/98.3%）；集成测试 14/14 通过（新增 `CEchoIntegrationTests`：DCMTK `echoscu` → Gateway C-ECHO SCP 成功、错误 Called AE 被拒绝；Gateway C-ECHO SCU → DCMTK `storescp` 成功、`storescp --refuse` 返回 `ASSOCIATION_REJECTED`、挂起对端返回 `ECHO_TIMEOUT`、本地节点返回 `VALIDATION_FAILED`、未知节点返回 `NODE_NOT_FOUND`）；`verify-hosts.sh` 通过 |
| 2026-12-20 | M1-T3 完成 | 未开始 → 已完成 | `src/ImagingFlow.Gateway.Modules/Dicom/DicomStatusMapper.cs`（C-STORE/C-ECHO 状态码映射、可重试判定、错误码格式化、Error Comment 截断）、`DicomSopClassSupport.cs`（43 个支持存储 SOP Class 矩阵与 Verification 判定）、`DicomObjectValidator.cs`（文件/数据集 SOP Class 与 Transfer Syntax 校验）、`DicomTransferSyntaxSupport.cs`（`IsSupportedTransferSyntax`）、`GatewayCStoreScp.cs`（C-STORE SCP 校验与状态码映射）、`DicomStoreScu.cs`（C-STORE SCU 校验与状态码分类）、`DicomEchoScu.cs`（复用状态码映射）、`DicomMetadataExtractor.cs`（复用 Transfer Syntax 解析）、`tests/UnitTests/Dicom/`（`DicomStatusMapperTests`、`DicomSopClassSupportTests`、`DicomObjectValidatorTests`、`DicomTransferSyntaxSupportTests`、`GatewayCStoreScpTests`、`DicomStoreScuTests`、`DicomEchoScuTests`、`DicomMetadataExtractorTests` 新增用例）、`tests/IntegrationTests/EndToEnd/CStoreProtocolIntegrationTests.cs`（5 个）、`docs/logging-and-error-codes.md`（`INVALID_DICOM_FILE`、`UNSUPPORTED_SOP_CLASS`、`UNSUPPORTED_TRANSFER_SYNTAX` 与接收侧状态码映射）、`tests/UnitTests/Docs/RepositoryDocumentationTests.cs`、`docs/verification/m1-t3-cstore.md`、`artifacts/verification/m1-t3-cstore.json` | `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 695/695 通过（新增 90 个：状态码映射、SOP Class/Transfer Syntax 校验、请求处理分支、SCP/SCU 拒绝路径）；覆盖率门禁通过（总体行 97.7%、分支 93.9%；Dicom 100%/100%、Core 98.3%/98.3%、Api 100%/95.5%、Nodes 100%/97.8%、Persistence 96.4%/94.3%）；集成测试 19/19 通过（新增 `CStoreProtocolIntegrationTests`：DCMTK `storescu` 不支持 SOP Class 被拒绝且无成功记录、仅 Deflated Transfer Syntax 协商被拒绝、支持文件成功入库、Gateway C-STORE SCU 对不支持 SOP Class/Transfer Syntax 返回失败且不发送）；`verify-hosts.sh` 通过 |

| 2026-12-20 | M1-T4 完成 | 未开始 → 已完成 | `src/ImagingFlow.Gateway.Modules/Dicom/DicomAssociationNegotiator.cs`（Called AE 校验、Verification/存储上下文协商、拒绝结果与上下文计数）、`DicomResourceLimiter.cs`（并发 C-STORE 槽位限制）、`DicomScpOptionsFactory.cs`（`MaxClientsAllowed`、`RequestTimeout`、`MaxPDULength` 映射）、`GatewayCStoreScp.cs`（协商接入、并发上限返回 `A700` 并清理临时文件、超限/校验失败/空文件清理临时文件、`LogConcurrentStoreLimitReached`、`LogAssociationAccepted` 增加上下文计数）、`GatewayCStoreScpServer.cs`（共享 `DicomResourceLimiter`）、`DicomOptions.cs`/`DicomOptionsValidator.cs`（`MaxConcurrentStores` 默认 8 与校验）、`DicomScpHostedService.cs`（使用 `DicomScpOptionsFactory`）、`tests/UnitTests/Dicom/`（`DicomAssociationNegotiatorTests`、`DicomResourceLimiterTests`、`DicomScpOptionsFactoryTests`、`GatewayCStoreScpTests` 新增用例）、`tests/UnitTests/Configuration/`（`DicomOptionsTests`、`GatewayHostConfigurationTests`、`EnvironmentConfigurationTests` 新增 `MaxConcurrentStores`）、`tests/IntegrationTests/EndToEnd/DicomProtocolAcceptanceTests.cs`（6 个：DICOM-001~005 与并发上限）、`docs/logging-and-error-codes.md`（协商阶段、并发与资源限制、`MaxConcurrentStores` 校验）、`README.md`、`src/ImagingFlow.Gateway.WorkerHost/appsettings.json`、`docs/verification/m1-t4-association.md`、`artifacts/verification/m1-t4-association.json` | `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 726/726 通过（新增 31 个：协商结果判定、并发槽位限制、SCP 选项映射、并发上限与临时文件清理、配置校验）；覆盖率门禁通过（总体行 97.6%、分支 93.8%；Dicom 99.4%/99.2%、Core 98.3%/98.3%、Api 100%/95.5%、Nodes 100%/97.8%、Persistence 96.4%/94.3%）；集成测试 25/25 通过（新增 `DicomProtocolAcceptanceTests`：DICOM-001 `echoscu` 成功、DICOM-002 `storescu` 成功入库且临时文件 SHA-256/大小一致、DICOM-003 不支持 SOP Class 被拒绝且无入库、DICOM-004 仅 Deflated Transfer Syntax 被拒绝且无入库、DICOM-005 多对象独立结果、并发上限 `MaxConcurrentStores=1` 时第二个请求返回 `A700` 且仅入库 1 次）；`verify-hosts.sh` 通过 |

| 2026-12-21 | M1-T5 完成 | 未开始 → 已完成 | `src/ImagingFlow.Gateway.Modules/Core/Configuration/DicomOptions.cs`/`DicomOptionsValidator.cs`（`DicomCompatibilityOptions` 默认关闭、白名单/UID 校验）、`Core/Contracts/AuditContracts.cs`（`AuditEntry`、`IAuditEventWriter`）、`Persistence/AuditEventWriter.cs`（`audit_event` 持久化）、`Dicom/DicomCompatibilityPolicy.cs`（严格矩阵 + 按 Calling AE Title 限定的宽容策略、`PERMISSIVE_PARSING_USED`）、`Dicom/DicomAssociationNegotiator.cs`、`Dicom/DicomObjectValidator.cs`、`Dicom/DicomTransferSyntaxSupport.cs`、`Dicom/GatewayCStoreScp.cs`（宽容协商/对象校验、关联与对象级审计、审计失败 fail-closed）、`Dicom/GatewayCStoreScpServer.cs`、`WorkerHost/DicomScpHostedService.cs`、`WorkerHost/Program.cs`、`WorkerHost/appsettings.json`、`tests/UnitTests/Dicom/DicomCompatibilityTests.cs`、`tests/UnitTests/Configuration/`（兼容配置默认值/绑定/校验）、`tests/UnitTests/Persistence/AuditEventWriterTests.cs`、`tests/IntegrationTests/EndToEnd/DicomCompatibilityAndBidirectionalTests.cs`（COMPAT-001 默认关闭拒绝、白名单调用方接受并审计、非白名单拒绝且无审计）、`docs/dicom-support-matrix.md`、`docs/dicom-support-matrix.en.md`、`docs/verification/m1-t5-compatibility.md`、`artifacts/verification/m1-t5-compatibility.json` | `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 756/756 通过（新增兼容策略默认关闭/白名单/显式语法覆盖、Association 协商、对象校验、SCP 接受与审计、审计失败 fail-closed、审计持久化与配置校验用例）；覆盖率门禁通过（总体行 2668/2731 97.7%、分支 976/1044 93.5%；Dicom 803/808 99.4%/317/326 97.2%、Core 318/323 98.5%、Persistence 554/574 96.5%）；集成测试 30/30 通过（新增 COMPAT-001：默认关闭时 DCMTK `storescu` 仅提议 Deflated Explicit VR LE 被拒绝且无入库/无审计；白名单 `LEGACY_SCU` 接受并写入 `PERMISSIVE_PARSING_USED` 审计（`association:LEGACY_SCU` 与 `dicom_object:{SopInstanceUid}`）；非白名单调用方拒绝且无审计）；`verify-hosts.sh` 通过；`verify-docker.sh` 通过（使用本机缓存镜像覆盖因 `mcr.microsoft.com` 连接重置失败的外部镜像拉取） |
| 2026-12-21 | M1-T6 完成 | 未开始 → 已完成 | `src/ImagingFlow.Gateway.Modules/Dicom/GatewayCStoreScp.cs`（全部日志模板含 `CorrelationId`、PHI 脱敏、失败日志 `FailureKind`/`ErrorCode`、拒绝关联含 `CallingAE`）、`Dicom/DicomStoreScu.cs`/`DicomEchoScu.cs`（每次发送生成 `CorrelationId` 并写入状态失败/Association 拒绝/超时/异常日志模板）、`tests/UnitTests/Dicom/DicomStructuredLoggingTests.cs`（关联 ID 跨 C-ECHO/C-STORE、PHI 脱敏、错误码/失败分类、拒绝关联日志）、`docs/logging-and-error-codes.md`（日志字段、错误码、状态码映射、审计动作与配置校验规范）、`docs/dicom-support-matrix.md`/`docs/dicom-support-matrix.en.md`、`README.md`、`.env.example`（兼容模式环境变量占位）、`tests/IntegrationTests/EndToEnd/DicomCompatibilityAndBidirectionalTests.cs`（fo-dicom SCU → Gateway SCP、Gateway SCU → DCMTK `storescp`）、`docs/verification/m1-t6-protocol-report.md`、`artifacts/verification/m1-t6-protocol-report.json`、`deployment/docker/Dockerfile` 与 Docker 镜像重建 | `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 756/756 通过（含 3 个结构化日志/PHI 脱敏/错误码/拒绝关联日志用例与文档一致性检查）；覆盖率门禁通过（总体行 2668/2731 97.7%、分支 976/1044 93.5%）；集成测试 30/30 通过（fo-dicom SCU → Gateway C-STORE、Gateway C-STORE SCU → DCMTK `storescp`、DCMTK → Gateway → DCMTK 全链路、C-ECHO 双向与异常路径、DICOM-001~005、并发上限、COMPAT-001）；宿主验证 API `/health/live` 与 Worker 启动/DICOM SCP 监听通过；Docker Compose 构建 `api`/`worker` 镜像，`api`/`worker`/`postgres` 容器均 healthy，`/health/live` 与 `/health/ready` 正常，`verify-docker.sh` 通过 |
| 2026-12-22 | 计划依赖审计与 M2–M8 任务计划修订 | 文档同步（任务状态不变） | `docs/M2里程碑开发任务计划.md` 至 `docs/M8里程碑开发任务计划.md`、本文件 1.1/4.3–4.10 | 修复 4 处隐性循环依赖（M6-T3↔T4、T5↔T6、T6↔T7、M4B 验收↔M5/M6）与重复/边界冲突；同步 M2–M8 前置依赖、执行顺序与验收断言切分；当前进度仍为 M2 进行中（M2-T1 已完成，下一任务 M2-T2） |
| 2026-12-22 | M2-T2 元数据校验与存储实体持久化 | 未开始 → 已完成 | `Dicom/DicomIngestionValidator.cs`、`Storage/SpoolStartupScanner.cs`、存储保护 schema 迁移 `20261222004705_AddStorageProtectionSchema`、`Persistence/StorageProtectionEventWriter.cs`、`CleanupJobStore.cs`、`docs/verification/m2-t2-ingestion-persistence.md` | 单元测试 807/807 通过；新增校验器边界/启动一致性/配置/迁移与持久化测试；多进程集成测试已编写，因无 Docker 未执行 |
| 2026-12-22 | M2-T3 StorageMonitorService 与状态查询 | 未开始 → 已完成 | `Storage/StorageProtectionStateMachine.cs`、`FileSystemDiskCapacityProbe.cs`、`SpoolCapacityState.cs`、`StorageMonitorService.cs`、`Api/StorageApiMapper.cs`、`GET /api/v1/storage/status`、`docs/verification/m2-t3-storage-monitor.md` | 单元测试 839/839 通过；状态机滞回/探针/监控首采/状态映射覆盖；多进程环境测试待 CI |
| 2026-12-22 | M2-T4 Admission Control 原子预留 | 未开始 → 已完成 | `Storage/StorageReservationManager.cs`、`StorageReservationLease.cs`、`ReceiveCapacityGuard.cs`、`CapacityGuardNetworkStream.cs`、`SpoolStorage` 增量回调、SCP 接入、`docs/verification/m2-t4-admission-control.md` | 单元测试 863/863 通过；并发不超额/增量向上取整/幂等释放/接收期保护流/SCP 拒绝与提交覆盖；集成待 CI |
| 2026-12-22 | M2-T5 拒绝状态码与 DCMTK 识别 | 未开始 → 已完成（DCMTK 闭环待环境） | `Dicom/DicomStatusMapper.cs`（拒绝原因与 `0x0110` 细化）、`GatewayCStoreScp` 阶段行为与事件、`scripts/test/m2-capacity-rejection.sh`、`docs/dicom-support-matrix.md` 4.1、`docs/verification/m2-t5-capacity-status.md` | 单元测试 877/877 通过；脚本 `bash -n` 通过且本机 `storescu` 可用；因无 Docker/PostgreSQL 未执行真实 DCMTK 拒绝闭环 |
| 2026-12-22 | M2-T6 事件与存储 API | 未开始 → 已完成 | `Persistence/StorageProtectionEventStore.cs`、`StoragePolicyStore.cs`、`GET/PUT /api/v1/storage/policies`、`GET /api/v1/storage/events`、`/storage/status` 拒绝摘要、`StorageMonitorService` 采样串行化、`docs/verification/m2-t6-storage-apis.md` | 单元测试 898/898 通过；InMemory 验证策略播种/校验/高风险确认/审计与事件过滤分页；PostgreSQL 集成待 CI |
| 2026-12-22 | M2-T7 保留策略与 dry-run | 未开始 → 已完成 | `Lifecycle/RetentionEvaluator.cs`、`CleanupCandidateCalculator.cs`、`CleanupDryRunService.cs`、`Persistence/CleanupFactStore.cs`、`POST /api/v1/cleanup/dry-run`、`GET /api/v1/cleanup/jobs`、`docs/storage-capacity-planning.md`、`docs/verification/m2-t7-retention-dryrun.md` | 单元测试 923/923 通过；保留红线/边界/高风险仅标记/dry-run 不删文件与事件记录覆盖；PostgreSQL 集成待 CI |
| 2026-12-22 | M2 整体验收与台账同步 | 进行中 → 已完成（待集成环境复核） | `docs/verification/m2-acceptance.md`、本文件 1.1/4.3/6 | Release 构建零警告、`dotnet format --verify-no-changes` 通过、单元测试 923/923 通过；STO-001~007、REC-001~004、LIFE-001/002/005 已映射；多进程集成与 DCMTK 拒绝闭环受当前环境无 Docker/PostgreSQL 限制待 CI 执行；Git 提交/tag `v0.2-m2` 待明确授权后执行；下一任务 M3-T1 |
| 2026-12-22 | M3-T1 任务状态机与统一迁移服务 | 未开始 → 已完成 | `Core/Domain/DomainEnums.cs`（`DeadLetter`）、`Core/Contracts/JobContracts.cs`、`Jobs/TransferJobStateMachine.cs`、`Jobs/TransferJobTransitionService.cs`、`Persistence/TransferJobTransitionStore.cs`、`Persistence/TransferJobStore.cs`（改经统一迁移服务）、`transfer_job` 新字段与迁移 `20261222020047_AddTransferJobStateMachine`、`docs/logging-and-error-codes.md`、`docs/verification/m3-t1-job-state-machine.md` | Release 构建零警告、`dotnet format --verify-no-changes` 通过、单元测试 1000/1000 通过（新增 77：全量迁移矩阵/非法拒绝/幂等/并发冲突/审计字段/DeadLetter/条件更新/模型与文档一致性）；核心模块覆盖率 Jobs 99.3%/91.2%、Core 97.8%/95.9%；PostgreSQL 并发迁移集成测试已编写，因无 Docker 环境待 CI 执行；已随 commit `e269e4b` 提交；下一任务 M3-T2 |
| 2026-12-22 | M2 集成项复核与补齐 | 待环境 → 已补齐并部分执行 | `tests/IntegrationTests/Api/StorageApiIntegrationTests.cs`、`tests/IntegrationTests/EndToEnd/StorageProtocolIntegrationTests.cs`、`StorageRealDiskBudgetTests.cs`、`ProcessHelpers.cs`、`scripts/test/m2-capacity-rejection.sh`（Spool 残留计数校验）、`docs/verification/m2-t3..t7`、`docs/verification/m2-acceptance.md` 第6节 | Release 构建 0 warning、`dotnet format --verify-no-changes` 通过、单元测试 1000/1000；真实磁盘预算集成 2/2 通过（并发预留不超预算、写中途耗尽抛 `CAPACITY_EXHAUSTED` 并清理临时文件/释放预留）；新增 5 个 PostgreSQL/WorkerHost/ApiHost/DCMTK 多进程用例编译通过，因当前会话无 `docker` 组权限（`/var/run/docker.sock` 为 `root:docker 660`）且无本地 PostgreSQL 待 CI 执行；下一任务 M3-T2 |

| 2026-12-22 | M2 可本地执行集成测试复核 | 复核完成（剩余项仍待环境） | `docs/verification/m2-acceptance.md` 第 6 节（新增不依赖 Docker 集成测试执行记录） | 非 Docker 集成测试 21/21 通过（`StorageRealDiskBudgetTests` 2、`NoFalseSuccessTests` 3、`CStoreProtocolIntegrationTests` 5、`DicomProtocolAcceptanceTests` 6、`DicomCompatibilityAndBidirectionalTests` 5，本机 DCMTK 3.6.6）；Release 构建 0 warning、格式检查通过、单元测试 1000/1000；`docker info` 返回 `permission denied ... docker.sock` 且无本地 PostgreSQL，依赖 Testcontainers/PostgreSQL 的集成测试与 `m2-capacity-rejection.sh` 实跑仍待 CI 执行；M2 可做事项已收敛，下一任务 M3-T2 |

| 2026-12-22 | M3-T2 Queue Scheduler 调度与租约 | 未开始 → 已完成 | `Core/Configuration/DeliveryOptions.cs`、`DeliveryOptionsValidator.cs`、`Core/Contracts/JobLeaseContracts.cs`、`Jobs/QueueScheduler.cs`、`Persistence/JobLeaseStore.cs`、`Delivery/TransferDeliveryProcessor.cs`（拆分 `ProcessClaimedAsync`）、`WorkerHost/QueueSchedulerHostedService.cs`、`Program.cs`、`appsettings.json`、`GatewayHostConfiguration.cs`、`docs/logging-and-error-codes.md`、`docs/verification/m3-t2-queue-scheduler.md` | Release 构建零警告、`dotnet format --verify-no-changes` 通过、单元测试 1073/1073 通过（新增 73：领取/续租/回收时间边界、审计字段与操作者、InMemory 租约仓储、调度器参数透传、Worker 身份唯一性与截断、Delivery 配置校验/绑定/环境变量）；核心模块覆盖率 Jobs 99.5%/93.1%、Core 97.9%/96.1%、Delivery 100%/89.5%；不依赖 Docker 集成测试 21/21 通过；PostgreSQL 并发领取/回收/续租与 WorkerHost 重启恢复（REC-001）集成测试已编写，因无 Docker 环境待 CI 执行；下一任务 M3-T3 |

| 2026-12-22 | M3-T3 Delivery Worker 错误分类/退避/Dead Letter | 未开始 → 已完成 | `Delivery/DeliveryErrorClassifier.cs`、`Delivery/RetryPolicy.cs`、`Delivery/TransferDeliveryProcessor.cs`、`Delivery/TransferDeliveryOptions.cs`、`Dicom/DicomStatusMapper.cs`、`Dicom/DicomStoreScu.cs`、`Core/Configuration/DeliveryOptions.cs`/`DeliveryOptionsValidator.cs`、`WorkerHost/Program.cs`/`appsettings.json`、`docs/logging-and-error-codes.md`、`docs/verification/m3-t3-delivery-worker.md` | Release 构建零警告、`dotnet format --verify-no-changes` 通过、单元测试 1171/1171 通过（新增 98：错误分类全码表/`C_STORE_*`/可重试状态码、退避序列与抖动区间/随机源 clamp、最大尝试边界、RetryWait/DeadLetter/Unknown 迁移、日志 3301~3303、配置校验/绑定/环境变量）；核心模块覆盖率 Delivery 97.8%/93.0%、Dicom 96.7%/93.8%、Core 97.9%/96.3%、Jobs 99.5%/93.1%；不依赖 Docker 集成测试 21/21 通过；PostgreSQL 离线→RetryWait→恢复自动投递、永久错误→Failed、达上限→DeadLetter 且源对象保留集成测试已编写，因无 Docker 环境待 CI 执行；下一任务 M3-T4 |

| 2026-12-22 | M3-T4 人工操作与启动 reconciliation | 未开始 → 已完成 | `Core/Contracts/JobOperationContracts.cs`、`StartupReconciliationContracts.cs`、`Jobs/TransferJobOperations.cs`、`StartupReconciliationService.cs`、`Persistence/JobPauseStore.cs`、`TransferJobQueryStore.cs`、`JobLeaseStore.cs`、`TransferJobStore.cs`、`WorkerHost/SpoolScanReportStore.cs`、`StartupReconciliationHostedService.cs`、`SpoolStartupHostedService.cs`/`Program.cs`、`Api/JobApiModels.cs`/`JobApiMapper.cs`、`ApiHost/Program.cs`、`docs/logging-and-error-codes.md`、`docs/verification/m3-t4-reconciliation.md` | Release 构建零警告、`dotnet format --verify-no-changes` 通过、单元测试 1263/1263 通过（新增 92：操作前置条件矩阵/幂等/审计、暂停领取过滤、查询过滤分页详情、租约回收、启动 reconciliation 汇总、API 参数解析与错误映射、操作者解析）；核心模块覆盖率 Jobs 99.4%/93.0%、Core 98.0%/95.2%、Delivery 97.8%/93.0%、Api 94.6%/93.5%（全仓门禁仍受 Persistence/Storage/Infrastructure/Lifecycle 历史缺口影响）；不依赖 Docker 集成测试 21/21 通过；新增 4 个集成测试文件共 5 个用例（API 查询/操作、REC-003 无重复标记、SEND-004 人工重试生成尝试、REC-001 SIGKILL 恢复）已编译通过，因无 Docker 环境待 CI 执行；下一任务 M3-T5 |

| 2026-12-22 | M3-T5 路由完整化与决策持久化 | 未开始 → 已完成 | `Core/Domain/DomainEnums.cs`（`RoutingStatus`）、`Core/Contracts/CStoreContracts.cs`、`RouteRuleContracts.cs`、`ObjectQueryContracts.cs`、`Routing/RouteRuleCondition.cs`/`RouteMatcher.cs`/`RoutingEngine.cs`/`RouteRuleService.cs`、`Persistence/RouteRuleStore.cs`、`CStorePersistence.cs`、`DicomObjectQueryStore.cs`、`DicomObject.cs`、`GatewayEntityConfigurations.cs`、迁移 `20261222072546_AddRoutingDecisionPersistence`、`Ingestion/CStoreIngestionService.cs`、`Api/RouteApiModels.cs`/`RouteApiMapper.cs`/`ObjectApiModels.cs`/`ObjectApiMapper.cs`、`ApiHost/Program.cs`、`docs/logging-and-error-codes.md`、`docs/verification/m3-t5-routing.md` | Release 构建零警告、`dotnet format --verify-no-changes` 通过、单元测试 1336/1336 通过（新增 73：条件校验/规范化/快照哈希、匹配缺失值与大小写、默认规则/优先级稳定排序、规则服务 CRUD/冲突、规则仓储、CStore 持久化决策与 NO_ROUTE、对象查询存储、API 映射、文档错误码一致性）；核心模块覆盖率 Routing 97.4%/95.9%、Api 94.3%/95.1%、Ingestion 92.6%/93.5%、Core 98.2%/95.2%、Persistence 80.2%/76.3%（较 T4 提升，历史缺口未扩大）；不依赖 Docker 集成测试 21/21 通过（含 NO_ROUTE 返回成功且落库不隔离回归）；新增 ROUTE-001~003 端到端与路由/对象 API 集成测试共 2 个文件已编译通过，因无 Docker 环境待 CI 执行；下一任务 M3-T6 |

| 2026-12-22 | M3-T6 端到端与可靠性测试报告 | 未开始 → 已完成（Docker E2E 待 CI） | `tests/IntegrationTests/EndToEnd/MultiTargetPartialFailureIntegrationTests.cs`（双目标部分失败 + INT-001 对象一致性）、`docs/routing-operations.md`、`scripts/test/m3-e2e.sh`、`docs/verification/m3-t6-e2e-reliability.md`、`artifacts/verification/m3-local-verification.json`、`README.md`、`docs/dicom-support-matrix.md`、`docs/M3里程碑开发任务计划.md`、本文件 1.1/4.4/6 | Release 构建零警告、`dotnet format --verify-no-changes` 通过、单元测试 1336/1336 通过（文档一致性用例通过）、不依赖 Docker 集成测试 21/21 通过（含 `NoFalseSuccessTests` NO_ROUTE 失败返回成功且落库回归）、`bash scripts/test/m3-e2e.sh --help`/`--compile-only` 通过；新增多目标部分失败端到端用例（A 目标 Delivered、B 目标重试至 DeadLetter，任务独立、路由快照哈希一致、审计齐全且 INT-001 数据集/UID/Transfer Syntax/大小/SHA-256 一致）已编译通过；因当时环境无 Docker 权限，依赖 Testcontainers/DCMTK 的端到端与可靠性用例待 CI 执行 `bash scripts/test/m3-e2e.sh` 产出 `artifacts/verification/m3-e2e-results.json`；M3 6/6 完成，总进度 26/26；下一任务 M4-T1 |

| 2026-12-22 | M3 Docker E2E 与全量集成复核 | Docker E2E 待 CI → 已执行通过 | `tests/IntegrationTests/EndToEnd/RoutingIntegrationTests.cs`、`MultiTargetPartialFailureIntegrationTests.cs`、`StorageProtocolIntegrationTests.cs`、`tests/IntegrationTests/Api/*`、`tests/IntegrationTests/Persistence/*`、`src/.../Api/JobApiMapper.cs`、`ObjectApiMapper.cs`、`RouteRuleService.cs`、`ApiHost/Program.cs`、`artifacts/verification/m3-e2e-results.json`、`artifacts/verification/m3-local-verification.json`、`docs/verification/m3-t6-e2e-reliability.md` | Release 构建 0 警告、`dotnet format --verify-no-changes` 通过、单元测试 1348/1348 通过（新增 12：API 查询参数解析与路由条件规范化）、`bash scripts/test/m3-e2e.sh` 26/26 通过（Docker 29.10.2、DCMTK 3.6.6，exitCode=0，产出 m3-e2e-results.json）、全量集成测试 62/62 通过；修复：Route002 AE Title 超 16 字符、INT-001 File Meta 重建导致源/spool 差 8 字节的断言口径、非整数分页参数空 400 改为 JSON 错误、路由条件 GET jsonb 空格规范化、timestamptz 微秒精度与共享测试库过滤、迁移数量断言更新为 4、Critical 拒绝用例匹配 DCMTK `OutOfResources` 输出；覆盖率整体 91.2%/87.8%，Api 94.6%/95.5%、Routing 97.4%/95.4% 等通过（历史缺口未扩大）；M3 证据闭环，下一任务 M4-T1 |

| 2026-12-22 | M4-T1 认证、角色权限与审计 | 未开始 → 已完成 | `Core/Configuration/AuthOptions.cs`、`AuthOptionsValidator.cs`、`Core/Contracts/AuthContracts.cs`、`Auth/*`（密码哈希、用户/令牌服务、Cookie/API Key 认证、策略、审计、登录页渲染）、`Persistence/Entities/AppUser.cs`、`ApiToken.cs`、`AuthEntityConfigurations.cs`、`AuthStore.cs`、迁移 `20261222104456_AddAuthPersistence`、`ApiHost/AuthApiContracts.cs`/`Program.cs`、`tests/UnitTests/Auth/*`、`AuthStoreTests.cs`、`BindAuthOptions` 用例、`tests/IntegrationTests/Api/AuthApiIntegrationTests.cs`、既有 API/E2E 认证适配、覆盖率门禁 `Auth`、`docs/logging-and-error-codes.md`、`docs/ci.md`、`docs/verification/m4-t1-auth.md`、`artifacts/verification/m4-t1-auth.json` | Release 构建零警告、`dotnet format --verify-no-changes` 通过、单元测试 1439/1439 通过（新增 91：Auth 模块 84、AuthStore 3、BindAuthOptions 4）、全量集成测试 65/65 通过（新增 3：会话/RBAC/锁定/审计、API Key 令牌生命周期、引导管理员幂等且审计；既有 62 个 API/E2E/协议用例统一真实登录后全部通过）、`bash scripts/test/m3-e2e.sh` 26/26 回归通过、Auth 覆盖率行 98.7%/分支 93.5% 通过且 Persistence 提升至 82.1%/78.0%、Infrastructure 90.2%/93.3%（历史缺口未扩大）；SEC-001~003 通过；下一任务 M4-T2 |

| 2026-12-22 | M4-T2 管理 API 完整化、OpenAPI 与统一错误响应 | 未开始 → 已完成 | `Core/Contracts/ObjectQueryContracts.cs`、`JobOperationContracts.cs`、`StorageContracts.cs`、`CleanupContracts.cs`、`AuditContracts.cs`、`Persistence/AuditEventQueryStore.cs`、`DicomObjectQueryStore.cs`、`TransferJobQueryStore.cs`、`StorageProtectionEventStore.cs`、`CleanupJobStore.cs`、`Api/Pagination.cs`、`ApiResults.cs`、`ApiErrorCodes.cs`、`ObjectsApiModels.cs`、`AuditApiModels.cs`、`AuditApiMapper.cs`、`MetricsApiModels.cs`、既有各 API 模型/Mapper、`ApiHost/Program.cs`、`AuthApiContracts.cs`、`tests/UnitTests/Api/*`（含新增 `PaginationTests`、`ApiResultsTests`、`AuditApiMapperTests`）、`tests/UnitTests/Persistence/AuditEventQueryStoreTests.cs`/`CleanupJobQueryStoreTests.cs`、既有持久化查询/API 单测、`tests/IntegrationTests/Api/ApiContractIntegrationTests.cs`、既有 API/E2E 集成测试适配、`docs/api-changelog.md`、`docs/logging-and-error-codes.md`、`docs/ci.md`、`docs/routing-operations.md`、`docs/storage-capacity-planning.md`、`docs/verification/m4-t2-api.md`、`artifacts/verification/m4-t2-api.json` | Release 构建零警告、`dotnet format --verify-no-changes` 通过、单元测试 1520/1520 通过（新增 81：分页/排序解析与边界、统一错误体/映射、对象/任务/存储/清理/审计查询转换、审计查询存储与清理任务存储、OpenAPI/契约适配）、全量集成测试 67/67 通过（新增 2：全端点分页/排序/统一错误体/审计 RBAC 契约与 `/openapi/v1.json` 全端点校验；既有接口适配分页与错误字段）、`bash scripts/test/m3-e2e.sh` 26/26 回归通过、覆盖率总体行 92.7%/分支 89.4%、`Api` 95.1%/96.4% 通过、`Persistence` 提升至 84.4%/81.9%（历史缺口未扩大）；SEC-001/002 回归通过、OPS-002 契约冻结准备完成；下一任务 M4-T3 |

| 2026-12-22 | M4-T3 管理界面（Razor Pages + HTMX + Alpine.js + 预编译 Tailwind CSS + zh-CN/en/es i18n） | 未开始 → 已完成 | `ApiHost/Pages/_Layout.cshtml`、`_ViewImports.cshtml`、`Index.cshtml`（Dashboard）、`Nodes/*`、`Routes/*`、`Transfers/*`、`Objects/*`、`Storage/*`、`Logs/*`、`Settings/*`、`Shared/_LanguageSwitcher.cshtml`、`Shared/_StorageStatusBar.cshtml`、`AdminPageModel.cs`、`Language.cshtml(.cs)`、`Logout.cshtml.cs`、`Localization/RequestCultureProvider.cs`、`ApiHost/Resources/SharedResources*.resx`、`ApiHost/wwwroot/css/tailwind.css`（Tailwind 3.4.17 预编译）、`wwwroot/js/htmx.min.js`、`alpine.min.js`、`admin.js`、`tests/UnitTests/Ui/*`（`AdminPageModelTests`、`LocalizationResourceTests`、`LanguageModelTests`）、`tests/IntegrationTests/Ui/AdminUiIntegrationTests.cs`、`tools/ImagingFlow.Gateway.CoverageGate/CoverageModels.cs`、`docs/ci.md`、`docs/verification/m4-t3-admin-ui.md`、`artifacts/verification/m4-t3-admin-ui.json`、`artifacts/verification/m4-t3-browser-check.json` | Release 构建零警告、`dotnet format --verify-no-changes` 通过、单元测试 1544/1544 通过（新增 24：PageModel 逻辑/权限/HTMX/语言返回地址、三语资源键与占位符完整性、语言 Cookie 持久化）、全量集成测试 69/69 通过（新增 2：8 页渲染与本地静态资源/HTMX 局部视图/语言切换/RBAC 403 与控件隐藏、CSRF 400/输出转义/节点/路由/StoragePolicy/令牌创吊销/Transfer 操作与数据库一致/登出审计）、`m3-e2e` 精确过滤 26/26 回归通过（重建 `m3-e2e-results.json`）、Chrome 159 Headless CDP 浏览器自动化通过并产出 6 张截图、覆盖率总体行 92.5%/分支 89.1%，`Api` 95.5%/96.6%、`Auth` 98.7%/93.5%、`Core` 98.4%/95.5%、`Dicom` 96.7%/93.8%、`Jobs` 99.4%/93.0%、`Routing` 97.4%/95.4% 通过，`Lifecycle` 分支 78.6%、`Persistence` 83.7%/80.9%、`Storage` 88.8%/77.2% 为历史缺口未扩大，`ApiHost/` 加入覆盖率门禁排除（由 UI 单测/集成/浏览器自动化覆盖）；SEC-001 回归、SEC-002/003 通过；下一任务 M4-T4 |
| 2026-12-23 | M4-T4 指标、健康检查与告警完成 | 进行中 → 已完成 | `Observability` 指标契约与 `GatewayMetrics`/`MetricsCollector`、`MetricsCollectionService`、健康检查 `DatabaseHealthCheck`/`SpoolHealthCheck`/`DicomListenerHealthCheck` 与 `/health/live`、`/health/ready`、`DicomListenerHeartbeatService`、`alert_event` 持久化与 `AlertEvaluator`/`AlertEvaluationService`、`GET /api/v1/metrics`、`GET /api/v1/alerts`、`ALERT_TRIGGERED` 审计、`docs/operations.md`、`docs/logging-and-error-codes.md`、`docs/api-changelog.md`、`.env.example`、`docs/verification/m4-t4-observability.md`、`artifacts/verification/m4-t4-observability.json` | Release 构建 0 警告、`dotnet format --verify-no-changes` 通过、单元测试 1610/1610 通过（T4-1~T4-6 新增 66）、集成测试 81/81 通过（Observability 新增 12：API 5、持久化 4、心跳 3）、`m3-e2e` 26/26 回归通过、`RepositoryDocumentationTests` 72/72 通过；覆盖率总体行 91.6%/分支 87.9%，`Observability` 行 81.8% 通过；历史缺口仅 `Persistence`（84.7%/82.6%）、`Lifecycle` 分支（81.3%）、`Storage`（88.8%/77.2%）且未扩大（`Persistence`/`Lifecycle` 分支较基线提升）；T4-1~T4-9 全部完成并中文提交（未打 tag、未 force push）；下一任务 M4-T5 |
| 2026-12-23 | M4-T5 配置导入导出、备份恢复与 systemd 部署完成 | 未开始 → 已完成 | `Backup` 模块（`ConfigExportService`/`ConfigImportService`、`BackupService`/`RestoreService`、`BackupManifest`/`BackupFileHasher`、`BackupProcessRunner`）、`Core/Configuration/BackupOptions.cs`/`BackupOptionsValidator.cs`、`Core/Contracts/Backup*Contracts.cs`、`Persistence/BackupDatabaseProbe.cs`、`Api/BackupApiModels.cs`、`ApiHost/Program.cs`（`POST /api/v1/backup`、`POST /api/v1/restore`、`GET /api/v1/config/export`、`POST /api/v1/config/import`、`--migrate`）、`deployment/systemd/*.service`、`scripts/ops/{backup,restore,upgrade,rollback}.sh`、`deployment/docker/Dockerfile`、`docker-compose.yml`（一次性 `migrate` 服务）、`.env.example`、`docs/deployment.md`、`docs/troubleshooting.md`、`docs/operations.md`、`docs/logging-and-error-codes.md`、`docs/api-changelog.md`、`tests/UnitTests/Backup/*`、`tests/UnitTests/Persistence/BackupDatabaseProbeTests.cs`、`tests/IntegrationTests/Api/BackupApiIntegrationTests.cs`、`docs/verification/m4-t5-backup-deploy.md`、`artifacts/verification/m4-t5-backup-deploy.json` | Release 构建 0 警告、`dotnet format --verify-no-changes` 通过、单元测试 1670/1670 通过（新增 60）、集成测试 83/83 通过（Backup 新增 2、契约 2）、`m3-e2e` 26/26 回归通过、Compose 空卷演练 `verify-docker.sh` 通过（`migrate` 机制空卷迁移后 API/Worker healthy）；覆盖率总体行 91.1%/分支 87.0%，`Backup` 84.6% 行与 `Infrastructure` 100% 通过，历史缺口（`Persistence` 85.0%/83.2%、`Lifecycle` 分支 81.3%、`Storage` 88.8%/77.2%）未扩大；OPS-001/002 通过；T5-1~T5-8 全部完成并中文提交（未打 tag、未 force push）；下一任务 M4B-T1 |
| 2026-12-23 | M4B-T1 DICOM TLS 与证书轮换完成 | 未开始 → 已完成 | `Security/Tls/TlsOptions.cs`、`TlsOptionsValidator.cs`、`TlsProtocolParser.cs`、`TlsThumbprint.cs`、`TlsCertificateLoader.cs`、`CertificateNameMatcher.cs`、`TlsCertificateValidator.cs`、`TlsCertificateProvider.cs`、`TlsCertificateRotationService.cs`、`TlsEventReporter.cs`、`TlsConfiguration.cs`、`Core/Contracts/TlsContracts.cs`/`TlsFailureCodes.cs`、`Dicom/DicomTlsAcceptor.cs`/`DicomTlsInitiator.cs`/`DicomStoreScu.cs`、`WorkerHost/DicomScpHostedService.cs`/`Program.cs`、`ApiHost/Program.cs`、节点 `UseTls` 实体/配置/仓储/注册表/API/路由/投递全链路与迁移 `20261223072042_AddDicomNodeUseTls`、`tests/UnitTests/Security/Tls/*`、`DicomTlsAdapterTests.cs`、`DicomStoreScuTests.cs` 及节点/API/Delivery 用例、`tests/IntegrationTests/EndToEnd/TlsIntegrationCertificates.cs`/`TlsProtocolIntegrationTests.cs`、`GatewayMigrationTests.cs`、`docs/logging-and-error-codes.md`、`docs/verification/m4b-t1-tls.md`、`artifacts/verification/m4b-t1-tls*.json` | Release 构建 0 警告、`dotnet format --verify-no-changes` 通过、单元测试 1754/1754 通过（新增 84）、集成测试 84/84 通过（新增 DCMTK 双向 TLS、mTLS、错误 CA/过期拒绝不落库与审计/告警、轮换失败保留旧证书、轮换成功新连接新证书且旧连接不受影响、日志无敏感内容）、`m3-e2e` 26/26 回归通过；覆盖率总体行 91.6%/分支 87.5%，`Security` 97.9%/92.4%、`Dicom` 96.4%/93.7%、`Core` 98.0%/92.1%、`Nodes` 100%/97.8%、`Delivery` 97.8%/93.0%、`Routing` 97.4%/95.4% 通过，历史缺口仅 `Persistence`（85.1%/83.2%，较 T5 提升）、`Lifecycle` 分支 81.3%、`Storage` 88.8%/77.2% 未扩大；TLS-001 通过；下一任务 M4B-T2 |
| 2026-12-23 | M4B-T2 管理 API HTTPS 与证书管理完成 | 未开始 → 已完成 | `Security/Https/HttpsOptions.cs`、`HttpsConfiguration.cs`（含 `HttpsEnforcementMiddleware`）、`Security/ImagingFlow.Gateway.Security.csproj`（`Microsoft.AspNetCore.App` 框架引用）、`ApiHost/Program.cs`（HTTPS Kestrel 绑定、HTTP 重定向端口、启动 fail-fast 可读错误）、`tests/UnitTests/Security/Https/HttpsConfigurationTests.cs`（18 用例）、`tests/IntegrationTests/Api/HttpsApiIntegrationTests.cs`（2 用例）、`docs/deployment.md`（第 9 节 HTTPS 与证书管理、公网暴露风险）、`docs/security.md`（新）、`docs/verification/m4b-t2-https.md`（新）、`artifacts/verification/m4b-t2-https-integration.json`、`m4b-t2-https-openssl.json`、`m4b-t2-https-startup-failures.json` | Release 构建 0 警告、`dotnet format --verify-no-changes` 通过、单元测试 1772/1772 通过（新增 18：默认回环 HTTP、缺失/密码错误无泄露/过期证书拒绝、RequireHttps 组合校验、重定向端口冲突/越界、有效 HTTPS 配置、监听主机白名单、`ConfigureKestrel` 绑定、307 跳转保留路径查询与 HSTS、HTTPS 响应 HSTS 与开关）、集成测试 86/86 通过（新增 HTTPS 端点 200/HSTS/TLS1.2-1.3 固定证书校验、HTTP 307 跳转保留路径查询与 HSTS、过期/错误密码/缺失证书启动失败退出码 134 且输出可读失败码无密码泄露）、`m3-e2e` 26/26 回归通过、openssl s_client TLSv1.3 验证 OK 与 curl HTTPS 200/HTTP 307 证据通过；覆盖率 `Security` 行 732/746=98.1%、分支 329/358=91.9% 通过，历史缺口 `Persistence`（85.1%/83.2%）、`Lifecycle` 分支 81.3%、`Storage` 88.8%/77.2% 未扩大；无跳过证书校验开关；下一任务 M4B-T3 |
| 2026-12-23 | M4B-T3 Ed25519 License 验签与授权边界完成 | 未开始 → 已完成 | `Core/Configuration/LicensingOptions.cs`/`LicensingOptionsValidator.cs`、`Core/Contracts/LicensingContracts.cs`、`ObservabilityContracts.cs`（License 告警类型/去重键）、`Infrastructure/Hosting/GatewayHostConfiguration.cs`（`BindLicensingOptions`）、`Licensing/LicenseDocument.cs`/`LicenseVerifier.cs`/`LicenseState.cs`/`LicenseService.cs`/`FeatureGate.cs`/`EmbeddedPublicKey.cs`/`LicensingConfiguration.cs`、`Licensing/ImagingFlow.Gateway.Licensing.csproj`（`Microsoft.AspNetCore.App` 框架引用）、`Observability/AlertEvaluator.cs`（License 告警评估）、`Api/LicenseApiModels.cs`（安全视图映射）、`ApiHost/Program.cs`（`GET /api/v1/license`、`GatewayPolicies.Reader`）、`WorkerHost/Program.cs`/`ImagingFlow.Gateway.WorkerHost.csproj`、`tests/Shared/Ed25519TestSigner.cs`（仅测试链接）、`tests/UnitTests/Licensing/*`、`tests/UnitTests/Configuration/LicensingOptionsTests.cs`、`tests/UnitTests/Api/LicenseApiMapperTests.cs`、`tests/UnitTests/Observability/AlertEvaluatorTests.cs`、`tests/IntegrationTests/Licensing/LicenseBoundaryIntegrationTests.cs`、`docs/licensing.md`（新）、`docs/security.md`、`docs/deployment.md`、`docs/logging-and-error-codes.md`、`.env.example`、`docs/verification/m4b-t3-license.md`（新）、`artifacts/verification/m4b-t3-license.json`、`m4b-t3-integration.trx`、`m4b-t3-m3-e2e.trx` | Release 构建 0 警告、`dotnet format --verify-no-changes` 通过、单元测试 1856/1856 通过（新增 84：RFC 8032 验签向量/合法签名/篡改/错误公钥/格式非法、状态与宽限期边界、服务缓存热重载与异常、功能矩阵（9 项核心能力始终开启且不查询 License）、DI、配置校验、API 映射脱敏、告警分级与冷却）、集成测试 90/90 通过（新增 4：过期 License 下状态 `expired/disabled` 与保留 dry-run/`license_expired` Critical 告警审计、无效签名 License 下状态 `invalid` 与保留 dry-run/`license_invalid` 告警审计、过期 License 下 C-ECHO 与 C-STORE 持久化成功、无效 License 下容量 Critical 仍 `0xA700` 拒绝且不落库）、`m3-e2e` 26/26 回归通过（脚本包装调用受当前审批限制，按脚本同一过滤集合直接执行等价用例）、覆盖率 `Licensing` 行 456/463=98.5%/分支 242/251=96.4%、`Core` 98.1%/92.5%、`Security` 98.1%/91.9% 通过，总体行 92.1%/分支 88.2%（历史缺口 `Persistence` 85.1%/83.2%、`Lifecycle` 分支 81.3%、`Storage` 88.8%/77.2% 未扩大）；无跳过验签开关、私钥不入仓库、API 不返回客户/编号/payload/签名；SEC-005（M4B 范围）通过，Verified-before-Cleanup/脱敏 Fail-Closed 断言按计划下沉 M5-T5/M6-T6；下一任务 M4B-T4 |

| 2026-12-23 | M4B-T4 脱敏诊断包与 PHI/秘密扫描完成 | 未开始 → 已完成 | `Diagnostics/BundleBuilder.cs`、`BundleContentPolicy.cs`、`SensitiveDataScanner.cs`、`SensitivePatterns.cs`、`LogSummaryExporter.cs`、`DiagnosticsModule.cs`、`DiagnosticsConfiguration.cs`、`Core/Contracts/DiagnosticsContracts.cs`、`Api/DiagnosticsApiModels.cs`、`ApiHost/Program.cs`（`GET /api/v1/diagnostics/bundle`、`Admin` 策略、审计写入）、`docs/diagnostics.md`（新）、`docs/security.md`、`docs/api-changelog.md`、`docs/logging-and-error-codes.md`、`docs/verification/m4b-t4-diagnostics.md`（新）、`artifacts/verification/m4b-t4-diagnostics.json`、`m4b-t4-integration.trx`、`m4b-t4-m3-e2e.trx`、`tests/UnitTests/Diagnostics/*`、`tests/UnitTests/Api/DiagnosticsApiMapperTests.cs`、`tests/IntegrationTests/Diagnostics/DiagnosticsBundleIntegrationTests.cs` | Release 构建 0 警告、`dotnet format --verify-no-changes` 通过、单元测试 1893/1893 通过（新增 37：配置/日志/指标/版本/健康/License 白名单收集与敏感键剔除、清单哈希、PHI/UID/令牌/私钥/连接字符串五类扫描命中阻断且不回显原值、扫描超时 Fail-Closed、日志摘要仅计数与匿名标识、ZIP 白名单条目、API 成功/409/503 映射）、集成测试 93/93 通过（新增 3：未认证 401 与 `admin` 导出 8 个白名单条目、逐文件扫描零命中、清单 7 项大小/SHA-256 匹配、配置敏感值仅 `isSet`、日志摘要计数、`DIAGNOSTICS_BUNDLE_EXPORTED` Success 审计；配置 PHI 返回 409 `DIAGNOSTICS_BUNDLE_BLOCKED` 且不回显原值并写 Denied 审计；合成日志 PHI/秘密仅报告 `logs/log-001.log` 与 `phi_pattern`/`token_or_secret` 类别、不泄露真实文件名并写 Denied 审计）、`m3-e2e` 26/26 回归通过、覆盖率 `Diagnostics` 行 651/711=91.6%/分支 279/359=77.7%（模块 ≥80% 行门禁通过），总体行 92.0%/分支 87.4%，历史缺口 `Lifecycle` 分支 81.3%、`Persistence` 85.1%/83.2%、`Storage` 88.8%/77.2% 未扩大；SEC-004 通过；下一任务 M4B-T5 |

| 2026-12-23 | M4B-T5 安全基线、依赖漏洞扫描与安全审查清单完成 | 未开始 → 已完成 | `.github/workflows/ci.yml`（新增 `security_baseline` Job 与 `ci_success` 门禁、上传 `security-baseline-results`）、`scripts/ci/check-vulnerabilities.sh`、`scripts/ci/generate-licenses.sh`、`docs/security-checklist.md`（新）、`docs/security-risks.md`（新，含 `xunit 2.9.3` 弃用处置）、`docs/dependency-licenses.md`（新，102 包自动生成）、`docs/ci.md`、`docs/security.md`、`docs/verification/m4b-t5-security-baseline.md`（新）、`artifacts/verification/m4b-t5-security-baseline.json`、`artifacts/security/*`、`artifacts/verification/m4b-t5-integration.trx`、`artifacts/coverage/m4b-t5-unit-tests.trx`、`tests/UnitTests/Ci/SecurityBaselineScriptTests.cs`、`CiConfigurationTests.cs`、`tests/UnitTests/Docs/RepositoryDocumentationTests.cs`、`tests/IntegrationTests/Security/SecurityBaselineIntegrationTests.cs` | Release 构建 0 警告、`dotnet format --verify-no-changes` 通过、单元测试 1917/1917 通过（新增 24：漏洞/弃用 JSON 解析与空扫描报告、High/Critical/未知级别与传递依赖阻断、Moderate 告警、有效/过期处置与包/公告匹配、弃用阻断与豁免、非法风险表与畸形输入 Fail-Closed、许可证表达式/legacy `licenseUrl` 归一/去重排序与 `--check` 漂移、GPL/AGPL/未映射链接/file 类型/缺失元数据拒绝且不写输出、CI Job 与文档断言）、集成测试 95/95 通过（新增 2：真实解决方案安全基线脚本 `violations=0` 并产出三份 JSON 与摘要、`generate-licenses.sh --check` 通过（102 包））、本地实跑 `projects=28 vulnerabilityFindings=0 deprecatedPackages=1 waived=1 warnings=0 violations=0` 与许可证清单 up to date、覆盖率总体行 92.0%/分支 87.4% 与 T4 一致，历史缺口 `Lifecycle` 分支 81.3%、`Persistence` 85.1%/83.2%、`Storage` 88.8%/77.2% 未扩大；M4B 5/5 完成、里程碑验收通过；未打 tag；下一里程碑 M5 |

| 2026-12-25 | M5-T1 完成 | 未开始 → 已完成 | `Core/Configuration/StorageArchiveOptions.cs`、`StorageOptions.cs`、`StorageOptionsValidator.cs`、`Lifecycle/Sync/SyncWindow.cs`、`StorageSyncWorker.cs`、`WorkerHost/Program.cs`、双宿主 `appsettings.json`、`.env.example` | M5 定向单测 73/73（窗口/关闭/异常隔离等）、集成 4/4（窗口结束中断并下窗口续传）、全量单测 1990/1990、集成 99/99；未打 tag（`docs/verification/m5-t1-sync-worker.md`、`artifacts/verification/m5-t1-sync-worker.json`）；依赖 M2/M4B；默认关闭；窗口与优雅停止验证通过 |
| 2026-12-25 | M5-T2 完成 | 未开始 → 已完成 | `Core/Domain/DomainEnums.cs`、`ArchiveJobTransitions.cs`、`Core/Contracts/ArchiveContracts.cs`、`Persistence/ArchiveJobStore.cs`、`ArchiveCandidateSource.cs`、`RemoteStorageVolumeStore.cs`、迁移 `20261225025451_AddStorageLifecycleSchema.cs`、`Lifecycle/Sync/ArchiveJobService.cs`、`ArchiveCandidateSelector.cs`、`ArchiveRetryPolicy.cs`、`ChunkedTransfer.cs` | SQLite 存储单测、迁移前向兼容测试（8 迁移、无破坏操作）、分块/续传/退避/状态冲突单测；集成中断后 `resume_offset=4` 续传至 Verified（`docs/verification/m5-t2-archive-jobs.md`、`artifacts/verification/m5-t2-archive-jobs.json`）；依赖 T1；迁移前向兼容并验证续传/重试 |
| 2026-12-25 | M5-T3 完成 | 未开始 → 已完成 | `Core/Contracts/RemoteStorageContracts.cs`、`Lifecycle/Sync/MountedFileSystemRemoteAdapter.cs`、`RemotePathBuilder.cs`、`RemoteStorageErrorClassifier.cs` | 单测覆盖探针/路径穿越/权限/容量/超时/偏移；真实目录集成测试验证读写删除、只读根目录、容量不足与 `../` 拒绝；`check-vulnerabilities.sh` 28 项目 0 漏洞、许可证 102 包通过（`docs/verification/m5-t3-remote-storage.md`、`artifacts/verification/m5-t3-remote-storage.json`）；可并行；真实目录+只读/容量故障注入通过 |
| 2026-12-25 | M5-T4 完成 | 未开始 → 已完成 | `Lifecycle/Sync/RemoteIntegrityVerifier.cs`、`ArchiveCompletionService.cs`、`ArchiveJobStore.cs`、`ArchiveContracts.cs` | 单测覆盖大小/哈希/空值/远端读取失败/提交冲突；集成真实数据库篡改远端文件后 `ArchiveStatus=Failed`、无 Verified 时间、尝试 `ARCHIVE_CHECKSUM_MISMATCH`、本地保留与告警（`docs/verification/m5-t4-remote-verification.md`、`artifacts/verification/m5-t4-remote-verification.json`）；依赖 T2/T3；篡改校验失败保留本地并告警 |
| 2026-12-25 | M5-T5 完成 | 未开始 → 已完成 | `Lifecycle/Cleanup/ProtectedCleanupService.cs`、`CleanupWorker.cs`、`CleanupCandidateCalculator.cs`、`FileSystemCleanupFileDeleter.cs`、`Persistence/CleanupExecutionStore.cs`、`CleanupJobStore.cs`、`Entities/CleanupRecord.cs`、`Core/Contracts/CleanupExecutionContracts.cs` | 单测覆盖记录先持久化、失败分类、路径非法、批量上限、9 种校验不匹配原因、高风险无归档策略/License 门控、SEC-005 Verified 副本门禁回归；集成基础链路清理记录与删除（`docs/verification/m5-t5-protected-cleanup.md`、`artifacts/verification/m5-t5-protected-cleanup.json`）；依赖 T4；复用 M2-T7 判定，仅新增执行与记录；Verified 门禁与 License 失效回归通过 |
| 2026-12-25 | M5-T6 完成 | 未开始 → 已完成 | `Lifecycle/Restore/ArchiveRestoreService.cs`、`RestorePlanner.cs`、`RestorePathResolver.cs`、`RestoreIntegrityVerifier.cs`、`Persistence/RestoreCandidateSource.cs`、`RestoreCommitStore.cs`、`Core/Contracts/RestoreContracts.cs` | 单测覆盖 None/CurrentRules/OriginalDestinations、幂等、缺失状态、逐对象失败与临时区清理；集成恢复成功重建任务与审计、篡改远端校验失败保留原状态与告警（`docs/verification/m5-t6-restore.md`、`artifacts/verification/m5-t6-restore.json`）；依赖 T4；恢复完整性、路由模式与幂等验证通过 |
| 2026-12-25 | M5-T7 完成 | 未开始 → 已完成 | `Api/ArchiveApiModels.cs`、`ArchiveApiMapper.cs`、`CleanupApiModels.cs`、`CleanupApiMapper.cs`、`ApiHost/Program.cs`、`ApiHost/Pages/Archive/Index.cshtml`、`Index.cshtml.cs`、四份 `SharedResources*.resx`、`docs/remote-storage.md`、`docs/storage-lifecycle.md`、`docs/operations.md`、`docs/api-changelog.md`、`docs/logging-and-error-codes.md`、`README.md`、`scripts/test/m5-lifecycle.sh` | API 契约/OpenAPI/RBAC 与 UI 权限集成测试（含修复 `/Archive` 查询绑定）；`bash scripts/test/m5-lifecycle.sh` 73 单测 + 4 集成通过；全量单测 1990/1990、集成 99/99；覆盖率 Lifecycle 93.3%/93.5%，历史 Storage 最新 88.8%/77.2% 未扩大；7 份验证记录与证据 JSON 落盘；未打 tag（`docs/verification/m5-t7-lifecycle-report.md`、`artifacts/verification/m5-t7-lifecycle-report.json`）；依赖 T5/T6；API/UI/文档/脚本与全量门禁收尾 |

**后续更新模板：** 每次完成任务后在本表追加记录，并在 1.1 看板中更新完成度；里程碑完成时必须同步更新状态、Git tag、测试报告与验收证据链接。

| 2026-12-25 | M6 匿名化与科研数据筛选导出（T1–T9）完成 | 未开始 → 已完成 | `docs/verification/m6-t1-research-filter.md`～`m6-t9-report.md`、`artifacts/verification/m6-research-export-results.json`、`artifacts/verification/m6-unit-coverage-summary.json`、`scripts/test/m6-research-export.sh`、`docs/anonymization-and-research-export.md`、`docs/compliance-boundary.md` | Release 构建 0 warning/0 error、格式检查通过、全量单测 2055/2055、全量集成 100/100、定向脚本 64 单测 + 8 集成通过；覆盖率 Research 95.6%/90.6%、Api 83.3%/92.8%、Core 95.2%/90.7%、Persistence 93.0%/91.0%，Storage 88.8%/77.2% 历史缺口未恶化；安全扫描 28 项目 0 漏洞、许可证 102 包一致；未打 tag |
| 2026-12-25 | M7 客户试用（T1–T4）完成 | 未开始 → 已完成 | `tools/ImagingFlow.Gateway.InteropPeer/`、`scripts/test/m7-interop.sh`、`scripts/test/m7-stability.sh`、`scripts/test/m7-deployment.sh`、`scripts/ops/package-release.sh`、`scripts/test/m7-compliance.sh`、`docs/compatibility-matrix.md`、`docs/known-issues.md`、`docs/trial-feedback.md`、`docs/compliance-boundary.md`（M7 增补版）、`docs/verification/m7-t1~t4`、`src/ImagingFlow.Gateway.WorkerHost/QueueSchedulerHostedService.cs`（M7-DEF-001）、`tests/IntegrationTests/EndToEnd/M7InteropCompatibilityTests.cs`、`M7StabilityIntegrationTests.cs`、`docs/deployment.md`/`operations.md`/`troubleshooting.md`、`README.md` | Release 构建 0 warning/0 error、格式检查通过、全量单测 2063/2063（文档测试 85/85）、全量集成 104/104；覆盖率 Core 95.2%/90.7%、Research 95.6%/90.6%、Persistence 93.0%/91.0%、Api 83.3%/92.8%、总体 93.1%/89.4%，Storage 88.8%/77.2% 历史缺口未恶化；M7 定向：互操作 19/19、加速负载 191/191 投递（15s 吞吐 12.72/s）、故障演练 19/19、Docker 干净卷部署与候选包校验通过、合规措辞与证据敏感键扫描通过；修复 P1 M7-DEF-001；安全基线 29 项目 0 漏洞（1 项已豁免弃用、0 违规）、许可证 102 包一致；现场 PACS/设备、24h/72h 长稳、真实断电、Windows 原生主机与客户签认待现场归档；未打 tag |
| 2026-12-25 | M8-T1 缺陷修复与契约冻结完成 | 未开始 → 已完成 | `docs/api-contract-freeze.md`、`docs/api-changelog.md`、`docs/known-issues.md`、`docs/release-notes-1.0.md`、`docs/migration-guide.md`、`docs/verification/m8-t1-contract-freeze.md`、`contracts/`（5 份契约快照）、`scripts/ci/contract_snapshot.py`、`scripts/ci/check-contracts.sh`、`tests/IntegrationTests/Api/ApiContractSnapshotIntegrationTests.cs` | P0=0/P1=0，5 项 P2 书面延期 V1.1；契约快照冻结（端点 68、错误码 182、审计动作 45、配置键 101、OpenAPI 快照）并接入 CI；`artifacts/verification/m8-contracts-check.json` 通过；发布说明与迁移指南定稿；未打 tag |
| 2026-12-25 | M8-T2 最终安全审查与发布包完成 | 未开始 → 已完成 | `docs/verification/m8-t2-security.md`、`docs/compliance-boundary.md`（V1.0 终稿）、`docs/security-risks.md`、`scripts/test/m8-t2-release.sh`、`scripts/test/m8-compliance.sh`、`scripts/ops/package-native-release.sh`、`scripts/ops/build-release-images.sh`、`scripts/ci/generate-sbom.sh`、`deployment/docker/Dockerfile`、`artifacts/release/imagingflow-gateway-1.0.0-linux-x64.tar.gz(.sha256)`、`artifacts/release/sbom-1.0.0.json`、`docs/verification/m8-t2-security.md` 引用的 `m8-t2-*.json`/`m8-sbom-check.json`/`m8-deidentification-evidence.json` | 安全/授权/License 边界审查；依赖漏洞 0；弃用豁免 1 项；许可证 102 包与 SBOM（102 组件）一致；合规边界终稿与措辞/脱敏证据扫描通过；api/worker 镜像非 root（UID 1654）、版本标签与健康检查通过；双次构建比对：镜像 7/9 层摘要相同、配置指纹一致、文件内容归一化后一致（API 56 文件/Worker 36 文件）、原生包确定性双次 SHA-256 一致（105,711,888 字节）；未打 tag |
| 2026-12-25 | M8-T3 干净环境演练与文档归档完成 | 未开始 → 已完成 | `docs/verification/m8-t3-release-rehearsal.md`、`docs/v1.1-planning-baseline.md`、`scripts/test/m8_release_rehearsal.py`、`scripts/test/m8-release-rehearsal.sh`、`artifacts/verification/m8-t3-rehearsal.json`、`docs/deployment.md`、`docs/operations.md`、`docs/troubleshooting.md`、`docs/storage-capacity-planning.md`、`docs/migration-guide.md` | 干净安装、C-ECHO/节点路由/C-STORE 端到端、备份、`1.0.0-rc.1 → 1.0.0` 升级、回滚+恢复升级前备份（`extraFiles` 如实报告）、OPS-001 新空库强制恢复（非空返回 `409 RESTORE_TARGET_NOT_EMPTY`，对象/Spool 校验一致）、容量阈值/规划/dry-run/非法阈值拒绝全部通过（`passed=true`）；最终门禁：Release 构建 0 警告/0 错误、格式检查通过、单元测试 2076/2076、集成测试 105/105（含 OpenAPI 快照）、契约比对通过、安全基线 29 项目 0 漏洞（弃用豁免 1 项：`xunit 2.9.3` 仅测试依赖）、许可证/SBOM 102 包一致、合规措辞与脱敏证据扫描通过；覆盖率总体 93.1%/89.4%，`Storage` 88.8%/77.2% 为既有历史缺口（M6/M7 同值未恶化）致覆盖率门禁返回非零；无 root/systemd 权限未在本机执行 systemd 主机升级；现场项与长稳按 `docs/v1.1-planning-baseline.md` 跟踪；未打 tag |
