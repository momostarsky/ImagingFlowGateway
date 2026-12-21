# M1-T3 C-STORE SCP/SCU 协议层验证报告

**日期：** 2026-12-20  
**任务：** M1-T3 实现 C-STORE SCP/SCU 协议层  
**验证环境：** Linux（Ubuntu 24.04.5 LTS）、.NET SDK 10.0.405、DCMTK 3.6.6、PostgreSQL 16（Testcontainers `postgres:16-alpine`）、fo-dicom 5.2.6、fo-dicom.Codecs 6.1.3（Efferent Health）

---

## 1. 验证目标

1. Gateway 作为 C-STORE SCP：DCMTK `storescu` 发送受支持对象成功入库；不支持的 SOP Class 与 Transfer Syntax 被明确拒绝，不返回成功状态、不产生成功记录。
2. Gateway 作为 C-STORE SCU：对不支持 SOP Class / Transfer Syntax 的对象在发送前返回明确失败，不创建客户端、不发送。
3. DICOM 错误码映射：接收侧与发送侧状态码映射、可重试判定、错误码格式化、Error Comment 截断均有单元测试覆盖。
4. SOP Class / Transfer Syntax 校验：支持矩阵、文件/数据集校验、缺失或非法 UID 分支均有单元测试覆盖。

---

## 2. 自动化测试

### 2.1 单元测试

**测试类：** `tests/UnitTests/Dicom/DicomStatusMapperTests.cs`、`DicomSopClassSupportTests.cs`、`DicomObjectValidatorTests.cs`、`DicomTransferSyntaxSupportTests.cs`、`GatewayCStoreScpTests.cs`、`DicomStoreScuTests.cs`、`DicomEchoScuTests.cs`、`DicomMetadataExtractorTests.cs`

| 覆盖点 | 测试示例 |
|---|---|
| 状态码映射 | `MapFailureKind_*`（Capacity/Storage→`A700`、Validation→`C000`、其他→`0110`）、`IsSuccessStatus_*`、`IsRetryableStatus_*`（`A700`/`0110`/`0213` 可重试）、`FormatCStoreErrorCode_*`、`FormatCEchoErrorCode_*`、`ResolveErrorMessage_*`、`TruncateErrorComment_*` |
| SOP Class 支持矩阵 | `SupportedStorageSopClasses_*`、`IsVerification_*`、`IsSupportedStorageSopClass_*`、`IsSupportedForAssociation_*` |
| 对象校验 | `ValidateFile_ReturnsSuccess_*`、`ValidateFile_ReturnsObjectFileMissing_*`、`ValidateFile_ReturnsInvalidDicomFile_*`、`ValidateFile_ReturnsUnsupportedSopClass_*`（含缺失 SOP Class、非法 UID）、`ValidateFile_ReturnsUnsupportedTransferSyntax_*`（含 Deflated、缺失 Transfer Syntax） |
| Transfer Syntax 支持 | `IsSupportedTransferSyntax_*`（6 种支持语法为 true，Deflated/未知/空为 false） |
| SCP 请求处理分支 | `OnCStoreRequestAsync_ReturnsSopClassNotSupported_WhenSopClassNotInMatrix`、`OnCStoreRequestAsync_ReturnsCannotUnderstand_WhenTransferSyntaxNotInMatrix`、`MapObjectValidationStatus_MapsErrorCodeToDicomStatus`、`OnReceiveAssociationRequestAsync_RejectsUnsupportedTransferSyntaxContext`、`OnReceiveAssociationRequestAsync_AcceptsSupportedContext_AndRejectsUnsupportedOne` |
| SCU 请求处理分支 | `SendAsync_ReturnsUnsupportedSopClass_WithoutCreatingClient`、`SendAsync_ReturnsUnsupportedTransferSyntax_WithoutCreatingClient`、`SendAsync_ReturnsInvalidDicomFile_WhenFileIsNotDicom`、`SendAsync_ReturnsNonRetryableFailure_WhenScpRespondsWithFailureStatus`、`SendAsync_ReturnsRetryableFailure_WhenScpRespondsWithRetryableStatus` |
| 元数据提取 | `Extract_UsesDatasetTransferSyntax_WhenFileMetaInfoIsNull`、`Extract_UsesDatasetTransferSyntax_WhenFileMetaHasNoTransferSyntax`、`ResolveTransferSyntaxUid_*` |

**执行命令：**

```bash
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release --nologo
```

**结果：** 695/695 通过。

### 2.2 集成测试

**测试类：** `tests/IntegrationTests/EndToEnd/CStoreProtocolIntegrationTests.cs`（5 个）

| 测试方法 | 场景 | 断言 |
|---|---|---|
| `Storescu_UnsupportedSopClass_IsRejectedWithoutSuccess` | DCMTK `storescu` 发送不支持的 SOP Class（Patient Root Query/Retrieve FIND） | `storescu` 退出码非 0；Gateway 无成功入库记录 |
| `Storescu_UnsupportedTransferSyntax_IsRejectedWithoutSuccess` | DCMTK `storescu -xf <cfg> DeflatedProfile` 仅提议 Deflated Explicit VR LE | `storescu` 退出码非 0（无可用 Presentation Context）；Gateway 无成功入库记录 |
| `Storescu_SupportedFile_IsAcceptedAndIngested` | DCMTK `storescu` 发送受支持 Secondary Capture 文件 | `storescu` 退出码 0；Gateway 成功入库 |
| `DicomStoreScu_UnsupportedSopClass_ReturnsFailureWithoutSending` | Gateway C-STORE SCU 发送不支持 SOP Class 文件 | 返回失败（`UNSUPPORTED_SOP_CLASS`），不创建客户端、不发送 |
| `DicomStoreScu_UnsupportedTransferSyntax_ReturnsFailureWithoutSending` | Gateway C-STORE SCU 发送 Deflated Transfer Syntax 文件 | 返回失败（`UNSUPPORTED_TRANSFER_SYNTAX`），不创建客户端、不发送 |

**执行命令：**

```bash
sg docker -c 'dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj --configuration Release --nologo'
```

**结果：** 19/19 通过（含 M0-T6、M1-T1、M1-T2 既有集成测试）。

---

## 3. 端到端验证结果

**报告文件：** `artifacts/verification/m1-t3-cstore.json`

### 3.1 Gateway 作为 C-STORE SCP

- 受支持对象（Secondary Capture，Explicit VR LE）：DCMTK `storescu` 退出码 0，对象成功入库。
- 不支持 SOP Class（Patient Root Query/Retrieve FIND）：`storescu` 退出码 255，输出 `No presentation context`；Gateway 不返回成功状态、不产生成功记录。
- 仅提议 Deflated Explicit VR LE：`storescu` 退出码 1，输出 `No Acceptable Presentation Contexts`；Gateway 不返回成功状态、不产生成功记录。

### 3.2 Gateway 作为 C-STORE SCU

- 不支持 SOP Class：返回 `UNSUPPORTED_SOP_CLASS`，不创建客户端、不发送。
- 不支持 Transfer Syntax（Deflated Explicit VR LE）：返回 `UNSUPPORTED_TRANSFER_SYNTAX`，不创建客户端、不发送。

### 3.3 状态码映射

- 接收侧：`UNSUPPORTED_SOP_CLASS` → `0x0122`（SOP Class Not Supported）；`UNSUPPORTED_TRANSFER_SYNTAX` → `0xC000`（Cannot Understand）；`INVALID_DICOM_FILE`/其他 → `0x0110`（Processing Failure）；容量/存储 → `0xA700`（Out of Resources）；校验 → `0xC000`。
- 发送侧：`0x0000`/Warning 视为成功；`0xA700`/`0x0110`/`0x0213` 可重试；其他 Failure 不可重试；错误码格式 `C_STORE_{StatusCode:X4}` / `C_ECHO_{StatusCode:X4}`；Error Comment 截断至 64 字符。

---

## 4. 单元测试覆盖

覆盖率门禁（排除 `Persistence/Migrations/`、`Persistence/Entities/`、`/obj/`）：

- 总体：行 2412/2470（97.7%）、分支 877/934（93.9%）— PASS
- `ImagingFlow.Gateway.Dicom`：行 594/594（100.0%）、分支 242/242（100.0%）— PASS
- `ImagingFlow.Gateway.Core`：行 287/292（98.3%）、分支 171/174（98.3%）— PASS
- `ImagingFlow.Gateway.Api`：行 120/120（100.0%）、分支 42/44（95.5%）— PASS
- `ImagingFlow.Gateway.Nodes`：行 83/83（100.0%）、分支 45/46（97.8%）— PASS
- `ImagingFlow.Gateway.Persistence`：行 538/558（96.4%）、分支 66/70（94.3%）— PASS

---

## 5. 结论

M1-T3 验收项全部满足：

- DCMTK `storescu` 验证 Gateway 作为 C-STORE SCP 可接收受支持对象；不支持的 SOP Class 与 Transfer Syntax 被明确拒绝，无虚假成功。
- Gateway 作为 C-STORE SCU 对不支持 SOP Class / Transfer Syntax 返回明确失败且不发送。
- DICOM 错误码映射、SOP Class / Transfer Syntax 校验、请求处理分支单元测试通过。
- `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 695/695；集成测试 19/19；`verify-hosts.sh` 通过。
