# 匿名化与科研数据筛选导出操作手册

本文档说明 M6 科研筛选、匿名化、Fail-Closed 校验、烧录放行与导出运维。合规边界声明见 [compliance-boundary.md](./compliance-boundary.md)；错误码与审计动作见 [logging-and-error-codes.md](./logging-and-error-codes.md)；API 契约见 [api-endpoints.md](./api-endpoints.md) 与 [api-changelog.md](./api-changelog.md)。

> 本文档仅描述技术控制、Profile 版本、模式差异与测试证据，不构成法律或合规认证结论。

## 1. 配置

`Research` 配置节由 `ResearchOptions` 绑定，ApiHost 启动时校验：

| 配置键 | 默认值 | 说明 |
|---|---|---|
| `Research:MaxQueryObjects` | `50000` | 单次筛选/导出匹配对象上限，必须大于 0 |
| `Research:MaxQueryBytes` | `2199023255552`（2 TiB） | 单次筛选/导出匹配字节上限，必须大于 0 |
| `Research:MappingKeyPath` | 空字符串 | 32 字节映射密钥文件路径（Base64 内容，权限 0400）；为空时映射/导出失败关闭 |
| `Research:ExportRelativePath` | `export` | 导出区相对 `Gateway:DataRootPath` 的子目录，不允许绝对路径或 `..` |
| `Research:ExportCleanupEnabled` | `false` | 是否启用导出区过期清理 |
| `Research:ExportCleanupRetentionDays` | `30` | 导出产物保留天数，必须大于 0 |
| `Research:MappingAccessRoles` | `["admin"]` | 可访问映射表/重标识端点的角色列表，不能为空 |
| `Research:ReidentificationEnabled` | `false` | 重标识独立授权开关，默认禁用（禁用时返回 `REIDENTIFY_DISABLED`） |
| `Research:BurnedInOverrideEnabled` | `true` | 是否允许具备权限的用户显式放行像素烧录风险 |

示例（环境变量）：

```bash
Research__MappingKeyPath=/etc/imagingflow/research/mapping.key
Research__ExportRelativePath=export
Research__ExportCleanupEnabled=true
Research__ExportCleanupRetentionDays=30
Research__MappingAccessRoles__0=admin
Research__ReidentificationEnabled=false
Research__BurnedInOverrideEnabled=true
```

密钥文件仅需包含 32 字节随机密钥的 Base64 文本，权限必须为 `0400`，且**不进入普通备份**（备份排除清单包含 `research_mapping_key`、`deident_mapping_data`、`data_protection_key_ring`）。丢失密钥会导致既有导出映射无法解密，需按密钥管理制度单独备份与轮换。

## 2. 角色与权限

- `admin`：全部科研 API/UI 与烧录放行、映射访问。
- `research_exporter`：筛选预览、创建/查询/取消/重试导出、下载清单/报告/包；不可创建 Profile、不可放行烧录、不可访问映射表与重标识。
- `operator`、`readonly`、`auditor`：默认无科研导出权限；映射表仅 `Research:MappingAccessRoles` 中列出的角色可访问。
- 未认证返回 401；越权返回 403 并写 `auth.authorization.denied`；映射访问与放行写独立审计。

## 3. Profile 与规则表

规则表位于 `src/ImagingFlow.Gateway.Modules/Research/Deidentification/RuleTables/`：

- `ps315-annex-e.v1.json`：PS3.15 Annex E 动作表，默认规则表。
- `hipaa-safe-harbor-18.v1.json`：Safe Harbor 18 类标识补充规则。
- 动作：`REMOVE`、`DUMMY`、`DATE_ZERO`、`DATE_SHIFT`、`AGE_GENERALIZE`、`CLEAN_TEXT`、`UID_REMAP`、`KEEP`。未匹配标签默认 `REMOVE`；安全 UID 前缀保留。
- Profile 版本由 `DeidentificationProfile` 持久化，包含名称、类型、选项 JSON、规则表版本与规则快照哈希；版本只追加不覆盖。默认 Profile 名称为 `default-strict-safe-harbor`。

| Profile 类型 | 行为 | 适用与限制 |
|---|---|---|
| `StrictSafeHarbor`（默认） | DA/DT/TM 清零（`19000101` / `19000101000000` / `000000`）、年龄 ≥90 泛化 `090Y`、移除直接标识与私有信息、UID 重映射 | 不保留研究时间轴；禁止配置日期偏移天数 |
| `LongitudinalShift` | 保留时间关系：按患者 HMAC 派生稳定偏移（1–36500 天），写 `(0028,0303)=MODIFIED`；其余标识清理同严格模式 | 日期偏移由每任务密钥派生，报告需声明非 Safe Harbor 模式 |
| `Custom` | 显式选择规则表与 Retain 选项 | 默认关闭 Retain；需独立评审选项组合 |

## 4. 匿名化流水线

- 源文件只读，输出通过临时文件 + fsync + rename 原子落盘，并在输出前复核源文件 SHA-256 未变化。
- 递归处理嵌套序列；清理所有 group length；删除 `0002,0100`/`0002,0102`；File Meta 更新 `MediaStorageSOPInstanceUID` 与 `SourceApplicationEntityTitle=IMAGINGFLOW`。
- 年龄 ≥89 岁按阈值泛化为 `090Y`；日期偏移对同一患者在同一任务内固定。
- UID 全量重映射为 `2.25.*`，排除 SOPClass/TransferSyntax/ImplementationClassUID 等安全 UID；映射经 `IMappingStore` 以 AES-GCM 密文与 HMAC 索引写入数据库（不保存患者直接标识映射）。
- 像素数据与 Transfer Syntax 保持原样；源文件哈希不变。

## 5. Fail-Closed 校验器

每个导出对象写入后必须回读磁盘文件执行独立校验；任一项失败即标记 `Failed`，不进入 manifest/报告/包。错误码：

| 错误码 | 含义 |
|---|---|
| `DEID_MISSING_DECLARATION` | 缺少匿名化声明或方法不符合 Profile 要求 |
| `DEID_RESIDUAL_TAG` | 残留直接标识、私有标签或敏感 File Meta 信息 |
| `DEID_CANARY_HIT` | 合成 Canary 标识命中（字符串 VR，排除 Pixel/bulk 数据） |
| `DEID_INVALID_UID` | UID 非法或仍含原始 UID |
| `DEID_BURNED_IN_BLOCKED` | 像素烧录风险被阻断 |
| `DEID_FILE_INVALID` | 文件无法读取、缺失或结构损坏 |

校验器不依赖 License 状态：License 过期或无效时仍保持 Fail-Closed（SEC-005 回归）。

## 6. 像素烧录风险与显式放行

- `BurnedInAnnotation=YES` 或高风险模态（US/SC/ES）默认阻断为 `Blocked/Failed`，风险标记 `BurnedInRisk=true`，导出任务可为 `PartialFailed`。
- 具备权限的用户可调用 `POST /api/v1/research/exports/{id}/burned-in/override`（需 `confirm=true`）显式放行；服务仅对存在 `Blocked` 或 `Failed` 且 `ErrorCode=DEID_BURNED_IN_BLOCKED` 的可操作项生效，否则返回 `EXPORT_BURNED_IN_OVERRIDE_NOT_NEEDED`。
- 放行写入 `DEID_BURNED_IN_OVERRIDE` 审计，报告记录 `burned_in_risk_items` 与 `burned_in_override`（操作者/角色）。
- **局限：** 烧录到像素的光学标识无法通过 DICOM 标签清理消除；显式放行仅表示操作者接受风险并留痕，不等于图像已去除标识，需人工复核或源头重拍。

## 7. 导出任务与交付物

- `POST /api/v1/research/exports` 创建后同步执行并返回最终/中间状态（通常直接 `Completed`/`PartialFailed`/`PausedByStorageProtection`/`Rejected`/`Failed`）。
- 状态机：`Created → Queued → Running → Completed | PartialFailed | Failed | PausedByStorageProtection | CancelRequested → Cancelled`；`Rejected` 为终态。`PartialFailed` 可重跑（重跑后仍可能 `PartialFailed`）；`PausedByStorageProtection` 可在容量恢复后 `RetryAsync` 续跑。
- 导出区容量不足或存储保护进入 Critical/Unavailable 时暂停，不阻塞 Spool；容量预留按对象大小记录，完成后释放/核销。
- 交付目录：`<DataRootPath>/export/jobs/<jobId>/`，包含 `manifest.csv`、`deidentification-report.json`、`files/` 与可选 `package.zip`。
- `manifest.csv` 固定列：`anon_patient_key,anon_study_uid,anon_series_uid,anon_sop_uid,modality,body_part,shifted_study_date,relative_path,file_size_bytes,sha256`。
- `package_sha256` 计算：按 `relative_path` 排序累计 `"{relative_path}:{sha256}\n"` 的 SHA-256。
- 报告字段包含 `export_job_id`、`profile_mode`、`profile_name`、`rule_table_version`、`rule_snapshot_hash`、`total_count`、`exported_count`、`failed_count`、`burned_in_risk_items`、`burned_in_override`、`failed_items`、`manifest_sha256`、`package_sha256`、`error_summary` 等；不包含原始 PHI。
- 导出前后执行 `DiagnosticsPhiContentScanner` PHI 扫描；命中时删除交付包、所有已导出项置 `Failed`（`EXPORT_PHI_SCAN_FAILED`），任务 `Failed` 且可重试。
- 过期清理 `ExportCleanupService` 仅在 `ExportCleanupEnabled=true` 且超过保留天数时运行；活动/待下载/被引用的导出不清理，清理记录先写 `export_cleanup_record` 再删除目录。

## 8. 列表字段说明

- `research_query` 保存筛选条件快照、匹配对象 ID 与排除摘要，用于导出复现与审计。
- `deidentification_profile` 按名称递增版本；旧版本保持不可变。
- `deident_mapping` 中 `source_key`/`target_value` 均为 `v1:` AES-GCM 密文，`source_key_hash` 为 HMAC 索引；数据库不保存患者直接标识映射。
- `export_job`/`export_item` 记录导出状态、错误码、校验结果与包哈希；`export_cleanup_record` 记录清理结果。
