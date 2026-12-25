# 已知问题、缺陷与需求清单

- **更新日期：** 2026-12-25（M8-T1 缺陷冻结复核）
- **关联文档：** [M7-T2 稳定性与故障演练记录](verification/m7-t2-stability.md)、[M7-T1 互操作记录](verification/m7-t1-interop.md)、[M7-T3 部署验证记录](verification/m7-t3-deployment.md)、[M7-T4 合规边界增补](verification/m7-t4-compliance.md)、[试用反馈报告](trial-feedback.md)、[M8-T1 契约与缺陷记录](verification/m8-t1-contract-freeze.md)
- **严重级别定义：** P0 = 数据丢失/虚假成功/安全越权；P1 = 主要流程受阻或明显性能/稳定性缺陷；P2 = 不影响主流程的功能缺口/兼容性限制；P3 = 体验或文档改进。

---

## 1. 缺陷清单（Defects）

### 已修复（M7 发现并回归）

| ID | 级别 | 标题 | 发现场景 | 根因 | 修复 | 回归验证 | 状态 |
|---|---|---|---|---|---|---|---|
| M7-DEF-001 | P1 | 快速投递完成后队列调度 Worker 被心跳等待阻塞约 20 秒，持续负载投递吞吐崩塌 | M7-T2 加速长稳负载（原每 60 秒仅约 8 个对象 Delivered） | `QueueSchedulerHostedService.RunHeartbeatAsync` 的 `Task.Delay` 使用 `stoppingToken` 而非任务级 `leaseLostCts.Token`；任务完成时 finally 取消租约令牌但心跳仍在等待下一个续租周期，`ProcessLeaseAsync` 等待心跳退出导致 Worker 空等 | `RunHeartbeatAsync` 改用 `leaseLostCts.Token` 等待与续租，取消时立即返回；租约丢失逻辑保持 | `M7StabilityIntegrationTests.SustainedSyntheticLoad_DeliversAllObjectsWithoutFalseSuccess`：修复前 56 对象/60 秒仅 8 Delivered，修复后 15 秒 191 对象全部 Delivered；详见 [m7-t2-stability.md](verification/m7-t2-stability.md) | 已修复并验证 |

### 未关闭缺陷

| ID | 级别 | 标题 | 影响 | 当前状态/缓解 | 计划 |
|---|---|---|---|---|---|
| M7-OBS-001 | P2 | 客户实际 PACS/设备尚未在本地环境完成现场实测 | 无法预判具体厂商私有扩展、压缩参数集、超时行为 | 已提供 [compatibility-matrix.md](compatibility-matrix.md) §6 现场检查清单与两种独立实现（DCMTK + InteropPeer）本地自动化验证；现场逐项实测回填 | M7 试用现场完成并归档记录 |
| M7-OBS-002 | P2 | 24h/72h 连续长稳未在本次本地验证窗口完整执行 | 长时间内存/句柄/日志增长趋势未取得完整 24h 数据 | 按 M7 计划风险缓解条款采用加速负载 + 趋势指标替代；提供 `bash scripts/test/m7-stability.sh --duration-seconds 86400`（可选 72h）脚本复现；15 秒加速验证通过 | 上线前在预生产/试用环境执行 24h 长稳并归档结果 |
| M7-OBS-003 | P2 | 原生 Windows 部署未在 Windows 主机实测（Docker Desktop/WSL2 路径有文档） | Windows 现场安装路径差异 | 推荐 Docker Compose 或 WSL2；部署文档已注明；本环境仅做 Linux 原生与容器验证 | 若客户选择 Windows 原生，在 Windows 试用主机按部署文档验证并补充记录 |
| M7-OBS-004 | P2 | JPEG 系列压缩 Transfer Syntax 仅代码级/单元与编解码器初始化验证，未做 DCMTK 端到端压缩对象联调 | 若现场使用 JPEG Lossless/JPEG-LS/JPEG2000/RLE，可能遇到厂商参数集差异 | 默认矩阵列出支持且编解码器版本锁定；宽容模式补充 JPEG Lossless P2/P4/P14；现场如使用压缩语法需专项联调 | 现场按清单实测并补充矩阵证据 |
| M7-OBS-005 | P2 | 本地故障演练未覆盖真实断电（主机掉电）与 PostgreSQL 进程被 kill 后的全部恢复组合 | 极端断电场景仅通过 Worker SIGKILL、租约过期、启动重扫与幂等测试模拟 | 已有 KillRecovery、LeaseRecovery、SpoolStartupRecovery、NoFalseSuccess、多目标部分失败等 19 条自动化演练；断电恢复依赖 PostgreSQL 持久化与启动重扫 | 预生产环境安排断电/宿主机重启演练并归档 |

### M8-T1 缺陷冻结复核（V1.0 发布准入）

| 项 | 复核结果 | 处置/依据 |
|---|---|---|
| P0 缺陷 | 0 条未解决 | 无数据丢失/虚假成功/安全越权开口；Fail-Closed 校验器、容量保护与无虚假成功回归通过 |
| P1 缺陷 | 0 条未解决 | `M7-DEF-001` 已修复并纳入回归测试（`M7StabilityIntegrationTests`）；持续负载 191/191 投递通过 |
| P2 缺陷（M7-OBS-001~005） | 5 条，按书面理由延期至 V1.1 现场/预生产跟踪 | 均为真实客户现场或长时/断电验证边界，不在本地伪造；不阻断本地合成环境 V1.0 发布候选，客户现场试用前按 M7-REQ-001~004 执行并归档；详见 [v1.1-planning-baseline.md](v1.1-planning-baseline.md) |
| P3 体验/文档 | 0 条未解决 | 试用反馈项已在 M7-T4 处理；M8 冻结文档并补齐发布/迁移/运维/容量说明 |
| 缺陷修复回归要求 | 满足 | 每个修复项附带自动化回归测试；见 [m8-t1-contract-freeze.md](verification/m8-t1-contract-freeze.md) |

---

## 2. 已知限制与合规边界（Limitations，非缺陷）

1. **不构成 HIPAA 合规声明：** 本产品不声称任何 HIPAA 合规或认证结论；合规边界与客户责任划分见 [compliance-boundary.md](compliance-boundary.md)。
2. **单节点部署边界：** 当前版本按单 Worker 实例 + 单数据库 + 单 spool 根目录设计；同 spool 多实例启动会被锁保护拒绝（见 SpoolStartupRecovery 测试）；未提供自动主备/跨区高可用。
3. **审计日志完整性：** 应用层审计与告警可供追溯，但未提供面向第三方的不可篡改 WORM 审计存储；如客户有监管要求需在基础设施层加固并另行确认。
4. **未列入矩阵的 SOP Class / Transfer Syntax 一律拒绝：** 不会静默接受；客户如需扩展需评估、补充测试并更新矩阵后再启用。
5. **本地验证数据均为合成数据：** 仓库不包含真实 PHI；试用反馈中的客户数据仅在客户现场按数据授权流程处理，仓库和证据中只保留脱敏摘要（见 [trial-feedback.md](trial-feedback.md)）。

---

## 3. 需求与待办清单（Requirements / Backlog）

| ID | 类型 | 来源 | 描述 | 优先级 | 目标 |
|---|---|---|---|---|---|
| M7-REQ-001 | 现场验证 | M7-T1/T4 | 客户现场至少 1 种设备 + 1 种 PACS 完成矩阵 §6 清单实测并签署确认 | V1.0 试用准出 | 试用现场 |
| M7-REQ-002 | 验证任务 | M7-T2 | 在预生产/试用环境执行 24h 长稳（可选 72h）并归档趋势证据 | V1.0 上线前 | 预生产环境 |
| M7-REQ-003 | 现场验证 | M7-T3 | 按 [deployment.md](deployment.md) 在目标客户主机执行一次干净部署/备份/恢复演练并记录 | V1.0 试用准出 | 试用现场 |
| M7-REQ-004 | 现场验证 | M7-T4 | 客户/机构签署脱敏证据摘要、数据使用审批与合规边界确认 | V1.0 试用准出 | 试用现场 |
| M7-REQ-005 | 兼容性扩展 | M7-T1 | 如现场出现矩阵外 SOP Class/Transfer Syntax，评估后补充测试、矩阵条目与允许列表 | 按现场需求 | V1.1 及以后 |
| M7-REQ-006 | 运维增强 | M7-T2/OBS-005 | 断电/宿主机重启自动化演练脚本与恢复时长基线记录 | P2 | V1.1 及以后 |
| M7-REQ-007 | 部署体验 | M7-T3 | Windows 原生主机的一次验证记录（如客户不使用 Docker/WSL2） | P2 | 按客户环境 |
| M7-REQ-008 | 试用反馈 | 合成演练 | 现场反馈界面/文档改进项统一进入 [trial-feedback.md](trial-feedback.md) §4 需求池，V1.0 阻塞项与后续项分列 | P3 | 持续 |

---

## 4. 缺陷分类与处理流程（试用期约定）

- **P0：** 立即停止试用相关操作、保留现场证据（日志、数据库、spool、审计），24 小时内给出根因与修复/回退方案；不得通过“关闭校验/放宽拒绝”绕过。
- **P1：** 记录复现步骤与影响范围，修复后必须增加自动化回归测试并重新执行 M7 相关脚本。
- **P2/P3：** 进入需求/改进清单，明确 V1.0 是否阻塞；不阻塞项在试用反馈报告中向客户说明。
- 所有缺陷与需求项状态在每次试用结束后更新本文件与 [trial-feedback.md](trial-feedback.md)。
