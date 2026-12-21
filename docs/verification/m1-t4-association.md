# M1-T4 Association 协商、超时、并发与资源限制验证报告

**日期：** 2026-12-20  
**任务：** M1-T4 Association 协商、超时、并发与资源限制、拒绝与失败状态码映射  
**验证环境：** Linux（Ubuntu 24.04.5 LTS）、.NET SDK 10.0.405、DCMTK 3.6.6、PostgreSQL 16（Testcontainers `postgres:16-alpine`）、fo-dicom 5.2.6、fo-dicom.Codecs 6.1.3（Efferent Health）

---

## 1. 验证目标

1. Association 协商：Called AE Title 校验、Verification 与存储 SOP Class 上下文协商、不支持的 SOP Class / Transfer Syntax 明确拒绝、无可用上下文时返回 Association Reject。
2. 超时与并发限制：`Dicom:MaxClientsAllowed`、`Dicom:MaxConcurrentStores`、`Dicom:MaxObjectSizeBytes`、`Dicom:DeliveryRequestTimeoutSeconds` 生效；达到并发上限时返回 C-STORE `A700` 并清理临时文件。
3. 拒绝与失败状态码映射：协商阶段、接收阶段、发送阶段的状态码与错误码映射符合 `docs/logging-and-error-codes.md`。
4. DICOM-001~005 验收用例：合法收发、不支持 SOP Class / Transfer Syntax 明确拒绝、多对象独立结果、无虚假成功。

---

## 2. 自动化测试

### 2.1 单元测试

**新增/修改测试类：** `tests/UnitTests/Dicom/DicomAssociationNegotiatorTests.cs`、`DicomResourceLimiterTests.cs`、`DicomScpOptionsFactoryTests.cs`、`GatewayCStoreScpTests.cs`、`tests/UnitTests/Configuration/DicomOptionsTests.cs`、`GatewayHostConfigurationTests.cs`、`EnvironmentConfigurationTests.cs`

| 覆盖点 | 测试示例 |
|---|---|
| Association 协商 | `Negotiate_RejectsCalledAeMismatch`、`Negotiate_RejectsMissingCalledAe`、`Negotiate_AcceptsCalledAeCaseInsensitiveAndTrimmed`、`Negotiate_AcceptsVerificationContext`、`Negotiate_RejectsVerificationContextWithUnsupportedTransferSyntax`、`Negotiate_AcceptsSupportedStorageContext`、`Negotiate_RejectsUnsupportedSopClass`、`Negotiate_RejectsUnsupportedTransferSyntax`、`Negotiate_CountsAcceptedAndRejectedContexts`、`Negotiate_RejectsWhenNoContextsProposed`、`Negotiate_RejectsWhenNoContextAccepted`、`Negotiate_ThrowsForNullAssociation`、`Negotiate_ThrowsForBlankExpectedAeTitle` |
| 并发资源限制 | `Constructor_Throws_WhenMaxConcurrentStoresNotPositive`、`Constructor_ExposesMaxConcurrentStores`、`TryAcquireStoreSlot_ReturnsFalse_WhenLimitReached`、`ReleaseStoreSlot_RestoresAvailableSlot`、`Dispose_ThrowsObjectDisposedException_WhenUsedAfterDispose` |
| SCP 选项映射 | `CreateServerOptions_MapsMaxClientsAllowed`、`CreateServiceOptions_MapsRequestTimeoutAndMaxPduLength`、`CreateServerOptions_ThrowsForNullOptions`、`CreateServiceOptions_ThrowsForNullOptions` |
| SCP 并发与清理 | `OnCStoreRequestAsync_ReturnsOutOfResources_WhenConcurrentStoreLimitReached`、`OnCStoreRequestAsync_ReleasesStoreSlot_AfterSuccess`、`OnCStoreRequestAsync_ReleasesStoreSlot_AfterFailure`、`OnCStoreRequestAsync_DeletesTempFile_WhenObjectExceedsMaxSize`、`OnCStoreRequestAsync_DeletesTempFile_WhenValidationFails`、`OnCStoreRequestAsync_DeletesTempFile_WhenFileIsEmpty` |
| 配置校验 | `Validate_ReturnsNoErrors_ForDefaults`（含 `MaxConcurrentStores == 8`）、`Validate_ReturnsErrors_WhenNumericOptionsNonPositive`（含 `MaxConcurrentStores`）、`BindDicomOptions_*`、`EnvironmentVariables_BindDicomOptions` |

**执行命令：**

```bash
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release --nologo
```

**结果：** 726/726 通过。

### 2.2 集成测试

**测试类：** `tests/IntegrationTests/EndToEnd/DicomProtocolAcceptanceTests.cs`（6 个）

| 测试方法 | 场景 | 断言 |
|---|---|---|
| `Dicom001_CEchoSender_ReceivesSuccessStatus` | DCMTK `echoscu` 对 Gateway C-ECHO SCP | `echoscu` 退出码 0；无 C-STORE 入库 |
| `Dicom002_ValidObject_IsStoredAndIngested` | DCMTK `storescu` 发送受支持对象 | `storescu` 退出码 0；入库 1 次；临时文件存在且 SHA-256/大小与接收内容一致；SOP Instance UID 正确 |
| `Dicom003_UnsupportedSopClass_IsRejectedWithoutSuccess` | DCMTK `storescu` 发送不支持 SOP Class | `storescu` 退出码非 0；入库 0 次 |
| `Dicom004_UnsupportedTransferSyntax_IsRejectedWithoutSuccess` | DCMTK `storescu -xf` 仅提议 Deflated Explicit VR LE | `storescu` 退出码非 0；入库 0 次 |
| `Dicom005_MultipleObjects_EachHasIndependentResultAndRecord` | DCMTK `storescu` 连续发送两个对象 | `storescu` 退出码 0；入库 2 次；两个 SOP Instance UID 独立且正确 |
| `ConcurrentStoreLimit_ReturnsOutOfResources_WithoutIngestingSecondObject` | `MaxConcurrentStores = 1`，两个并发 C-STORE | 第二个 `storescu` 退出码非 0；入库仅 1 次；释放后第一个成功 |

**执行命令：**

```bash
sg docker -c 'dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj --configuration Release --nologo'
```

**结果：** 25/25 通过（含 M0-T6、M1-T1、M1-T2、M1-T3 既有集成测试）。

---

## 3. 端到端验证结果

**报告文件：** `artifacts/verification/m1-t4-association.json`

### 3.1 Association 协商

- Called AE Title 不匹配：Association Reject（`Permanent` / `ServiceUser` / `CalledAENotRecognized`）。
- Verification 上下文：仅接受 Explicit VR LE 与 Implicit VR LE。
- 支持的存储 SOP Class：按 `DicomTransferSyntaxSupport.SupportedTransferSyntaxes` 协商。
- 不支持的 SOP Class：对应 Presentation Context 返回 `RejectAbstractSyntaxNotSupported`。
- 不支持的 Transfer Syntax：对应 Presentation Context 返回 `RejectTransferSyntaxesNotSupported`。
- 无任何可接受上下文：Association Reject（`Permanent` / `ServiceProviderPresentation` / `NoReasonGiven`）。

### 3.2 并发与资源限制

- `Dicom:MaxClientsAllowed` 映射到 `DicomServerOptions.MaxClientsAllowed`。
- `Dicom:MaxConcurrentStores` 由 `DicomResourceLimiter` 控制；达到上限时返回 C-STORE `A700`（`StorageStorageOutOfResources`），清理临时文件并释放预留，不产生成功记录。
- `Dicom:MaxObjectSizeBytes` 超限时返回 `A700` 并清理临时文件。
- `Dicom:DeliveryRequestTimeoutSeconds` 映射到 SCP `DicomServiceOptions.RequestTimeout` 与 SCU 连接/Association/请求超时。

### 3.3 状态码映射

- 接收侧：`Capacity`/`Storage` → `A700`；`Validation` → `C000`；其他 → `0110`；成功 → `0000`。
- 接收侧对象校验：`UNSUPPORTED_SOP_CLASS` → `0122`；`UNSUPPORTED_TRANSFER_SYNTAX` → `C000`；`INVALID_DICOM_FILE`/其他 → `0110`。
- 发送侧：`Success`/`Warning` 成功；`A700`/`0110`/`0213` 可重试；其他 Failure 不可重试；错误码格式 `C_STORE_{StatusCode:X4}` / `C_ECHO_{StatusCode:X4}`；Error Comment 截断至 64 字符。

---

## 4. 单元测试覆盖

覆盖率门禁（排除 `Persistence/Migrations/`、`Persistence/Entities/`、`/obj/`）：

- 总体：行 2492/2554（97.6%）、分支 897/956（93.8%）— PASS
- `ImagingFlow.Gateway.Dicom`：行 671/675（99.4%）、分支 260/262（99.2%）— PASS
- `ImagingFlow.Gateway.Core`：行 290/295（98.3%）、分支 173/176（98.3%）— PASS
- `ImagingFlow.Gateway.Api`：行 120/120（100.0%）、分支 42/44（95.5%）— PASS
- `ImagingFlow.Gateway.Nodes`：行 83/83（100.0%）、分支 45/46（97.8%）— PASS
- `ImagingFlow.Gateway.Persistence`：行 538/558（96.4%）、分支 66/70（94.3%）— PASS

---

## 5. 结论

M1-T4 验收项全部满足：

- Association 协商结果判定、Called AE 校验、上下文接受/拒绝均有单元测试覆盖。
- 并发与资源限制（`MaxClientsAllowed`、`MaxConcurrentStores`、`MaxObjectSizeBytes`、`RequestTimeout`）已实现并验证；达到并发上限返回 `A700` 且清理临时文件。
- DICOM-001~005 集成测试通过：合法收发、不支持 SOP Class / Transfer Syntax 明确拒绝、多对象独立结果、无虚假成功。
- `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 726/726；覆盖率门禁通过；集成测试 25/25；`verify-hosts.sh` 通过。
