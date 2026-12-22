# ImagingFlow Gateway DICOM SOP Class 与 Transfer Syntax 支持矩阵

**版本：** M1（2026-12-20）  
**适用范围：** ImagingFlow Gateway C-STORE SCP、C-ECHO SCP、C-STORE SCU 与 C-ECHO SCU。  
**英文版本：** [dicom-support-matrix.en.md](dicom-support-matrix.en.md)  
**错误码与日志字段：** [logging-and-error-codes.md](logging-and-error-codes.md)

---

## 1. 支持原则

- **严格矩阵（默认）**：仅接受下表列出的 SOP Class 与标准 Transfer Syntax；其余在 Association 协商阶段或对象校验阶段明确拒绝，不产生虚假成功。
- **老旧设备兼容模式（宽容解析）**：默认关闭（`Dicom:Compatibility:PermissiveParsingEnabled = false`）；仅在显式启用且 Calling AE Title 位于 `AllowedCallingAeTitles` 白名单时生效，按节点/来源限定，并在 `audit_event` 表写入 `PERMISSIVE_PARSING_USED` 审计事件。审计失败时 fail-closed（拒绝连接或返回 `C000`）。
- Verification（C-ECHO）仅在 Explicit VR Little Endian 与 Implicit VR Little Endian 上下文协商，始终不受宽容模式影响。
- 未列入本矩阵的 SOP Class 返回 Presentation Context `RejectAbstractSyntaxNotSupported` 或 C-STORE `0122`（`UNSUPPORTED_SOP_CLASS`）；不支持的 Transfer Syntax 返回 `RejectTransferSyntaxesNotSupported` 或 C-STORE `C000`（`UNSUPPORTED_TRANSFER_SYNTAX`）。

---

## 2. SOP Class 支持矩阵（43 个存储 SOP Class + Verification）

| 序号 | SOP Class 名称 | SOP Class UID |
|---|---|---|
| 1 | Computed Radiography Image Storage | `1.2.840.10008.5.1.4.1.1.1` |
| 2 | Digital X-Ray Image Storage - For Presentation | `1.2.840.10008.5.1.4.1.1.1.1` |
| 3 | Digital X-Ray Image Storage - For Processing | `1.2.840.10008.5.1.4.1.1.1.1.1` |
| 4 | Digital Mammography X-Ray Image Storage - For Presentation | `1.2.840.10008.5.1.4.1.1.1.2` |
| 5 | Digital Mammography X-Ray Image Storage - For Processing | `1.2.840.10008.5.1.4.1.1.1.2.1` |
| 6 | CT Image Storage | `1.2.840.10008.5.1.4.1.1.2` |
| 7 | Enhanced CT Image Storage | `1.2.840.10008.5.1.4.1.1.2.1` |
| 8 | MR Image Storage | `1.2.840.10008.5.1.4.1.1.4` |
| 9 | Enhanced MR Image Storage | `1.2.840.10008.5.1.4.1.1.4.1` |
| 10 | Ultrasound Image Storage | `1.2.840.10008.5.1.4.1.1.6.1` |
| 11 | Enhanced US Volume Storage | `1.2.840.10008.5.1.4.1.1.6.2` |
| 12 | Secondary Capture Image Storage | `1.2.840.10008.5.1.4.1.1.7` |
| 13 | Multi-frame Grayscale Byte Secondary Capture Image Storage | `1.2.840.10008.5.1.4.1.1.7.2` |
| 14 | Multi-frame Grayscale Word Secondary Capture Image Storage | `1.2.840.10008.5.1.4.1.1.7.3` |
| 15 | Multi-frame True Color Secondary Capture Image Storage | `1.2.840.10008.5.1.4.1.1.7.4` |
| 16 | X-Ray Angiographic Image Storage | `1.2.840.10008.5.1.4.1.1.12.1` |
| 17 | Enhanced XA Image Storage | `1.2.840.10008.5.1.4.1.1.12.1.1` |
| 18 | X-Ray Radiofluoroscopic Image Storage | `1.2.840.10008.5.1.4.1.1.12.2` |
| 19 | Nuclear Medicine Image Storage | `1.2.840.10008.5.1.4.1.1.20` |
| 20 | Positron Emission Tomography Image Storage | `1.2.840.10008.5.1.4.1.1.128` |
| 21 | RT Dose Storage | `1.2.840.10008.5.1.4.1.1.481.2` |
| 22 | RT Structure Set Storage | `1.2.840.10008.5.1.4.1.1.481.3` |
| 23 | RT Plan Storage | `1.2.840.10008.5.1.4.1.1.481.5` |
| 24 | Grayscale Softcopy Presentation State Storage | `1.2.840.10008.5.1.4.1.1.11.1` |
| 25 | Segmentation Storage | `1.2.840.10008.5.1.4.1.1.66.4` |
| 26 | Basic Text SR Storage | `1.2.840.10008.5.1.4.1.1.88.11` |
| 27 | Enhanced SR Storage | `1.2.840.10008.5.1.4.1.1.88.22` |
| 28 | Comprehensive SR Storage | `1.2.840.10008.5.1.4.1.1.88.33` |
| 29 | Key Object Selection Document Storage | `1.2.840.10008.5.1.4.1.1.88.59` |
| 30 | Encapsulated PDF Storage | `1.2.840.10008.5.1.4.1.1.104.1` |
| 31 | VL Photographic Image Storage | `1.2.840.10008.5.1.4.1.1.77.1.4` |
| 32 | VL Whole Slide Microscopy Image Storage | `1.2.840.10008.5.1.4.1.1.77.1.6` |
| 33 | Video Endoscopic Image Storage | `1.2.840.10008.5.1.4.1.1.77.1.1.1` |
| 34 | Ophthalmic Photography 8 Bit Image Storage | `1.2.840.10008.5.1.4.1.1.77.1.5.1` |
| 35 | Ophthalmic Tomography Image Storage | `1.2.840.10008.5.1.4.1.1.77.1.5.4` |
| 36 | Breast Tomosynthesis Image Storage | `1.2.840.10008.5.1.4.1.1.13.1.3` |
| 37 | Parametric Map Storage | `1.2.840.10008.5.1.4.1.1.30` |
| 38 | Spatial Registration Storage | `1.2.840.10008.5.1.4.1.1.66.1` |
| 39 | Deformable Spatial Registration Storage | `1.2.840.10008.5.1.4.1.1.66.3` |
| 40 | Raw Data Storage | `1.2.840.10008.5.1.4.1.1.66` |
| 41 | General ECG Waveform Storage | `1.2.840.10008.5.1.4.1.1.9.1.2` |
| 42 | 12-lead ECG Waveform Storage | `1.2.840.10008.5.1.4.1.1.9.1.1` |
| 43 | Hemodynamic Waveform Storage | `1.2.840.10008.5.1.4.1.1.9.2.1` |

**Verification SOP Class：** `1.2.840.10008.1.1`（C-ECHO，仅接受 Explicit VR LE / Implicit VR LE）。

---

## 3. Transfer Syntax 支持矩阵

### 3.1 默认严格支持（6 种）

| Transfer Syntax | UID | 用途 |
|---|---|---|
| Explicit VR Little Endian | `1.2.840.10008.1.2.1` | 默认交换与存储 |
| Implicit VR Little Endian | `1.2.840.10008.1.2` | 兼容老旧设备 |
| JPEG 2000 Lossless | `1.2.840.10008.1.2.4.90` | 无损编码传输 |
| JPEG-LS Lossless | `1.2.840.10008.1.2.4.80` | 无损编码传输 |
| RLE Lossless | `1.2.840.10008.1.2.5` | 无损编码传输 |
| JPEG Baseline (Process 1) | `1.2.840.10008.1.2.4.50` | 有损/旧设备兼容 |

上述编码器由 `fo-dicom.Codecs`（Efferent Health）锁定版本提供，启动时校验编解码器可用性。

### 3.2 宽容解析支持（默认关闭，按 Calling AE Title 白名单生效）

| Transfer Syntax | UID | 说明 |
|---|---|---|
| Deflated Explicit VR Little Endian | `1.2.840.10008.1.2.1.99` | 老旧设备压缩语法 |
| JPEG Lossless, Non-Hierarchical (Process 2 & 4) | `1.2.840.10008.1.2.4.57` | 老旧设备无损 JPEG |
| JPEG Lossless, Non-Hierarchical (Process 14) | `1.2.840.10008.1.2.4.70` | 老旧设备无损 JPEG |

- 可通过 `Dicom:Compatibility:AllowedTransferSyntaxUids` 显式覆盖默认宽容语法列表（仅允许已知 UID）。
- 宽容模式仅对白名单中的 Calling AE Title 生效；关联协商与对象校验均执行相同策略。
- 每次使用宽容模式均写入审计：关联阶段资源 `association:{CallingAe}`，对象阶段资源 `dicom_object:{SopInstanceUid}`，动作为 `PERMISSIVE_PARSING_USED`，结果 `Success`。
- 审计写入失败或未配置审计写入器时 fail-closed：关联阶段拒绝连接，对象阶段返回 `C000` 并清理临时文件。

### 3.3 其他语法

未列出的 Transfer Syntax 一律拒绝（`UNSUPPORTED_TRANSFER_SYNTAX` / `RejectTransferSyntaxesNotSupported`），不会被隐式接受。

---

## 4. 配置

```json
{
  "Dicom": {
    "Compatibility": {
      "PermissiveParsingEnabled": false,
      "AllowedCallingAeTitles": [],
      "AllowedTransferSyntaxUids": []
    }
  }
}
```

对应环境变量：`Dicom__Compatibility__PermissiveParsingEnabled`、`Dicom__Compatibility__AllowedCallingAeTitles__0`、`Dicom__Compatibility__AllowedTransferSyntaxUids__0`。

配置校验规则：宽容模式启用时必须提供至少一个 Calling AE Title；AE Title 不超过 16 个字符；Transfer Syntax UID 必须是合法且已知的 UID。

### 4.1 容量与存储保护拒绝（M2）

| 场景 | Gateway 响应 | 错误码 | 发送端实测行为 |
|---|---|---|---|
| 卷状态 Critical/Recovery/Offline 或探针不可用 | C-STORE `0xA700` Out of Resources | `STORAGE_PROTECTION_CRITICAL` | DCMTK `storescu` 退出码非 0，输出 `Refused: OutOfResources`（对应状态码 `0xA700`），无成功状态 |
| 初始预留不足 | C-STORE `0xA700` | `CAPACITY_RESERVATION_FAILED` | `storescu` 退出码非 0 |
| 写入中途增量预留不足/击穿应急预留 | C-STORE `0xA700`（关联内正常返回） | `CAPACITY_EXHAUSTED` | `storescu` 退出码非 0，临时文件清理、预留归零 |
| 接收流容量保护命中 | Association Abort（无 C-STORE 成功响应） | `RECEIVE_GUARD_ABORTED` | `storescu` 报连接中止/失败，无成功语义 |
| 超过 `Dicom:MaxObjectSizeBytes` | C-STORE `0xA700` | `MAX_OBJECT_SIZE_EXCEEDED` | `storescu` 退出码非 0 |
| 落盘/数据库失败 | C-STORE `0x0110` Processing Failure | `SPOOL_WRITE_FAILED` / `PERSISTENCE_FAILED` | `storescu` 退出码非 0，对象隔离、预留释放 |

fo-dicom SCU 发送侧：`0xA700`/`0x0110` 视为可重试失败，不返回成功；错误注释截断至 64 字符。可复现脚本见 `scripts/test/m2-capacity-rejection.sh`。

### 4.2 路由与投递失败发送侧行为（M3）

| 场景 | Gateway 接收响应 | 错误码/状态 | 发送端与可观察结果 |
|---|---|---|---|
| 无启用规则或无规则匹配 | C-STORE `0x0000` Success | `NO_ROUTE`（原因 `NO_ROUTE_RULES` / `NO_MATCHING_RULE`） | `storescu` 退出成功；对象与 `storage_object` 持久化、`routing_status=NoRoute`、不创建 `transfer_job`、不隔离文件、写 `C_STORE_RECEIVED` 审计 |
| 路由条件非法（绕过 API 的异常规则） | 同正常接收 | 规则被 RoutingEngine 跳过 | 不影响接收；无其它规则命中时按 `NO_ROUTE` |
| 目标节点离线/超时/资源类状态（`0xA7xx`、`0x0110`、`0x0213`） | C-STORE 已返回 Success | 任务级 `DELIVERY_ERROR`/`DELIVERY_TIMEOUT`/`NO_RESPONSE`/`C_STORE_*` | 接收端仍成功落库；目标任务按指数退避进入 `RetryWait`，达到 `Dicom:DeliveryMaxAttempts` 进入 `DeadLetter` |
| 目标永久拒绝（如 `0xC000`、Association 明确拒绝） | C-STORE 已返回 Success | `C_STORE_C000`、`ASSOCIATION_REJECTED` 等 `Permanent` | 目标任务直接 `Failed`，不重试；对象保留 |
| 投递结果未知（Association Abort、响应丢失） | C-STORE 已返回 Success | `ASSOCIATION_ABORTED`、`DELIVERY_UNKNOWN` | 记录 `Unknown` 尝试并按至少一次语义转 `RetryWait`；达到 `Dicom:DeliveryMaxAttempts` 转 `Failed` |
| 多目标投递部分失败（目标 A 在线、目标 B 离线） | C-STORE 已返回 Success | A 任务 `Delivered`；B 任务重试至 `DeadLetter`（或 `Failed`） | 每个目标独立 `transfer_job`/尝试/审计，互不阻塞；对象可经对象查询与任务查询观察各目标结果 |

投递失败不影响已成功的 C-STORE 接收语义，也不删除 spool 文件；人工重试/取消/暂停/恢复按任务状态机前置条件执行，详见 [logging-and-error-codes.md](./logging-and-error-codes.md) 与 [routing-operations.md](./routing-operations.md)。

---

## 5. 验证证据

- **单元测试**：`tests/UnitTests/Dicom/DicomCompatibilityTests.cs`（策略默认关闭/白名单/Calling AE 限定/显式语法覆盖、Association 协商、对象校验、SCP 默认拒绝、白名单调用方接受并审计、审计失败 fail-closed）、`DicomStructuredLoggingTests.cs`（关联 ID、错误码、PHI 脱敏）、`DicomOptionsTests.cs` / `GatewayHostConfigurationTests.cs` / `EnvironmentConfigurationTests.cs`（配置默认值、绑定、校验）。
- **集成测试**：`tests/IntegrationTests/EndToEnd/DicomCompatibilityAndBidirectionalTests.cs`（COMPAT-001：默认关闭拒绝 Deflated Explicit VR LE、白名单调用方接受并产生审计事件、非白名单调用方拒绝且无审计；fo-dicom SCU → Gateway SCP；Gateway SCU → DCMTK `storescp` 双向收发）。
- **DCMTK / fo-dicom 双向**：DCMTK `storescu` / `echoscu` → Gateway SCP，Gateway API/SCU → DCMTK `storescp` / `echoscp`（C-ECHO），以及上述 fo-dicom SCU → Gateway SCP 与 Gateway SCU（fo-dicom 实现）→ DCMTK `storescp`。
- **Docker 镜像**：由 `scripts/dev/verify-docker.sh` 验证构建与容器内 DICOM 通信。

详细执行记录与验证报告见 `docs/verification/` 下 M1-T5/T6 报告与 `artifacts/verification/` JSON 归档。
