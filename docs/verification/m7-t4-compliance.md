# M7-T4：合规边界增补、脱敏证据摘要与试用反馈记录

- **日期：** 2026-12-25
- **任务：** M7-T4 合规边界的试用反馈增补、脱敏证据摘要规则与扫描、试用反馈报告、缺陷与需求清单
- **交付文档：**
  - [compliance-boundary.md](../compliance-boundary.md)（新增 §6–§10：试用数据授权/角色签认、脱敏证据规则、互操作与宽容解析边界、部署运维合规责任、对外措辞规范）
  - [known-issues.md](../known-issues.md)（缺陷分级、M7-DEF-001、已知限制、需求清单、试用期处理流程）
  - [trial-feedback.md](../trial-feedback.md)（本地合成演练反馈报告 + 现场试用模板/签认字段）
- **验证脚本：** `scripts/test/m7-compliance.sh`

---

## 1. 执行与检查结果

```bash
bash scripts/test/m7-compliance.sh
```

脚本检查项与结果：

| 检查项 | 内容 | 结果 |
|---|---|---|
| `requiredDocsPresent` | `compliance-boundary.md`、`known-issues.md`、`trial-feedback.md`、`compatibility-matrix.md`、`verification/m7-t1..t4` 均存在 | 通过 |
| `complianceBoundaryHasM7Addendum` | 合规边界包含 M7-T4 增补 | 通过 |
| `noAbsoluteComplianceClaims` | 扫描对外/试用文档（README、兼容矩阵、试用反馈、已知问题、部署/运维/排障、M7 验证记录）中的绝对合规措辞（英文认证式表述与绝对化保证类措辞） | 0 命中，通过（`compliance-boundary.md` 自身列出禁止示例，按脚本说明排除并另行校验存在性/增补） |
| `noSensitiveKeysInEvidence` | 递归扫描 `artifacts/verification/m7-*.json` 键名中的 `password`/`secret`/`connectionString`/`apiKey`/`token`/`privateKey`/`deident_mapping`/`patientName`/`patientId` | 0 命中，通过 |
| `evidenceFilesPresent` | 存在 M7 证据 JSON 并计算 SHA-256 | 通过（条目与哈希见摘要 JSON） |

输出：`artifacts/verification/m7-t4-compliance-summary.json`。

> 注：`scripts/test/m7-deployment.sh` 已将 Compose 配置校验为临时文件并及时清理，不把解析后的 `.env`（含本地占位密码）写入证据目录；`m7-t4-compliance-summary.json` 仅记录证据文件哈希/大小/脱敏分类，不含业务载荷明细。

---

## 2. 合规边界增补要点（§6–§10）

1. **试用数据与授权：** 本地只用合成 DICOM 与合成标识；客户现场使用真实 PHI 前必须完成数据使用审批/伦理审查（如适用）与访问授权并登记；去标识技术控制不替代机构的法律/监管判断。
2. **角色与签认：** 定义客户 IT/PACS 管理员、影像设备工程师、隐私/合规负责人、交付工程师职责与签认字段；本地不伪造签认，现场试用后签署归档。
3. **脱敏证据摘要规则：**
   - 允许：合成测试元数据、测试名与计数、吞吐/延迟/内存、健康与卷挂载检查结论、AE Title、Transfer Syntax/SOP UID（测试生成）、包 SHA-256。
   - 禁止：原始 DICOM、原始日志全文、`.env`、连接串密码、API Key、`deident_mapping`、密钥环、证书私钥、License 载荷、真实患者标识。
   - 执行：`scripts/test/m7-compliance.sh` 敏感键扫描 + 摘要 JSON。
4. **互操作与宽容解析边界：** 默认严格矩阵；宽容解析仅白名单 Calling AE + 显式允许语法并写入 `PERMISSIVE_PARSING_USED` 审计；不得为兼容关闭拒绝或添加通配 AE；客户设备需现场按矩阵确认。
5. **部署运维合规责任：** 最小权限 unit、管理 API 默认回环、备份排除映射与密钥环、`.env`/证书/License 不进入仓库/日志/证据、License 失效不阻断核心安全能力。
6. **对外措辞规范：** 允许客观描述技术控制与验证范围；禁止认证式或绝对保证类表述；对外交付前完成机构审查与脱敏。

---

## 3. 试用反馈、缺陷与需求

- **反馈报告：** [trial-feedback.md](../trial-feedback.md) 记录本地合成演练的基本信息、四项活动结果、8 条反馈项（FB-001..FB-008，含已修复的 M7-DEF-001、新增部署包/兼容矩阵/缺陷清单/合规证据扫描等处理），以及现场试用环境、验证结果与客户签认模板。
- **缺陷与已知限制：** [known-issues.md](../known-issues.md)
  - 已修复：`M7-DEF-001`（P1，队列调度心跳阻塞导致持续负载吞吐崩塌；已修复并由稳定性集成测试回归）。
  - 未关闭/待现场：客户 PACS/设备现场实测（`M7-OBS-001`）、24h/72h 完整长稳（`M7-OBS-002`）、Windows 原生路径（`M7-OBS-003`）、JPEG 系列现场压缩联调（`M7-OBS-004`）、真实断电/数据库 kill 演练（`M7-OBS-005`）。
- **需求清单：** `M7-REQ-001..008`，明确 V1.0 试用准出项与 V1.1+ 后续项；P0/P1/P2/P3 处理流程写入 known-issues §4。

---

## 4. 合规声明与边界

- 全部 M7 文档与脚本不包含、也不生成任何认证式或绝对合规结论；未声称产品获得第三方认证或可替代机构合规评估。
- 证据分类：`de-identified synthetic verification metadata; no real patient data or credentials`。
- 本记录与 `known-issues.md`/`trial-feedback.md` 中的“待现场”事项保持未完成状态，待真实客户环境执行后补充脱敏记录与签认，不在本地伪造。

---

## 5. 证据文件

| 文件 | 内容 |
|---|---|
| `artifacts/verification/m7-t4-compliance-summary.json` | 文档齐全性、措辞扫描、证据敏感键扫描、M7 证据文件哈希/大小与总通过标记 |
| 本文件 | M7-T4 验证记录 |
| [known-issues.md](../known-issues.md)、[trial-feedback.md](../trial-feedback.md)、[compliance-boundary.md](../compliance-boundary.md) | 文档交付 |

---

## 6. 结论

- 合规边界已完成 M7 试用反馈增补；对外/试用文档无绝对合规措辞命中；M7 证据 JSON 无敏感键命中；脱敏证据摘要哈希已生成。
- 试用反馈报告、缺陷与需求清单交付完成，现场试用模板与签认字段就绪；真实客户现场数据授权、签认与验证按 `M7-REQ-001..004` 在现场执行并归档。

---

## 7. 最终质量门禁复核（2026-12-25）

| 门禁 | 结果 |
|---|---|
| Release 构建 | 0 警告 / 0 错误（含 `InteropPeer` 与全部测试项目） |
| 格式检查 | `dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore` 通过 |
| 全量单元测试 | 2063/2063 通过；文档测试 85/85 通过（含 M7 文档/脚本/状态断言） |
| 单元覆盖率 | Core 95.2%/90.7%、Research 95.6%/90.6%、Persistence 93.0%/91.0%、Api 83.3%/92.8%、总体 93.1%/89.4%；Storage 88.8%/77.2% 为历史缺口且未恶化 |
| 全量集成测试 | 104/104 通过（新增 M7 互操作 3、稳定性负载 1） |
| M7 定向验证 | 互操作 19/19；加速负载 15s 191/191 投递且故障演练 19/19；Docker 干净卷部署通过；候选包（17,244,424 字节，SHA-256 `56cfe0d1…ac597`）校验通过；合规扫描通过 |
| 安全基线 | 29 项目、0 漏洞发现、1 项已豁免弃用、0 违规 |
| 许可证清单 | 102 包一致（`generate-licenses.sh --check` 通过） |

**说明：** 全量单元测试的 Storage 历史缺口按项目既有口径不恶化；覆盖率门禁工具对 Storage 仍报告 FAIL 条目，M7 未新增 Storage 业务代码，其行/分支与基线一致（88.8%/77.2%）。以上门禁结果均可由仓库脚本与本地合成环境复现；真实客户现场项不在上表“通过”范围内。
