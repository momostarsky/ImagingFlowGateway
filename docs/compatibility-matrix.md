# ImagingFlow Gateway 互操作与兼容性矩阵

- **版本：** M7（2026-12-25）
- **适用范围：** ImagingFlow Gateway 的 C-ECHO SCP/SCU、C-STORE SCP/SCU，以及老旧设备宽容解析模式和节点级 TLS 出站/入站。
- **关联文档：** [DICOM SOP Class / Transfer Syntax 支持矩阵](dicom-support-matrix.md)、[DICOM 兼容性验证记录](verification/m7-t1-interop.md)、[M7-T1 兼容矩阵验证记录](verification/m7-t1-interop.md)、[合规边界说明](compliance-boundary.md)。

> 说明：本矩阵记录**实际验证过的实现身份、配置和行为**。未在本仓库本地环境执行的客户现场 PACS/设备项目不预填“通过”，必须在现场试用时按第 6 节检查清单逐项实测并留痕。

---

## 1. 参与验证的实现

| 实现角色 | 实现名称与版本 | 来源/说明 | 验证覆盖 |
|---|---|---|---|
| Gateway 被测系统 | ImagingFlow Gateway 0.7（.NET 10、fo-dicom 5.2.6、fo-dicom.Codecs 6.1.3） | 本仓库 `src/` | 全部场景 |
| 独立实现 A | DCMTK 3.6.6（`echoscu`、`storescu`、`storescp`、`storescp +tls`） | 第三方 DICOM 工具包 | C-ECHO、C-STORE 双向、拒绝场景、TLS（M4B 回归） |
| 独立实现 B | ImagingFlow.Gateway.InteropPeer 1.0（独立控制台程序，fo-dicom 5.2.6） | `tools/ImagingFlow.Gateway.InteropPeer/`，**不引用 Gateway 任何程序集**，自带独立 DICOM 数据集生成、SCU 与 SCP | C-ECHO、C-STORE 成功/拒绝、作为 Gateway 投递目标 SCP |
| 客户现场 PACS / 设备 | 待现场登记（厂商、型号、固件、DICOM 符合性声明） | 现场试用环境 | 按第 6 节检查清单现场实测并填写，不在本地环境伪造结果 |

**独立对端覆盖的子命令：**

- `generate`：生成确定性合成 DICOM 文件（支持 Explicit VR LE、Deflated Explicit VR LE、Explicit VR BE、Implicit VR LE 和不受支持 SOP Class）。
- `echo`：C-ECHO SCU，返回响应状态与 JSON 摘要。
- `store`：C-STORE SCU，支持 `--force-transfer-syntax` 限定仅提议指定 Transfer Syntax，用于验证拒绝行为。
- `scp`：C-STORE SCP（并支持 C-ECHO），落盘接收对象，支持就绪文件和接收数量上限，作为 Gateway 的独立投递目标。

---

## 2. 场景兼容矩阵

| 场景 | 对端实现 | Gateway 配置 | 实测结果 | 证据 |
|---|---|---|---|---|
| C-ECHO：对端 `echoscu` → Gateway SCP | DCMTK 3.6.6 | 默认严格模式 | 返回 Success，不产生入库 | `DicomProtocolAcceptanceTests.Dicom001_CEchoSender_ReceivesSuccessStatus` |
| C-ECHO：独立对端 `echo` → Gateway Worker SCP | InteropPeer 1.0 | 默认严格模式 | `success=true`，不产生入库 | `M7InteropCompatibilityTests.IndependentPeerScu_ToGatewayWorker_ToDcmtkStorescp_DeliversObject`；`artifacts/verification/m7-t1-peer-scu-dcmtk-scp.json` |
| C-STORE 接收：DCMTK `storescu` → Gateway SCP | DCMTK 3.6.6 | 默认严格模式，Explicit VR LE | 响应 Success，对象入库并投递 | `DicomProtocolAcceptanceTests.Dicom002_ValidObject_IsStoredAndIngested`、`EndToEndCStoreLoopTests` |
| C-STORE 接收：独立对端 `store`（Explicit VR LE）→ Gateway Worker | InteropPeer 1.0 | 默认严格模式 | 响应 Success，持久化、路由并投递到 DCMTK `storescp`；源/落盘/目标数据集一致 | `M7InteropCompatibilityTests.IndependentPeerScu_ToGatewayWorker_ToDcmtkStorescp_DeliversObject`；`artifacts/verification/m7-t1-peer-scu-dcmtk-scp.json` |
| C-STORE 投递：Gateway SCU → DCMTK `storescp` | DCMTK 3.6.6 | 节点默认明文 | 任务 Delivered，目标落盘且 UID 一致 | `DicomCompatibilityAndBidirectionalTests.GatewayScu_ToDcmtkStorescp_DeliversSupportedObject` |
| C-STORE 投递：Gateway Worker → 独立对端 `scp` | InteropPeer 1.0 | 节点默认明文 | 任务 Delivered，对端落盘且源/目标数据集比对一致 | `M7InteropCompatibilityTests.DcmtkStorescu_ToGatewayWorker_ToIndependentPeerScp_DeliversObject`；`artifacts/verification/m7-t1-dcmtk-scu-peer-scp.json` |
| 多对象接收：单次关联多个对象 | DCMTK 3.6.6 | 默认严格模式 | 每个对象独立结果与记录 | `DicomProtocolAcceptanceTests.Dicom005_MultipleObjects_EachHasIndependentResultAndRecord` |
| 拒绝：不受支持 SOP Class（如 Patient Root QR FIND） | DCMTK 3.6.6 / InteropPeer 1.0 | 默认严格模式 | 返回失败/拒绝，无成功状态，不落库 | `DicomProtocolAcceptanceTests.Dicom003_UnsupportedSopClass_IsRejectedWithoutSuccess`、`M7InteropCompatibilityTests.IndependentPeerScu_UnsupportedCases_AreRejectedWithoutPersistence`；`artifacts/verification/m7-t1-peer-rejections.json` |
| 拒绝：未列入矩阵的 Deflated Explicit VR LE（默认关闭宽容模式） | DCMTK 3.6.6 / InteropPeer 1.0 | `PermissiveParsingEnabled=false` | DCMTK 仅提议 Deflated 返回失败；独立对端强制仅提议 Deflated 返回失败；不落库 | `DicomCompatibilityAndBidirectionalTests.Compat001_DefaultOff_DeflatedTransferSyntax_IsRejectedWithoutSuccess`、`CStoreProtocolIntegrationTests.Storescu_UnsupportedTransferSyntax_IsRejectedWithoutSuccess`、`M7InteropCompatibilityTests.IndependentPeerScu_UnsupportedCases_AreRejectedWithoutPersistence` |
| 宽容解析：白名单内调用方使用 Deflated Explicit VR LE | DCMTK 3.6.6 | `PermissiveParsingEnabled=true`，`AllowedCallingAeTitles=[LEGACY_SCU]` | 接收成功，写入 `PERMISSIVE_PARSING_USED` 审计（关联 + 对象） | `DicomCompatibilityAndBidirectionalTests.Compat001_PermissiveMode_AllowedCaller_AcceptsDeflatedAndAudits` |
| 宽容解析：白名单外调用方 | DCMTK 3.6.6 | 同上 | 拒绝且不写审计、不落库 | `DicomCompatibilityAndBidirectionalTests.Compat001_PermissiveMode_NonAllowedCaller_IsRejectedWithoutAudit`、`Scp_EnabledForOtherCaller_RejectsPermissiveTransferSyntax` |
| 容量/存储保护拒绝 | DCMTK `storescu` | 存储保护触发/容量不足 | `0xA700` 或 `0x0110` 等失败状态，无虚假成功 | 见 [dicom-support-matrix.md](dicom-support-matrix.md) §4.1 与 M2 验证记录 |
| 投递失败与部分目标失败 | DCMTK/测试对端 | 离线/超时/永久拒绝 | 接收仍成功，任务级重试/失败状态可观察 | 见 [dicom-support-matrix.md](dicom-support-matrix.md) §4.2 与 M3 验证记录 |
| TLS 双向互操作（TLS 1.2/1.3、mTLS、证书拒绝、轮换） | DCMTK `storescu +tls` / `storescp +tls` | `Security:Tls:Enabled` 与节点 `UseTls` | 合法证书送达；错误 CA/过期拒绝且不落库；轮换后继续可用 | 见 [m4b-t1-tls.md](verification/m4b-t1-tls.md) |
| 客户现场 PACS/设备双向联调 | 客户实际 PACS/设备 | 现场配置 | 待现场按第 6 节清单实测并回填 | 现场试用记录（尚未产生） |

---

## 3. Transfer Syntax 矩阵与验证层级

| Transfer Syntax | UID | Gateway 默认策略 | 验证层级 |
|---|---|---|---|
| Explicit VR Little Endian | `1.2.840.10008.1.2.1` | 支持 | 单元测试 + DCMTK/InteropPeer 端到端双向验证 |
| Implicit VR Little Endian | `1.2.840.10008.1.2` | 支持 | 单元测试（协商/校验/生成器）+ 兼容矩阵内嵌支持；现场接入时逐台实测 |
| JPEG 2000 Lossless | `1.2.840.10008.1.2.4.90` | 支持（编解码器锁定） | 单元测试与编解码器启动校验；现场如使用需实测确认厂商参数集 |
| JPEG-LS Lossless | `1.2.840.10008.1.2.4.80` | 支持（编解码器锁定） | 单元测试与编解码器启动校验 |
| RLE Lossless | `1.2.840.10008.1.2.5` | 支持（编解码器锁定） | 单元测试与编解码器启动校验 |
| JPEG Baseline (Process 1) | `1.2.840.10008.1.2.4.50` | 支持（编解码器锁定） | 单元测试与编解码器启动校验 |
| Deflated Explicit VR LE | `1.2.840.10008.1.2.1.99` | 默认拒绝；宽容模式白名单内允许并审计 | DCMTK 与 InteropPeer 拒绝场景 + DCMTK 宽容模式接受/审计场景 |
| JPEG Lossless Process 2 & 4 | `1.2.840.10008.1.2.4.57` | 默认拒绝；宽容模式白名单内允许并审计 | 单元测试；如现场设备使用需专项联调 |
| JPEG Lossless Process 14 | `1.2.840.10008.1.2.4.70` | 默认拒绝；宽容模式白名单内允许并审计 | 单元测试；如现场设备使用需专项联调 |
| 其他未列入 UID | — | 一律拒绝，不隐式接受 | 单元测试覆盖协商拒绝与对象校验失败 |

SOP Class 支持范围（43 个存储 SOP Class + Verification `1.2.840.10008.1.1`）详见 [dicom-support-matrix.md](dicom-support-matrix.md)。未列入矩阵的 SOP Class 在协商阶段返回 `RejectAbstractSyntaxNotSupported`，或对象阶段返回 `0122 UNSUPPORTED_SOP_CLASS`。

---

## 4. 配置与拒绝语义摘要

| 配置项 | 默认值 | 行为 |
|---|---|---|
| `Dicom:Compatibility:PermissiveParsingEnabled` | `false` | 默认严格矩阵；启用后仅对白名单 Calling AE 允许补充语法 |
| `Dicom:Compatibility:AllowedCallingAeTitles` | `[]` | 启用宽容模式时必填且每项 ≤16 字符 |
| `Dicom:Compatibility:AllowedTransferSyntaxUids` | `[]` | 为空时使用默认 3 种宽容语法；显式填写时覆盖列表，且必须是合法已知 UID |
| 节点 `UseTls` | `false` | 仅该出站投递使用 TLS；入站 TLS 由 `Security:Tls:Enabled` 控制 |
| 存储保护/容量保护 | 见 M2 文档 | 触发时返回 `0xA700` / `0x0110` 或 Abort，不产生成功语义 |

---

## 5. 验证结论与证据位置

- 本地自动化互操作/协议验收：`bash scripts/test/m7-interop.sh`，19/19 通过。
- 独立对端实现：`tools/ImagingFlow.Gateway.InteropPeer`（fo-dicom 5.2.6，无 Gateway 引用）。
- 证据文件：
  - `artifacts/verification/m7-t1-interop-results.json`
  - `artifacts/verification/m7-t1-peer-scu-dcmtk-scp.json`
  - `artifacts/verification/m7-t1-dcmtk-scu-peer-scp.json`
  - `artifacts/verification/m7-t1-peer-rejections.json`
- 详细记录：[verification/m7-t1-interop.md](verification/m7-t1-interop.md)。

---

## 6. 客户现场接入检查清单（试用现场填写）

| # | 检查项 | 记录字段 | 结果 |
|---|---|---|---|
| 1 | 厂商 / 产品 / 型号 / 固件版本 | 文本 | 待填写 |
| 2 | 设备角色（SCU 发送 / PACS 接收 / 双向） | 枚举 | 待填写 |
| 3 | Calling AE Title 与来源 IP 白名单 | 文本 | 待填写 |
| 4 | Gateway 目标 AE Title / IP / 端口（以及是否 TLS/mTLS） | 文本 | 待填写 |
| 5 | 设备实际发送的 SOP Class 列表 | UID 列表 | 待填写 |
| 6 | 设备实际提议的 Transfer Syntax 列表 | UID 列表 | 待填写 |
| 7 | C-ECHO 验证（`echoscu` 或设备端验证） | 通过/失败 + 截图/日志 | 待填写 |
| 8 | C-STORE 接收验证：对象入库、审计、投递任务状态 | 对象 UID / 任务 ID | 待填写 |
| 9 | 投递到客户 PACS 验证：目标落盘/可查询、UID 一致 | 目标验证方式 | 待填写 |
| 10 | 拒绝场景验证（不支持 SOP/TS 的行为与错误码） | 错误码/日志 | 待填写 |
| 11 | 如启用宽容解析：Calling AE、语法、`PERMISSIVE_PARSING_USED` 审计 | 审计 ID | 待填写 |
| 12 | 如启用 TLS/mTLS：证书来源、有效期、轮换与拒绝结果 | 证书指纹/日志 | 待填写 |
| 13 | 现场联系人 / 日期 / 双方确认记录 | 文本 | 待填写 |

**现场接入原则：**

- 先 C-ECHO，再 C-STORE 单对象，再批量/多对象，再验证投递到 PACS；每一步保留对端日志与 Gateway 审计记录。
- 任何“发送端显示成功但 Gateway 无入库/无任务”的现象按缺陷处理，不得以“可能成功了”放行。
- 未列入矩阵的 SOP Class 或 Transfer Syntax 需在启用前补充测试并更新本矩阵和 [dicom-support-matrix.md](dicom-support-matrix.md)，不得静默认启用宽容模式。
