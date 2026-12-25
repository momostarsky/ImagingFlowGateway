# 合规边界声明（V1.0 终稿）

本文档为 ImagingFlow Gateway 合规边界声明的唯一来源。M6-T9 起草初稿；M7-T4 根据客户试用反馈增补；M8-T2 冻结终稿（2026-12-25）。本文档描述技术控制、Profile 版本、模式差异、已知局限与验证证据，不构成法律意见，也不代表任何第三方认证或合规结论。

## 1. 适用范围

- 本声明覆盖 M6 匿名化与科研数据筛选导出能力、M7 互操作兼容范围、宽容解析与部署/运维合规边界：筛选冻结、Profile/规则表、匿名化流水线、映射加密存储、Fail-Closed 校验、像素烧录放行、导出任务与清理，以及跨实现互操作、试用证据归档与现场签认要求。
- 不覆盖：客户既有 PACS/工作站、第三方后处理软件、已烧录进像素的光学标识、外部存储介质残留、客户基础设施的物理/网络/访问控制。

## 2. 技术控制摘要

| 控制项 | 实现 | 证据 |
|---|---|---|
| 默认严格匿名化 | 默认 Profile `default-strict-safe-harbor`（`StrictSafeHarbor`）清零日期、泛化高龄、移除直接标识 | `DeidentificationPipelineTests`、`M6ResearchExportIntegrationTests` |
| 递归与私有信息清理 | 嵌套序列递归动作、私有标签/Private Creator、File Meta 更新、Group Length 清理 | `DeidentificationPipelineTests` |
| 原始文件保护 | 源文件只读、输出前后 SHA-256 一致性门禁、原子写入 | `DeidentificationPipelineTests` |
| Fail-Closed 校验 | 6 项独立回读校验（声明、残留、Canary、UID、烧录、文件完整性） | `DeidentificationValidatorTests` |
| 映射加密 | AES-GCM `v1:` 密文 + HMAC 索引；密钥文件 0400 且不入普通备份 | `EncryptionAndMappingStoreTests`、`M6PersistenceStoreTests` |
| 访问边界 | `research_exporter` 与映射独立角色策略、重标识默认禁用、放行需显式确认并审计 | `M6ResearchExportIntegrationTests` |
| 无 PHI 交付 | manifest/report 字段白名单、PHI 扫描命中删除交付并置失败 | `ExportJobServiceTests` |
| 存储保护 | 导出容量预留、Critical 暂停与恢复、清理保护 | `ExportCapacityAndStateMachineTests`、`ExportJobServiceTests` |

## 3. 模式差异

- `StrictSafeHarbor`：清除直接标识与日期精度（日期清零），符合 Safe Harbor 风格的技术脱敏目标；不保留时间关系。
- `LongitudinalShift`：使用每任务密钥与患者 HMAC 派生固定日期偏移（写入 `(0028,0303)=MODIFIED`），用于纵向研究；报告必须声明该模式，不应将其表述为 Safe Harbor 模式。
- `Custom`：允许显式规则表与 Retain 选项组合，默认关闭 Retain；需单独评审，不在本声明中作统一效果承诺。

## 4. 已知局限与独立审查要求

1. **像素烧录**：烧录到像素中的患者信息或标识无法通过标签匿名化移除。US/SC/ES 或 `BurnedInAnnotation=YES` 默认阻断；显式放行仅属风险接受与审计，不代表图像已去标识。
2. **原始 PHI 进入运行环境**：本软件不消除源 DICOM 中既有 PHI；需由部署方保证源数据合法获取、访问控制与网络隔离。
3. **重标识边界**：V1.0 默认关闭重标识（`Research:ReidentificationEnabled=false`）；如启用或开放映射访问，需独立授权评审并保护映射密钥与访问日志。
4. **独立审查**：在将任何导出数据用于研究、发布或对外提供前，使用方应完成机构伦理/隐私审查与人工抽样复核；不得仅依赖本软件输出。
5. **绝对措辞限制**：文档、界面与报告不得宣称“已获得 HIPAA 认证”或类似绝对合规结论；仅陈述技术控制、Profile 版本、模式差异与测试证据。

## 5. 验证与证据

- M6 任务验证记录：`docs/verification/m6-t1-research-filter.md` 至 `docs/verification/m6-t9-report.md`。
- 单元/集成证据：`artifacts/verification/m6-unit-coverage-summary.json`、`artifacts/verification/m6-research-export-results.json`。
- 回归门禁：Release 构建零告警、格式检查、安全漏洞扫描与许可证检查均通过；覆盖率目标：Research ≥90% line/branch、Api ≥80% line、Core/Persistence ≥90%，Storage 历史缺口未恶化。
- **M7 增补（2026-12-25）：** 互操作/稳定性/部署试用验证记录见 `docs/verification/m7-t1-interop.md`、`docs/verification/m7-t2-stability.md`、`docs/verification/m7-t3-deployment.md`、`docs/verification/m7-t4-compliance.md`；兼容矩阵见 `docs/compatibility-matrix.md`；缺陷与已知限制见 `docs/known-issues.md`；试用反馈见 `docs/trial-feedback.md`；脱敏证据摘要见 `artifacts/verification/m7-t4-compliance-summary.json`。

---

## 6. M7-T4 试用反馈增补（试用范围、责任与边界）

### 6.1 试用数据与授权边界

- **本地验证环境：** 仅使用合成 DICOM 数据集（`SyntheticDicomFixtureGenerator` 与独立对端 InteropPeer 确定性生成）、合成患者标识（如 `SYN-INTEROP-0001`、`SYNTHETIC^INTEROP`）、本地开发占位凭据；不使用任何真实患者数据。
- **客户现场试用：** 如需使用真实患者数据或含 PHI 的 DICOM 对象，必须由客户/机构先完成合法获取依据、数据使用审批/伦理审查（如适用）与访问授权，并在现场记录中登记审批范围；未获书面批准前，现场联调只使用合成测试对象或经批准的脱敏对象。
- **去标识不是匿名化的法律结论：** 系统提供的技术控制（Profile、Fail-Closed 校验、审计、导出白名单）不替代机构对“去标识/匿名化”适用法律与监管标准的判断；任何对外研究/共享前的独立审查责任仍在使用方。

### 6.2 试用角色与签认（现场执行）

| 角色 | 职责 | 签认字段 |
|---|---|---|
| 客户 IT / PACS 管理员 | 现场网络、AE Title 白名单、PACS/设备参数、TLS 证书、联调确认 | 姓名/日期/签字：待现场填写 |
| 客户影像/设备工程师 | C-ECHO/C-STORE 双向、压缩语法与厂商私有标签确认 | 姓名/日期/签字：待现场填写 |
| 机构隐私/合规负责人（如适用） | 数据使用审批、脱敏模式选择、导出与重标识策略确认 | 姓名/日期/签字：待现场填写 |
| 交付/试用工程师 | 按矩阵清单执行验证、缺陷登记、证据归档（仅脱敏摘要） | 姓名/日期/签字：待现场填写 |

### 6.3 本地试用演练与现场待办边界

- 本轮 M7 在本地合成环境完成互操作（DCMTK 3.6.6 + 独立 fo-dicom 对端）、加速长稳与故障演练、Docker 干净卷部署与候选包验证；**不伪造客户现场签认、不宣称已完成真实客户环境试用**。
- 现场尚需完成：客户实际 PACS/设备联调（[compatibility-matrix.md](compatibility-matrix.md) §6）、24h/72h 长稳（`scripts/test/m7-stability.sh --duration-seconds 86400`）、目标主机干净部署/备份恢复演练（[deployment.md](deployment.md)）、合规边界签署。对应待办登记于 [known-issues.md](known-issues.md) 与 [trial-feedback.md](trial-feedback.md)。

---

## 7. 脱敏证据摘要规则（M7 试用归档）

**允许归档的证据类型：**

| 证据 | 内容限制 |
|---|---|
| 自动化测试结果 JSON/TRX | 测试名、通过/失败计数、耗时、合成对象 UID（由确定性生成器产生，不对应真实患者） |
| 可观测性/性能摘要 | 吞吐、延迟分位、内存工作集字节、对象/任务计数、错误码；不含患者字段值 |
| 配置与部署检查 | 服务/健康/卷挂载检查结果、systemd 指令检查、包 SHA-256；**不包含** `.env`、连接串密码、API Key、License 载荷、证书私钥或映射密钥 |
| 互操作结果 | Calling/Called AE Title、Transfer Syntax UID、SOP Class/Instance UID（测试数据）、响应状态 |

**禁止归档：** 原始 DICOM 文件（含 PHI 或测试数据原件不进入证据目录）、原始日志全文（可能含对象标识/路径）、`.env`、`idempotency`/API Key、`deident_mapping` 映射记录、密钥环、证书私钥、真实患者姓名/病历号/检查号。

**脱敏执行方式：** 证据由脚本生成白名单元数据；`scripts/test/m7-compliance.sh` 对 `artifacts/verification/m7-*.json` 执行敏感键扫描（`password`、`secret`、`connectionString`、`apiKey`、`token`、`privateKey` 等）与 M7 文档绝对合规措辞扫描；命中即失败并输出摘要报告。摘要输出：`artifacts/verification/m7-t4-compliance-summary.json`（含文件 SHA-256 与大小，便于完整性追溯）。

---

## 8. 互操作、宽容解析与拒绝边界

1. **默认严格：** `Dicom:Compatibility:PermissiveParsingEnabled=false` 时仅接受 [compatibility-matrix.md](compatibility-matrix.md) 与 [dicom-support-matrix.md](dicom-support-matrix.md) 列明的 SOP Class / Transfer Syntax；未列入者拒绝且不产生成功状态、不落库。
2. **宽容解析最小授权：** 启用时 `AllowedCallingAeTitles` 必须显式配置为具体调用方（≤16 字符，禁止通配/空）；仅对白名单调用方的允许语法生效，写入 `PERMISSIVE_PARSING_USED` 审计（关联与对象级）；白名单外调用方拒绝且不写“已使用宽容解析”的误导审计。
3. **不得绕过拒绝：** 现场为“让设备能发”而关闭拒绝/添加通配 AE 属高风险变更，需书面风险评估、更新矩阵与回归验证；严禁通过修改校验或隐式接受实现兼容。
4. **互操作证据范围：** 本地证据覆盖 DCMTK 3.6.6 与独立 fo-dicom 对端两种实现；客户实际设备/PACS 的 SOP/Transfer Syntax/厂商私有行为仍需现场逐台确认，未确认前不得假定兼容。

---

## 9. 部署与运维合规责任（M7 增补）

| 事项 | 要求 | 证据/文档 |
|---|---|---|
| 服务账户与最小权限 | systemd 使用 `imagingflow` 系统用户；`ProtectSystem=strict`；API 仅可写 `/var/lib/imagingflow`、`/var/backups/imagingflow`；Worker 仅写 `/var/lib/imagingflow` | `deployment/systemd/*.service`、`docs/verification/m7-t3-deployment.md` |
| 管理 API 访问 | 默认仅回环监听；公网暴露需防火墙/反向代理/HTTPS 与强管理员凭据；不得暴露数据库端口 | [deployment.md](deployment.md) §9、[security.md](security.md) |
| 备份与恢复边界 | 备份排除 `deident_mapping` 数据与 DataProtection 密钥环；备份目录与 `.env` 权限受控；恢复后核对 `missingFiles`/`extraFiles`/`checksumMismatches` | [deployment.md](deployment.md) §8、[operations.md](operations.md) |
| 日志与审计 | 日志不输出秘密/密钥/完整配置快照；合规追溯依赖应用审计与基础设施日志保护；未提供第三方不可篡改 WORM 存储 | [operations.md](operations.md)、[known-issues.md](known-issues.md) |
| 配置与 License | 连接串/API Key/证书密码/License 通过环境变量或受控文件注入，不写入仓库/证据/公开日志；License 失效不阻断核心安全能力 | [deployment.md](deployment.md) §10、[licensing.md](licensing.md) |

---

## 10. 对外措辞规范

- **允许：** 客观描述技术控制与验证范围，例如“采用 Strict Safe Harbor 风格的标签脱敏配置并执行 6 项回读校验”“针对列明 SOP Class/Transfer Syntax 提供 C-ECHO/C-STORE”“提供审计与告警能力，验证证据见……”“设计用于降低误发送与虚假成功风险”。
- **禁止：** 任何绝对或认证式表述，包括但不限于声称产品“符合/通过 HIPAA”“已获得合规认证”“可保证完全匿名化/无 PHI 残留”“适用于任何监管场景”；文档、界面、报告与销售材料均应遵循本规范。
- **对外交付前：** 由使用方完成机构审查与人工抽样复核；涉及客户名称、真实病例、内部 IP/域名的证据需先行脱敏或移除。


---

## 11. M8-T2 终稿冻结（V1.0）

- **冻结状态：** 本文档为 V1.0 唯一合规边界来源，随 1.0.0 发布冻结；其他文档、界面与报告引用本声明，不得另立冲突口径。
- **终稿复核范围：** 认证/授权矩阵、日志与诊断包脱敏、TLS/mTLS、License 能力边界、依赖漏洞与许可证清单、脱敏证据（DEID-001~011、EXP-001~006）与独立校验器报告，详见 [m8-t2-security.md](verification/m8-t2-security.md) 与 `artifacts/verification/m8-t2-compliance-summary.json`、`artifacts/verification/m8-deidentification-evidence.json`（生成命令：`bash scripts/test/m8-compliance.sh`）。
- **Profile 与规则快照冻结：** 默认 Profile `default-strict-safe-harbor` 版本 1；规则表 `ps315-annex-e.v1` 快照哈希 `70b2f4be57f3257c87753ba832fb804a0cc1febff432831eb0539112aac9cc0a`，`hipaa-safe-harbor-18.v1` 快照哈希 `eeaef448ab5028a712bdb8234bb62d1f89591df0b2aba508f44bbbe095cf57f4`；变更需新版本 Profile 规则表并重新归档证据。
- **措辞约束：** 全仓库（除本文档列出禁止示例外）禁止绝对合规宣称；CI 与 `scripts/test/m8-compliance.sh` 扫描阻断。
- **变更控制：** V1.0 发布后对本文档的实质性修改须经安全/合规评审、更新 [known-issues.md](known-issues.md) 与发布说明，并在 V1.1 基线中登记；不得降低既有边界或删除限制说明。
