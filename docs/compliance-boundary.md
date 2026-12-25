# 合规边界声明（初稿）

本文档为 ImagingFlow Gateway 合规边界声明的唯一来源。M6-T9 起草初稿；M7-T4 根据客户试用反馈增补；M8-T2 冻结终稿。本文档描述技术控制、Profile 版本、模式差异、已知局限与验证证据，不构成法律意见，也不代表任何第三方认证或合规结论。

## 1. 适用范围

- 本声明覆盖 M6 匿名化与科研数据筛选导出能力：筛选冻结、Profile/规则表、匿名化流水线、映射加密存储、Fail-Closed 校验、像素烧录放行、导出任务与清理。
- 不覆盖：客户既有 PACS/工作站、第三方后处理软件、已烧录进像素的光学标识、外部存储介质残留。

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
