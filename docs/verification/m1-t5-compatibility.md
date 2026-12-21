# M1-T5 SOP Class / Transfer Syntax 支持矩阵与宽容解析验证报告

**日期：** 2026-12-21  
**任务：** M1-T5 SOP Class / Transfer Syntax 支持矩阵；老旧设备兼容范围（Implicit VR LE、Explicit VR LE、JPEG Lossless 等）与宽容解析模式（默认关闭、按节点/来源限定并审计）  
**验证环境：** Linux（Ubuntu 24.04.5 LTS）、.NET SDK 10.0.405、DCMTK 3.6.6、PostgreSQL 16（Testcontainers `postgres:16-alpine`）、fo-dicom 5.2.6、fo-dicom.Codecs 6.1.3（Efferent Health）

---

## 1. 验证目标

1. 发布中英文 SOP Class / Transfer Syntax 支持矩阵：43 个存储 SOP Class + Verification，6 种默认严格支持语法，3 种宽容解析补充语法。
2. 宽容解析模式默认关闭；启用后仅对 `AllowedCallingAeTitles` 白名单中的来源 AE 生效，且可覆盖默认补充语法列表。
3. 宽容解析使用行为写入 `audit_event`（动作 `PERMISSIVE_PARSING_USED`）；审计失败或无审计写入器时 fail-closed，不产生虚假成功。
4. COMPAT-001：未列入矩阵的 Transfer Syntax 明确拒绝；宽容模式仅限指定节点且可审计。

---

## 2. 自动化测试

### 2.1 单元测试

**新增/修改测试类：** `tests/UnitTests/Dicom/DicomCompatibilityTests.cs`、`tests/UnitTests/Dicom/DicomStructuredLoggingTests.cs`、`tests/UnitTests/Dicom/DicomTransferSyntaxSupportTests.cs`、`tests/UnitTests/Configuration/DicomOptionsTests.cs`、`tests/UnitTests/Configuration/GatewayHostConfigurationTests.cs`、`tests/UnitTests/Configuration/EnvironmentConfigurationTests.cs`、`tests/UnitTests/Persistence/AuditEventWriterTests.cs`、`tests/UnitTests/Docs/RepositoryDocumentationTests.cs`

| 覆盖点 | 测试示例 |
|---|---|
| 策略默认值与矩阵 | `Policy_DefaultOff_DeniesPermissiveTransferSyntaxesAndAcceptsMatrixSyntaxes`、`Policy_VerificationContext_NeverAcceptsPermissiveSyntaxes`、`Policy_Enabled_UsesExplicitTransferSyntaxAllowList_WhenConfigured` |
| 来源 AE 限定 | `Policy_Enabled_AppliesOnlyToConfiguredCallingAeTitles`、`Negotiator_EnabledForDifferentCaller_RejectsPermissiveTransferSyntax`、`Validator_AllowsPermissiveTransferSyntax_OnlyForConfiguredCaller` |
| Association 协商 | `Negotiator_DefaultOff_RejectsPermissiveTransferSyntax`、`Negotiator_EnabledForCaller_AcceptsPermissiveTransferSyntaxAndReportsUsage` |
| 对象校验 | `Validator_DefaultOff_RejectsPermissiveTransferSyntax`、`Validator_AllowsPermissiveTransferSyntax_OnlyForConfiguredCaller` |
| SCP 接收与审计 | `Scp_DefaultOff_RejectsPermissiveTransferSyntaxWithoutIngestion`、`Scp_EnabledForCaller_AcceptsPermissiveTransferSyntaxAndWritesAudit`、`Scp_EnabledForOtherCaller_RejectsPermissiveTransferSyntax`、`Scp_AssociationPermissiveAcceptance_WritesAuditEvent` |
| 审计 fail-closed | `Scp_PermissiveUsageWithoutAuditWriter_FailsClosed`、`Scp_AssociationPermissiveAcceptance_RejectsWhenAuditWriteFails` |
| 审计持久化 | `AuditEventWriterTests`（构造函数与空条目校验、动作/资源/时间/结果写入 `audit_event`） |
| 配置默认值/绑定/校验 | `Validate_ReturnsNoErrors_ForDefaults`、`Validate_ReturnsErrors_WhenCompatibilityAllowListEntriesInvalid`、`Validate_AcceptsScopedPermissiveCompatibilityConfiguration`、`Validate_ReturnsError_WhenCompatibilityNull`、`EnvironmentVariables_BindDicomOptions` |

**执行命令：**

```bash
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release --nologo
```

**结果：** 756/756 通过。

### 2.2 集成测试

**测试类：** `tests/IntegrationTests/EndToEnd/DicomCompatibilityAndBidirectionalTests.cs`（5 个）

| 测试方法 | 场景 | 断言 |
|---|---|---|
| `Compat001_DefaultOff_DeflatedTransferSyntax_IsRejectedWithoutSuccess` | 默认关闭，DCMTK `storescu -xf` 仅提议 Deflated Explicit VR LE（`LEGACY_SCU`） | `storescu` 退出码非 0；入库 0 次；无 `PERMISSIVE_PARSING_USED` 审计 |
| `Compat001_PermissiveMode_AllowedCaller_AcceptsDeflatedAndAudits` | 宽容模式启用，白名单含 `LEGACY_SCU` | `storescu` 退出码 0；入库 1 次；审计含 `association:LEGACY_SCU` 与 `dicom_object:{SopInstanceUid}`，结果均为 `Success` |
| `Compat001_PermissiveMode_NonAllowedCaller_IsRejectedWithoutAudit` | 宽容模式启用，调用方不在白名单 | `storescu` 退出码非 0；入库 0 次；无审计事件 |
| `FoDicomScu_ToGatewayScp_StoresSupportedObject` | fo-dicom SCU → Gateway SCP | 入库 1 次；无宽容解析审计 |
| `GatewayScu_ToDcmtkStorescp_DeliversSupportedObject` | Gateway SCU → DCMTK `storescp` | 目标落盘文件存在且 SOP Instance UID 一致 |

**执行命令：**

```bash
sg docker -c 'dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj --configuration Release --nologo'
```

**结果：** 30/30 通过（含 M0-T6、M1-T1~T6 全部集成测试）。

---

## 3. 端到端验证结果

**报告文件：** `artifacts/verification/m1-t5-compatibility.json`

### 3.1 支持矩阵

- SOP Class：43 个存储 SOP Class + Verification（`1.2.840.10008.1.1`），详见 `docs/dicom-support-matrix.md` / `docs/dicom-support-matrix.en.md`。
- 默认严格 Transfer Syntax（6 种）：Explicit VR LE、Implicit VR LE、JPEG 2000 Lossless、JPEG-LS Lossless、RLE Lossless、JPEG Baseline (Process 1)。
- 宽容解析补充 Transfer Syntax（默认关闭，3 种）：Deflated Explicit VR LE（`1.2.840.10008.1.2.1.99`）、JPEG Lossless Process 2 & 4（`1.2.840.10008.1.2.4.57`）、JPEG Lossless Process 14（`1.2.840.10008.1.2.4.70`）。
- Verification 上下文始终只接受 Explicit VR LE 与 Implicit VR LE，不受宽容模式影响。

### 3.2 宽容解析行为

- 默认 `PermissiveParsingEnabled=false`：受限 Transfer Syntax 在 Association 协商阶段被拒绝（`RejectTransferSyntaxesNotSupported`），对象不会入库。
- 启用且来源 AE 在白名单：相应上下文被接受，资产入库；同时写入 `PERMISSIVE_PARSING_USED` 审计事件（`association:{CallingAe}` 与 `dicom_object:{SopInstanceUid}`）。
- 启用但来源 AE 不在白名单：协商拒绝，无入库、无审计。
- 审计写入器缺失或写入失败：关联阶段拒绝连接；对象阶段返回 `C000` 并清理临时文件（fail-closed）。
- 配置校验：启用宽容模式必须提供至少一个合法 AE Title；UID 必须合法；默认配置合法。

---

## 4. 单元测试覆盖

覆盖率门禁（排除 `Persistence/Migrations/`、`Persistence/Entities/`、`/obj/`）：

- 总体：行 2668/2731（97.7%）、分支 976/1044（93.5%）— PASS
- `ImagingFlow.Gateway.Dicom`：行 803/808（99.4%）、分支 317/326（97.2%）— PASS
- `ImagingFlow.Gateway.Core`：行 318/323（98.5%）、分支 191/196（97.4%）— PASS
- `ImagingFlow.Gateway.Api`：行 120/120（100.0%）、分支 42/44（95.5%）— PASS
- `ImagingFlow.Gateway.Nodes`：行 83/83（100.0%）、分支 45/46（97.8%）— PASS
- `ImagingFlow.Gateway.Persistence`：行 554/574（96.5%）、分支 70/74（94.6%）— PASS

---

## 5. 结论

M1-T5 验收项全部满足：

- 支持矩阵文档（中英文）与代码常量一致，43 个 SOP Class 与 9 种 Transfer Syntax 矩阵清晰列出。
- 宽容解析默认关闭、仅对白名单 Calling AE Title 生效，且每次使用写入审计；审计失败时 fail-closed。
- COMPAT-001 三种场景与 fo-dicom/DCMTK 互操作测试通过。
- `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 756/756；覆盖率门禁通过；集成测试 30/30；`verify-hosts.sh` 通过；`verify-docker.sh` 通过。
