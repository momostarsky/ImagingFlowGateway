# M4B-T4 脱敏诊断包与 PHI/秘密扫描验证记录

**任务：** M4B-T4 脱敏诊断包与 PHI/秘密扫描（SEC-004）
**日期：** 2026-12-23
**依据：** [M4B 里程碑开发任务计划.md](../M4B里程碑开发任务计划.md) §3.4/§4.4、[diagnostics.md](../diagnostics.md)、[logging-and-error-codes.md](../logging-and-error-codes.md)、[api-changelog.md](../api-changelog.md)
**结论：** 通过。诊断包仅包含白名单脱敏内容、清单哈希可验证、逐文件扫描通过后导出；含 PHI 或秘密的配置/日志触发 409 阻断且不回显原值并写审计；正常环境导出成功且包内逐文件扫描通过。

## 1. 实现清单

| 组件 | 说明 |
|---|---|
| `Diagnostics/BundleBuilder.cs` | 临时目录构建 ZIP、白名单内容文件、`manifest.json`（SHA-256/大小）、流式响应与清理 |
| `Diagnostics/BundleContentPolicy.cs` | 8 个包内文件白名单、配置键规则（`None`/`Boolean`/`Integer`/`Number`/`Scheme`/`Text`）与内容约束 |
| `Diagnostics/SensitiveDataScanner.cs`、`SensitivePatterns.cs` | 正则 + JSON 结构化扫描；类别 `phi_pattern`、`dicom_uid`、`token_or_secret`、`private_key`、`connection_string`；超时按命中处理 |
| `Diagnostics/LogSummaryExporter.cs` | `<DataRoot>/logs/*.log` 24h 时间窗、层级与安全错误码计数，仅输出匿名文件标识 |
| `Diagnostics/DiagnosticsModule.cs`、`DiagnosticsConfiguration.cs` | `AddGatewayDiagnostics` DI 装配与模块注册 |
| `Core/Contracts/DiagnosticsContracts.cs` | 契约、类别、文件白名单与错误码（`DIAGNOSTICS_BUNDLE_BLOCKED`、`DIAGNOSTICS_BUNDLE_UNAVAILABLE`） |
| `Api/DiagnosticsApiModels.cs`、`ApiHost/Program.cs` | `GET /api/v1/diagnostics/bundle`（`Admin`）端点与响应/阻断/异常映射、审计写入 |
| `docs/diagnostics.md` 等 | 内容清单、扫描规则、错误码、API/日志文档同步 |

## 2. 自动化验证

### 2.1 构建与格式

- `dotnet build ImagingFlowGateway.sln -c Release --no-restore`：成功，0 warning / 0 error。
- `dotnet format ImagingFlowGateway.sln --verify-no-changes`：通过。

### 2.2 单元测试

- 命令：`dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release --no-build --collect:"XPlat Code Coverage"`
- 结果：**1893/1893 通过**（较 M4B-T3 基线 1856 新增 37），失败 0、跳过 0。
- 关键覆盖：
  - 白名单外内容/未知配置键/敏感配置值不进入包；配置仅保留 `isSet` 与非敏感结构化值。
  - 每类敏感模式（PHI、DICOM UID、令牌/秘密、私钥、连接字符串）命中即阻断，`findings` 仅返回文件与类别、不回显原值。
  - 扫描仅报告白名单外/命中项类别；正则超时按命中处理；JSON 属性名扫描与大小写变体处理。
  - `manifest.json` 文件列表、大小与 SHA-256 哈希；ZIP 条目仅包含白名单文件。
  - `LogSummaryExporter` 仅输出时间窗/层级/安全错误码计数，不含原始日志消息或真实文件名。
  - API 映射：成功 ZIP 响应、409 阻断响应、503 异常响应形状与错误码。

### 2.3 集成测试（Testcontainers PostgreSQL）

- 命令（等价 `scripts/test/...` 过滤）：`dotnet vstest tests/IntegrationTests/bin/Release/net10.0/ImagingFlow.Gateway.IntegrationTests.dll --TestCaseFilter:"FullyQualifiedName~DiagnosticsBundleIntegrationTests"`
- 结果：**3/3 通过**；全量集成套件 **93/93 通过**（较 M4B-T3 基线 90 新增 3）；M3 E2E 回归 **26/26 通过**。

| 用例 | 期望 | 结果 |
|---|---|---|
| `BundleEndpoint_CleanEnvironment_ReturnsZipWithManifestScanAndAudit` | 未认证 401；`admin` 下载 `application/zip`（`diagnostics-*.zip`）；ZIP 仅 8 个白名单条目；每个条目经 `SensitiveDataScanner.ScanFileBytes` 无命中；不含 `DOE^JOHN`、管理员密码、数据库连接串；`manifest.files` 7 项且大小/SHA-256 匹配；连接串配置仅 `isSet=true,value=null`；日志摘要计数 `GW_DELIVERY_FAILED=1`；写 `DIAGNOSTICS_BUNDLE_EXPORTED`（`Success`，`diagnostics:bundle`）审计 | 通过 |
| `BundleEndpoint_ConfigurationPhi_BlocksWith409AndAuditsDenied` | `Gateway__EnvironmentName=DOE^JOHN` 构成配置 PHI：返回 409，响应体不含 `DOE^JOHN`；`code=DIAGNOSTICS_BUNDLE_BLOCKED`；`findings` 含 `configuration.json`/`phi_pattern`；写 `DIAGNOSTICS_BUNDLE_BLOCKED`（`Denied`）审计 | 通过 |
| `BundleEndpoint_SyntheticPhiAndSecretLogs_BlocksWith409AndAuditsDenied` | 合成日志同时包含 `patientName=DOE^JOHN` 与 `password=SuperSecret`：返回 409，响应体不含 `DOE^JOHN`、`SuperSecret` 与真实文件名 `synthetic-patient.log`；`findings` 仅显示 `logs/log-001.log` 的 `phi_pattern` 与 `token_or_secret`；写 `DIAGNOSTICS_BUNDLE_BLOCKED`（`Denied`）审计 | 通过 |

### 2.4 覆盖率

- 报告：`artifacts/coverage/f2c9ce75-12c6-473e-b1fd-c2c5d5a5f81e/coverage.cobertura.xml`
- 汇总：`artifacts/coverage/coverage-summary.json`
- `ImagingFlow.Gateway.Diagnostics`：行覆盖 **651/711（91.6%）**、分支覆盖 **279/359（77.7%）**，满足模块 ≥80% 行覆盖门禁。
- 总体：行 10980/11935（92.0%）、分支 3840/4396（87.4%）；覆盖率门禁仍报告既有 `Lifecycle`（分支 81.3%）、`Persistence`（行 85.1%/分支 83.2%）、`Storage`（行 88.8%/分支 77.2%）历史缺口，与 M4B-T3 记录一致，非本任务引入。

## 3. SEC-004 证据摘要

- **包内无 PHI/UID/令牌/私钥/连接凭据**：干净环境导出成功，逐文件执行 `SensitiveDataScanner.ScanFileBytes` 断言零命中；文本断言不含患者标识、管理员密码与连接串原文；`configuration.json` 中 `Database:ConnectionString` 仅输出 `isSet=true`、`value=null`。
- **扫描命中即阻断**：配置 PHI 与合成日志 PHI/秘密两种样本均返回 409 `DIAGNOSTICS_BUNDLE_BLOCKED`，响应体只含匿名文件标识（`configuration.json`、`logs/log-001.log`）与类别（`phi_pattern`、`token_or_secret`），不回显原值或真实日志文件名，且未返回 ZIP。
- **审计可追溯**：成功导出写 `DIAGNOSTICS_BUNDLE_EXPORTED`（`Success`）；阻断写 `DIAGNOSTICS_BUNDLE_BLOCKED`（`Denied`）；Resource 均为 `diagnostics:bundle`，可通过审计 API 查询。

## 4. 证据文件

- [m4b-t4-diagnostics.json](../../artifacts/verification/m4b-t4-diagnostics.json)
- `artifacts/verification/m4b-t4-integration.trx`（93/93）
- `artifacts/verification/m4b-t4-m3-e2e.trx`（26/26）
- `artifacts/coverage/unit-tests.trx`（1893/1893）
- `artifacts/coverage/coverage-summary.json`
