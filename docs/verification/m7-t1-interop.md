# M7-T1：跨实现互操作与兼容性矩阵验证记录

- **日期：** 2026-12-25
- **任务：** M7-T1 互操作与兼容性矩阵（DCMTK 3.6.6 + 独立 fo-dicom 对端 + Gateway 双向；拒绝场景；现场检查清单）
- **验证环境：** Linux（Ubuntu 24.04.5 LTS）、.NET SDK 10.0.16、DCMTK 3.6.6、Docker 29.10.2、PostgreSQL 16（Testcontainers `postgres:16-alpine`）、fo-dicom 5.2.6、fo-dicom.Codecs 6.1.3
- **兼容矩阵：** [docs/compatibility-matrix.md](../compatibility-matrix.md)

---

## 1. 实现内容

- **独立对端工具：** `tools/ImagingFlow.Gateway.InteropPeer`（控制台程序，仅引用 fo-dicom 5.2.6，不引用任何 Gateway 程序集）：
  - `generate`：自实现合成数据集/文件生成（Explicit VR LE/Implicit VR LE/Explicit VR BE/Deflated Explicit VR LE；可生成不受支持 SOP Class）。
  - `echo`：C-ECHO SCU，输出响应状态 JSON。
  - `store`：C-STORE SCU；`--force-transfer-syntax` 仅提议指定语法，用于拒绝场景。
  - `scp`：C-STORE SCP + C-ECHO SCP，落盘接收对象，支持就绪文件、最大接收数与超时退出。
- **集成测试：** `tests/IntegrationTests/EndToEnd/M7InteropCompatibilityTests.cs`
  - `IndependentPeerScu_ToGatewayWorker_ToDcmtkStorescp_DeliversObject`：独立对端 C-ECHO/C-STORE → 真实 WorkerHost（PostgreSQL + 落盘 + 路由）→ DCMTK `storescp`，校验源/目标数据集一致与 Transfer Syntax 一致。
  - `DcmtkStorescu_ToGatewayWorker_ToIndependentPeerScp_DeliversObject`：DCMTK `storescu` → WorkerHost → 独立对端 SCP，校验 Delivered 任务与落盘文件数据集一致。
  - `IndependentPeerScu_UnsupportedCases_AreRejectedWithoutPersistence`：独立对端强制提议 Deflated Explicit VR LE 与发送不受支持 SOP Class，均被 Gateway 拒绝且 `dicom_object` 为 0。
- **验证脚本：** `scripts/test/m7-interop.sh`（Release 构建、运行互操作/协议验收测试、汇总 TRX 与 JSON 证据）。

---

## 2. 执行命令与结果

```bash
bash scripts/test/m7-interop.sh
```

- Release 构建：0 警告 / 0 错误（含 InteropPeer 项目）。
- 集成测试：**19/19 通过**（`M7InteropCompatibilityTests` 3 + `DicomProtocolAcceptanceTests` 5 + `DicomCompatibilityAndBidirectionalTests` 5 + `CStoreProtocolIntegrationTests` 6）。
- 脚本返回码：0。

**覆盖测试类：**

| 测试类 | 用例数 | 验证内容 |
|---|---|---|
| `M7InteropCompatibilityTests` | 3 | 独立 fo-dicom 对端 SCU/SCP 双向互操作；Deflated 与不受支持 SOP 拒绝且零落库 |
| `DicomProtocolAcceptanceTests` | 5 | DICOM-001..005：C-ECHO、合法对象入库、不支持 SOP/TS 拒绝、多对象独立结果、并发限制保护 |
| `DicomCompatibilityAndBidirectionalTests` | 5 | COMPAT-001 默认拒绝 Deflated、白名单宽容接受并审计、非白名单拒绝无审计、fo-dicom SCU 接收、Gateway SCU 投递 DCMTK |
| `CStoreProtocolIntegrationTests` | 6 | C-STORE 支持/拒绝矩阵、SCU 发送侧不把失败当成功 |

---

## 3. 证据文件

| 文件 | 内容 |
|---|---|
| `artifacts/verification/m7-t1-interop-results.json` | 脚本汇总：19/19、DCMTK 版本、独立对端 DLL、证据文件齐全标记 |
| `artifacts/verification/m7-t1-peer-scu-dcmtk-scp.json` | 独立对端 SCU → Gateway → DCMTK SCP：C-ECHO 成功、入库成功、数据集一致、Delivered 任务 ID |
| `artifacts/verification/m7-t1-dcmtk-scu-peer-scp.json` | DCMTK SCU → Gateway → 独立对端 SCP：数据集一致、Delivered 任务 ID |
| `artifacts/verification/m7-t1-peer-rejections.json` | 独立对端 Deflated 与不受支持 SOP 拒绝、`persistedObjects=0` |
| `artifacts/verification/m7-interop-integration.trx` | 本次 19 条测试用例执行明细 |

---

## 4. 兼容矩阵结论

- 已用 **DCMTK 3.6.6 与独立 fo-dicom 对端两种独立实现** 验证 C-ECHO、C-STORE 双向、多对象、SOP/TS 拒绝、宽容解析白名单与审计、容量/并发保护拒绝语义。
- 兼容矩阵矩阵文档已发布：[docs/compatibility-matrix.md](../compatibility-matrix.md)。
- **待现场确认项（未伪造）：** 客户实际使用的 PACS/设备型号、固件、SOP Class 与 Transfer Syntax 列表、TLS 配置，需在客户现场按矩阵 §6 检查清单实测回填；该项记录于 [known-issues.md](../known-issues.md) 的待现场验证清单，不属于本地自动化可完成范围。
- 结论：本地互操作验证与矩阵文档交付满足 M7-T1；客户现场 PACS/设备实测按现场检查清单在试用阶段完成并归档。
