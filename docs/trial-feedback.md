# ImagingFlow Gateway 试用反馈报告（M7 本地合成演练 + 现场模板）

- **报告日期：** 2026-12-25
- **候选版本：** 0.9（M7 候选部署包 `0.9.0-m7-candidate`）
- **报告阶段：** M7-T4 草案；M8 发布前根据真实客户试用结果增补
- **关联文档：** [compatibility-matrix.md](compatibility-matrix.md)、[known-issues.md](known-issues.md)、[compliance-boundary.md](compliance-boundary.md)、[m7-t1-interop.md](verification/m7-t1-interop.md)、[m7-t2-stability.md](verification/m7-t2-stability.md)、[m7-t3-deployment.md](verification/m7-t3-deployment.md)、[m7-t4-compliance.md](verification/m7-t4-compliance.md)

> **范围声明：** 本轮“试用”在本地合成环境执行，使用合成 DICOM 数据、独立 fo-dicom 对端（InteropPeer）与 DCMTK 3.6.6、Docker/Testcontainers PostgreSQL，不使用真实患者 PHI；真实客户现场试用尚未发生，本报告不伪造客户签认或客户环境结果。现场试用时按第 5 节模板记录并归档脱敏摘要。

---

## 1. 试用基本信息

| 项目 | 本地合成演练（本轮） | 客户现场试用（待填写） |
|---|---|---|
| 试用时间 | 2026-12-25 | 待填写 |
| 试用环境 | Linux（Ubuntu 24.04）/ Docker 29.10 / PostgreSQL 16 / .NET SDK 10 / DCMTK 3.6.6 | 待填写 |
| 参与角色 | 自动化验证（互操作/长稳/部署/合规脚本）+ 交付工程复核 | 客户 IT/PACS 管理员、影像设备工程师、隐私/合规负责人、交付工程师 |
| 数据来源 | 合成 DICOM（`SyntheticDicomFixtureGenerator`、InteropPeer `generate`） | 合成对象或经客户书面批准的脱敏数据（需登记授权） |
| 试用目标 | 验证 M7 交付物：兼容矩阵、长稳/故障演练、部署体验、合规边界/证据摘要 | 现场设备/PACS 双向联调、部署/备份恢复、数据授权与合规确认 |

---

## 2. 本轮试用演练活动与结果

| 活动 | 执行方式 | 结果 | 证据 |
|---|---|---|---|
| 互操作本地联调（M7-T1） | DCMTK 3.6.6 + 独立 fo-dicom InteropPeer 与 Gateway 双向 C-ECHO/C-STORE；拒绝场景 | 19/19 集成测试通过；新增独立对端工具与矩阵 §6 现场清单 | [m7-t1-interop.md](verification/m7-t1-interop.md)、`artifacts/verification/m7-t1-*.json` |
| 稳定性与故障演练（M7-T2） | 15 秒加速负载（191 对象）+ 19 条故障演练回归 | 全部 Delivered、0 虚假成功/失败；发现并修复 M7-DEF-001（P1）；19/19 故障演练通过 | [m7-t2-stability.md](verification/m7-t2-stability.md)、`artifacts/verification/m7-t2-*.json` |
| 部署体验（M7-T3） | systemd 单元静态校验、Docker Compose 干净卷部署、候选部署包构建校验 | 见 [m7-t3-deployment.md](verification/m7-t3-deployment.md) 与 `artifacts/verification/m7-t3-deployment-results.json` 的实测结果 | [m7-t3-deployment.md](verification/m7-t3-deployment.md)、`artifacts/verification/m7-t3-candidate-package.json` |
| 合规边界与脱敏证据（M7-T4） | 合规边界增补、证据白名单摘要、敏感键与绝对措辞扫描、文档/链接测试 | 摘要见 `artifacts/verification/m7-t4-compliance-summary.json` | [m7-t4-compliance.md](verification/m7-t4-compliance.md) |

---

## 3. 试用反馈项（来自本轮演练与文档走查）

| ID | 类型 | 反馈/发现 | 处理 | 状态 |
|---|---|---|---|---|
| FB-001 | 缺陷（P1） | 持续负载体发现快速投递后 Worker 等待心跳 20 秒导致吞吐崩塌（每 60 秒仅 8 个对象 Delivered） | 修复 `QueueSchedulerHostedService.RunHeartbeatAsync` 使用任务级租约取消令牌；增加稳定性集成回归 | 已修复并验证（M7-DEF-001） |
| FB-002 | 部署体验 | 只有部署文档说明，缺少可重复构建并校验的候选部署包与校验和 | 新增 `scripts/ops/package-release.sh`，产出带 `manifest.json` 与 `.sha256` 的 tar.gz；部署文档补充发布/升级/回滚与包校验步骤 | 已处理 |
| FB-003 | 兼容性流程 | 原文档缺少现场兼容性登记字段与对端实现身份来源，现场联调难以复用 | 新增 [compatibility-matrix.md](compatibility-matrix.md)：列明 DCMTK/独立 fo-dicom 对端身份、场景矩阵、Transfer Syntax 层级、现场检查清单与禁止静默接受原则 | 已处理 |
| FB-004 | 缺陷管理 | 试用发现的缺陷、已知限制与后续需求未集中记录，V1.0 阻塞项不清晰 | 新增 [known-issues.md](known-issues.md)：缺陷分级、M7-DEF-001 根因/修复/回归、已知限制、需求清单与试用处理流程 | 已处理 |
| FB-005 | 合规证据 | 缺少“哪些证据可以归档/如何脱敏/禁止绝对合规措辞”的可执行规则与检查 | 合规边界新增 §6–§10 增补；新增 `scripts/test/m7-compliance.sh` 扫描敏感键与绝对措辞并生成脱敏证据摘要 | 已处理 |
| FB-006 | 可观测性/运维 | 长稳只覆盖加速短窗口，24h/72h 与真实断电未取得数据 | 明确替代范围；稳定性脚本支持 `--duration-seconds 86400/259200`；列为预生产/试用现场待办（M7-OBS-002/OBS-005） | 待现场/预生产执行 |
| FB-007 | 客户现场 | 客户实际 PACS/设备型号、SOP/Transfer Syntax、TLS/证书、压缩对象尚未实测 | 提供矩阵 §6 检查清单与现场签认字段；本轮未伪造结果；列为 M7-REQ-001 | 待现场执行 |
| FB-008 | 合规签认 | 数据使用审批、脱敏模式选择、脱敏证据摘要与边界确认需客户/机构签认 | 合规模板已提供（[compliance-boundary.md](compliance-boundary.md) §6.2）；现场签署后归档 | 待现场执行 |

---

## 4. 缺陷与需求清单摘要

完整清单见 [known-issues.md](known-issues.md)：

- **已修复缺陷：** M7-DEF-001（P1，调度心跳阻塞吞吐；已修复 + 回归）。
- **待现场/预生产验证（不阻塞本地交付，阻塞 V1.0 现场准出）：**
  - M7-OBS-001 / M7-REQ-001：客户实际 PACS/设备现场实测；
  - M7-OBS-002 / M7-REQ-002：24h（可选 72h）长稳；
  - M7-REQ-003：目标主机干净部署/备份恢复演练；
  - M7-REQ-004：合规边界与脱敏证据客户签认；
  - M7-OBS-003 / M7-REQ-007：Windows 主机部署路径（如客户不使用 Docker/WSL2）；
  - M7-OBS-004：现场如使用 JPEG 系列压缩语法的专项联调。
- **后续版本需求（V1.1+）：** 矩阵外 SOP Class/Transfer Syntax 扩展流程、断电/宿主机重启自动化演练、现场反馈的界面/文档改进（见 known-issues §3 需求池）。

---

## 5. 现场试用反馈记录模板（客户现场填写）

### 5.1 现场环境与授权

| 字段 | 记录 |
|---|---|
| 客户/机构名称（归档时可脱敏） | 待填写 |
| 试用日期与地点 | 待填写 |
| 数据使用审批/伦理审查编号（如适用） | 待填写 |
| 使用数据类型（合成 / 经批准脱敏 / 经批准真实 PHI） | 待填写（真实 PHI 需附授权范围） |
| 候选部署包版本与 SHA-256 | 待填写（对照 `artifacts/verification/m7-t3-candidate-package.json`） |
| 部署方式（Docker Compose / systemd 原生 / 其他） | 待填写 |
| 操作系统与版本 | 待填写 |

### 5.2 现场验证结果

按 [compatibility-matrix.md](compatibility-matrix.md) §6 逐项填写，至少包含 1 种设备 + 1 种 PACS；并记录：

| 验证项 | 结果（通过/失败/不适用） | 证据（脱敏摘要/日志片段） |
|---|---|---|
| 干净部署与健康检查 `/health/live`、`/health/ready` | 待填写 | 待填写 |
| 备份创建与恢复核对（含 `missingFiles/extraFiles/checksumMismatches`） | 待填写 | 待填写 |
| 设备 C-ECHO / C-STORE → Gateway 入库与审计 | 待填写 | 待填写 |
| Gateway → PACS 投递成功与 UID/数据集一致 | 待填写 | 待填写 |
| 拒绝场景（不支持 SOP/TS、容量保护） | 待填写 | 待填写 |
| 如启用宽容解析：白名单、审计与风险评估 | 待填写 | 待填写 |
| 如启用 TLS/mTLS：证书校验、轮换与拒绝场景 | 待填写 | 待填写 |
| 24h 长稳结果（如现场执行） | 待填写 | 待填写 |

### 5.3 客户反馈与签认

| 字段 | 记录 |
|---|---|
| 主要优点/可接受项 | 待填写 |
| 现场发现的问题（编号对应 known-issues） | 待填写 |
| 新增需求与优先级（V1.0 阻塞 / 后续） | 待填写 |
| 是否同意进入下一阶段试用/验收及前提条件 | 待填写 |
| 客户 IT/PACS 管理员签认 | 待填写 |
| 隐私/合规负责人签认（如适用） | 待填写 |
| 交付工程师签认 | 待填写 |

---

## 6. 脱敏证据摘要与合规声明

- 本轮归档证据仅包含合成测试元数据、计数、耗时、吞吐、内存、配置键名、测试 UID 与包 SHA-256；不包含真实患者数据、真实凭据、`.env`、连接串密码、API Key、证书私钥、License 载荷或映射密钥。
- 已由 `scripts/test/m7-compliance.sh` 扫描 `artifacts/verification/m7-*.json` 的敏感键与 M7 文档的绝对合规措辞，并生成 `artifacts/verification/m7-t4-compliance-summary.json`（含文件 SHA-256）。
- 本报告与所有交付材料不声称任何第三方认证或绝对合规结论；合规边界与客户责任见 [compliance-boundary.md](compliance-boundary.md)。
