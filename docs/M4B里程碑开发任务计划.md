# M4B 里程碑开发任务计划（安全增强、TLS、授权边界与诊断包）

**依据文档：** [ImagingFlowGatway技术方案.md](./ImagingFlowGatway技术方案.md)（8.1 最低安全要求、9.2 用例、10 M4B）；[ImagingFlowGatway工作台账与进度.md](./ImagingFlowGatway工作台账与进度.md)（4.6 M4B 任务表）
**目标版本：** 0.4
**前置依赖：** M4 完成（认证、API、界面、指标、部署）
**执行方式：** 计划审核通过后按 T1–T4 并行/顺序实施（T2 可与 T1 并行），T5 收尾；每任务一次提交并更新“6. 进度记录”；M4B 完成后同步台账。本里程碑不改变 M2 容量保护与 M6 脱敏的 Fail-Closed 语义。

---

## 1. 目标与验收

| 用例 | 期望 |
|---|---|
| TLS-001 | 合法证书成功；不匹配/过期拒绝并告警；轮换后热加载生效且不跳过验证 |
| SEC-004 | 诊断包不含 PHI、原始 UID、令牌、私钥与连接凭据；扫描命中即阻断 |
| SEC-005 | License 过期/无效时容量保护、持久化成功语义、审计与 C-ECHO/C-STORE、保留 dry-run 仍生效（M4B 关闭范围）；Verified-before-Cleanup 断言在 M5-T5 追加回归，脱敏 Fail-Closed 校验断言在 M6-T6 追加回归，M8-T2 汇总完整 SEC-005 证据 |

**验收边界（避免跨里程碑验收死锁）：** M5、M6 均以 M4B 完成为前置，因此 M4B 完成/打 tag 只要求验证当时已存在的核心能力；尚未交付的 Verified-before-Cleanup（M5-T5）与脱敏 Fail-Closed 校验（M6-T6）不在 M4B 验收中前置要求，而是作为 License 失效场景断言下沉到对应任务，由 M8-T2 汇总完整证据。

**核心约束：** License 只控制商业功能开关，绝不门控核心临床安全能力；TLS 验证不得提供“跳过校验”开关；自签名/指纹白名单仅限受控环境并告警。

---

## 2. 现状基线

| 能力 | 现状 | 缺口 |
|---|---|---|
| DICOM TLS | `GatewayCStoreScpServer` / `DicomStoreScu` 均为明文 | TLS 配置、证书校验、mTLS、轮换热加载 |
| 管理 HTTPS | 仅 HTTP（`Api:ListenUrl` 支持 https scheme 但无证书配置） | Kestrel HTTPS 证书配置与校验 |
| License | `Licensing` 空模块 | Ed25519 验签、状态机、功能边界矩阵 |
| 诊断包 | `Diagnostics` 空模块 | 打包、脱敏扫描、阻断导出 |
| 安全基线 | `SECURITY.md`、Dependabot 已启用 | 自动化漏洞扫描门禁、安全清单、依赖许可证清单 |

---

## 3. 设计决策

### 3.1 DICOM TLS（`Security.Tls`）

- 入站：`DicomServerDependencies` 注入 `ITlsAcceptor`，按 `Security:Tls:Enabled` 生效；`SslProtocols` 限定 TLS 1.2/1.3；可选 `RequireClientCertificate`（mTLS）并校验证书链。
- 出站：节点级配置 `dicom_node.use_tls`（迁移新增）+ 受信 CA；`DicomStoreScu` 按节点启用 TLS 与证书校验。
- 信任配置：`TrustedCaPath`（PEM）、`AllowedThumbprints`（受控白名单，命中时 `WARNING` 日志与告警事件）、`RevocationCheck` 可选；**不提供** `SkipValidation`。
- 轮换：证书/CA 文件 `FileSystemWatcher` + 周期校验（默认 60s），加载失败保留旧证书并告警，绝不降级为不校验。
- 审计/事件：TLS 握手失败、证书不匹配/过期、白名单命中、轮换成功均写事件与结构化日志（不含私钥与完整证书内容）。

### 3.2 管理 HTTPS

- `Api:ListenUrl` 支持 `https://`；新增 `Security:Https:CertificatePath`、`CertificatePassword`（来自环境变量/Secret）、`RequireHttps`、`HstsEnabled`，以及 `RequireHttps` 使用的 `HttpRedirectPort`（默认 `5080`，不得与 HTTPS 端口相同）。
- 证书缺失/密码错误/过期导致启动失败（fail-fast）；`RequireHttps` 时在 HTTPS 同 IP 的独立 HTTP 端口返回 307 跳转并设置 HSTS（Kestrel 单端口不能同时承载 TLS 与明文）；HSTS 默认启用，仅在 HTTPS 监听时输出。
- 默认不监听 `0.0.0.0`（沿用 `127.0.0.1` 默认），公网暴露需显式配置并在文档标注风险。

### 3.3 License（Ed25519 离线）

- License 文件：`{ payload, signature }`；`payload` 必需 `license_id`、`customer`、`issued_at`、`expires_at`、`features[]`、`max_nodes`、`max_instances`，可选 `grace_period_days`（0..365）；签名消息为 `payload` 元素原始 JSON 文本的 UTF-8 字节（不重新序列化），签名 64 字节、`S < L`，公钥须为非 identity 素数阶点；解析器拒绝未知/重复字段、非法类型/范围/长度与 `expires_at <= issued_at`，特征去重保序，最多 64 项、单项长度 ≤ 64。
- 验签：纯 C# RFC 8032 Ed25519 实现（无外部加密依赖）；内置发布公钥见 `Licensing/EmbeddedPublicKey.cs`，私钥不进入仓库；`Licensing:PublicKey` 仅作为受控部署/自动化测试的 Base64 32 字节覆盖，不提供任何跳过验签或强制有效的开关。
- 配置：`Licensing:LicenseFilePath`（空白/不存在/目录为 `Missing`）、`Licensing:PublicKey`（可选覆盖）、`Licensing:GracePeriodDays`（默认 30，0..365；载荷 `grace_period_days` 优先）；ApiHost 与 WorkerHost 均注册 `Licensing`，非法配置启动失败并输出脱敏可读错误。
- 状态：`Missing`/`Valid`/`Expired`/`Invalid`（读取失败、格式非法、签名错误、篡改、公钥非法）；状态判定以 UTC 当前时间重算，按文件全路径/长度/最后写入时间缓存解析与验签结果，替换文件在下一次查询/评估时重载，到期无需重启。API `GET /api/v1/license` 返回状态、时间、宽限期、商业功能决定与原因码，不返回客户名/客户编号/原始 payload/签名。
- 功能边界矩阵（写入文档与单测）：受控商业功能 = `batch_export_concurrency`、`ui_branding`、`sla_support`；**不受控**核心能力 = `capacity_protection`、`persistence_success_semantics`、`verified_before_cleanup`、`deidentification_fail_closed`、`audit_logging`、`dicom_c_echo`、`dicom_c_store`、`task_recovery`、`retention_dry_run`（`FeatureGate` 对核心能力直接返回 `full/CORE_CAPABILITY_PROTECTED` 且不查询 License 服务）。
- 到期处理：宽限期内已授权商业功能只读（`LICENSE_EXPIRED_GRACE_PERIOD`）并产生 Warning 告警；超期仅关闭商业功能（`LICENSE_EXPIRED`）并持续产生 Critical 告警；`Invalid` 产生 Critical 告警；`Missing`/`Valid` 不告警；核心能力不变（SEC-005 单测断言）。告警复用 `AlertEvaluator` 去重/冷却与 `ALERT_TRIGGERED` 审计，类型 `license_expired`/`license_invalid`。
- 验证切分：M4B-T3 单测/集成覆盖当时已存在的核心能力（容量保护、持久化成功语义、审计、C-ECHO/C-STORE、保留 dry-run）；Verified-before-Cleanup 与脱敏 Fail-Closed 的 License 失效场景在 M5-T5、M6-T6 计划用例中追加，M8-T2 汇总完整 SEC-005 证据。
- 已知限制：运行时不联网吊销 License；`max_nodes`/`max_instances` 已严格校验并建模，本任务不作为运行时节点/实例硬限制执行。

### 3.4 脱敏诊断包（`Diagnostics`）

- 内容白名单：版本与构建信息、配置结构（键名 + 是否设置 + 非敏感值枚举）、迁移版本、健康检查结果、错误码统计、脱敏日志摘要（仅错误码/计数/时间窗）、存储与队列聚合指标、License 状态。
- 禁止内容：患者姓名/ID、AccessionNumber、完整 DICOM 值、原始 UID（仅保留哈希前缀或计数）、令牌、私钥、连接字符串、绝对路径中的用户名。
- 扫描器：导出前对包内每个文件执行正则 + 结构化扫描（PHI 模式、UID 模式、令牌/私钥特征、连接字符串）；命中即阻断导出并返回命中类别与文件（不回显原始值），写审计。
- 生成：`GET /api/v1/diagnostics/bundle`（`admin` 授权），临时目录构建 → SHA-256 清单 → 流式下载后清理。

### 3.5 安全基线与依赖扫描

- CI 增加：`dotnet list package --vulnerable --include-transitive`、`dotnet list package --deprecated`、依赖许可证清单生成（`docs/dependency-licenses.md`）。
- 安全清单 `docs/security-checklist.md`：认证、最小权限、端口暴露、日志脱敏、TLS、备份密钥、容器用户（非 root）、只读根文件系统检查项。
- 高危漏洞策略：CI 发现高危即失败；无法立即修复需登记处置记录与期限（`docs/security-risks.md`）。

---

## 4. 任务分解

### 4.1 M4B-T1 DICOM TLS 与证书轮换

| 文件 | 改动 |
|---|---|
| `Security/Tls/TlsOptions.cs`、`TlsOptionsValidator.cs`、`TlsProtocolParser.cs`、`TlsThumbprint.cs`（新） | TLS 配置与校验（协议仅 TLS1.2/TLS1.3、mTLS、信任源、轮换周期、白名单规范，无跳过校验项） |
| `Security/Tls/TlsCertificateLoader.cs`、`CertificateNameMatcher.cs`、`TlsCertificateValidator.cs`、`TlsCertificateProvider.cs`、`TlsCertificateRotationService.cs`、`TlsEventReporter.cs`、`TlsConfiguration.cs`（新） | 证书加载/回环探针/严格校验/白名单告警、轮换成功原子切换与失败保留旧证书、文件监听+周期校验、审计/结构化日志 |
| `Core/Contracts/TlsContracts.cs`、`TlsFailureCodes.cs`（新）、`ObservabilityContracts.cs` | 共享 TLS 契约、失败码、TLS 审计动作与告警类型/去重键 |
| `Dicom/DicomTlsAcceptor.cs`、`DicomTlsInitiator.cs`、`DicomStoreScu.cs`、`WorkerHost/DicomScpHostedService.cs`、`Program.cs` | 入站 `ITlsAcceptor`（仅启用 TLS 时注入）与出站 `ITlsInitiator`；节点级 `UseTls` 接入 DI/连接 |
| `Persistence/Entities/DicomNode.cs`、`GatewayEntityConfigurations.cs`、迁移 `20261223072042_AddDicomNodeUseTls`、节点/路由/投递传递 | 节点级 `use_tls` 持久化、API/注册表与出站投递链路 |
| `tests/UnitTests/Security/Tls/*`、`tests/UnitTests/Dicom/DicomTlsAdapterTests.cs`、`DicomStoreScuTests.cs`、`tests/IntegrationTests/EndToEnd/TlsProtocolIntegrationTests.cs` | 见下 |

**单元测试：** 配置校验（非法协议/缺失证书/白名单格式）、证书加载探针/过期/未生效/链不受信/名称不匹配/吊销拒绝、轮换加载状态（成功/失败保留旧证书、未变过期告警）、禁止跳过校验（配置项不存在断言）、白名单命中仍校验有效期并告警、入站/出站适配器与 StoreScu 节点 `UseTls`。
**集成测试：** DCMTK `storescu +tls` 入站 mTLS 与出站 Gateway → `storescp +tls` 双向成功；错误 CA/过期证书被拒绝且无入库并告警；证书轮换失败保留旧证书，成功后新连接生效、旧连接不受影响（TLS-001）；默认禁用 TLS 的全量集成测试与 `m3-e2e` 回归无明文回归。
**验证记录：** `docs/verification/m4b-t1-tls.md`（含 DCMTK TLS 命令与日志）；结构化证据 `artifacts/verification/m4b-t1-tls.json`、`artifacts/verification/m4b-t1-tls-integration.json`（本地忽略）。

### 4.2 M4B-T2 管理 HTTPS 与证书管理

| 文件 | 改动 |
|---|---|
| `Security/Https/HttpsOptions.cs`、`HttpsConfiguration.cs`（新） | 配置绑定与校验（证书/密码/`RequireHttps`/`HstsEnabled`/`HttpRedirectPort`）、复用 T1 `TlsCertificateLoader` 校验证书、Kestrel HTTPS 与 HTTP 重定向端口绑定、`HttpsEnforcementMiddleware` 307 跳转与 HSTS |
| `Security/ImagingFlow.Gateway.Security.csproj` | 引入 `Microsoft.AspNetCore.App` 框架引用以承载 HTTPS 配置辅助与中间件 |
| `ApiHost/Program.cs` | `Api:ListenUrl=https://` 时配置 Kestrel HTTPS 与可选 HTTP 重定向端口；启动校验失败给出可读错误；默认回环 HTTP 行为保持不变 |
| `tests/UnitTests/Security/Https/HttpsConfigurationTests.cs`、`tests/IntegrationTests/Api/HttpsApiIntegrationTests.cs`（新） | 18 个单测（非法/缺失/密码错误/过期证书、组合校验、绑定、307/HSTS、默认回环）；2 个集成测试（HTTPS 可用、307 跳转、证书错误启动失败） |
| `docs/deployment.md`、`docs/security.md`（新）、`docs/verification/m4b-t2-https.md`（新） | HTTPS 部署、证书准备/权限/轮换、公网暴露风险、安全策略与验证记录 |

**单元测试：** 非法/缺失/密码错误/过期证书拒绝且不泄露密码、`RequireHttps` 需 HTTPS 监听、重定向端口冲突/越界、`HstsEnabled` 开关、监听主机白名单、`ConfigureKestrel` 绑定、HTTP 307 与 HSTS 头、默认 HTTP 仅本机回环。
**集成测试：** HTTPS 端点可用（自定义信任链与证书指纹校验、协议仅 TLS1.2/1.3、HSTS）；HTTP 请求返回 307 跳转并保留路径/查询和 HSTS；过期/错误密码/缺失证书启动失败且输出可读错误与失败码、不泄露密码；有效证书与 HTTP 跳转证据另经 `openssl s_client` 与 curl 采集。
**验证记录：** `docs/verification/m4b-t2-https.md`（含 `openssl s_client` 命令与输出）；结构化证据 `artifacts/verification/m4b-t2-https-integration.json`、`m4b-t2-https-openssl.json`、`m4b-t2-https-startup-failures.json`（本地忽略）。

### 4.3 M4B-T3 Ed25519 License 验签与授权边界

| 文件 | 改动 |
|---|---|
| `Core/Configuration/LicensingOptions.cs`、`LicensingOptionsValidator.cs`、`Infrastructure/Hosting/GatewayHostConfiguration.cs`（改） | `Licensing` 配置节（`LicenseFilePath`、可选 `PublicKey`、`GracePeriodDays` 0..365）、公钥 Base64 长度校验、启动绑定 |
| `Core/Contracts/LicensingContracts.cs`（新）、`Core/Contracts/ObservabilityContracts.cs`（改） | 状态/原因码/失败码、核心能力与商业功能目录、`LicenseSnapshot`/`ILicenseService`/`IFeatureGate` 契约；License 告警类型与去重键 |
| `Licensing/LicenseDocument.cs`、`LicenseVerifier.cs`、`LicenseState.cs`（新） | 严格 JSON 解析（未知/重复字段拒绝、特征去重、原始 payload 字节保留）、纯 C# RFC 8032 Ed25519 验签与素数阶公钥校验、有效期/宽限期状态判定 |
| `Licensing/LicenseService.cs`、`FeatureGate.cs`、`EmbeddedPublicKey.cs`、`LicensingConfiguration.cs`（新）、`Licensing/ImagingFlow.Gateway.Licensing.csproj`（改） | 文件元数据缓存与时钟重算、读取/格式/验签/公钥失败映射、内置公钥、核心/商业功能开关白名单矩阵、DI 注册与框架引用 |
| `Observability/AlertEvaluator.cs`（改） | License 定时评估与告警：`license_invalid`（Critical）、`license_expired`（宽限期 Warning / 超期 Critical、冷却后持续），复用告警写入与审计 |
| `Api/LicenseApiModels.cs`（新）、`ApiHost/Program.cs`（改）、`WorkerHost/Program.cs`、`ImagingFlow.Gateway.WorkerHost.csproj`（改） | `GET /api/v1/license`（`GatewayPolicies.Reader`）安全状态响应；两宿主注册 `Licensing` 与告警评估 |
| `tests/Shared/Ed25519TestSigner.cs`（新，仅测试链接）、`tests/UnitTests/Licensing/*`、`tests/UnitTests/Configuration/LicensingOptionsTests.cs`、`tests/UnitTests/Api/LicenseApiMapperTests.cs`、`tests/UnitTests/Observability/AlertEvaluatorTests.cs`、两个测试 csproj（改） | 84 个单测：RFC 8032 向量/合法签名/篡改/错误公钥/格式非法、状态与宽限期边界、服务缓存/热重载/异常、功能矩阵（核心能力不查询 License）、DI、配置校验、API 脱敏映射、告警与冷却 |
| `tests/IntegrationTests/Licensing/LicenseBoundaryIntegrationTests.cs`（新） | 4 个集成用例：过期/无效 License 下状态展示与敏感字段脱敏、保留 dry-run、告警与审计；过期 License 下 C-ECHO/C-STORE 持久化；无效 License 下容量 Critical 拒绝 |
| `docs/licensing.md`（新）、`docs/security.md`、`docs/deployment.md`、`docs/logging-and-error-codes.md`、`.env.example`、`docs/verification/m4b-t3-license.md`（新） | 离线激活、边界矩阵、到期处理与运维；安全/部署/错误码/环境变量说明；验证记录与结构化证据索引 |

**单元测试：** 合法签名通过、篡改/错误签名/格式非法拒绝、公钥非法拒绝、过期与宽限期边界（含 `grace_period_days` 覆盖与 0 天）、功能开关矩阵（9 项核心能力始终开启且不查询 License，SEC-005）、状态展示不含敏感字段、告警分级与冷却。
**集成测试：** 过期/无效 License 下执行容量拒绝、C-STORE 持久化、C-ECHO、保留 dry-run 仍生效；Verified-before-Cleanup 与脱敏 Fail-Closed 场景分别在 M5-T5、M6-T6 追加同条件回归（M8-T2 汇总完整 SEC-005 证据）。
**验证记录：** `docs/verification/m4b-t3-license.md`；结构化证据 `artifacts/verification/m4b-t3-license.json`、`m4b-t3-integration.trx`、`m4b-t3-m3-e2e.trx`（本地忽略）。

### 4.4 M4B-T4 脱敏诊断包与 PHI/秘密扫描

| 文件 | 改动 |
|---|---|
| `Diagnostics/BundleBuilder.cs`、`BundleContentPolicy.cs`（新） | 白名单内容收集、清单与哈希 |
| `Diagnostics/SensitiveDataScanner.cs`、`SensitivePatterns.cs`（新） | PHI/UID/令牌/私钥/连接字符串模式扫描 |
| `Diagnostics/LogSummaryExporter.cs`（新） | 仅错误码/计数/时间窗摘要 |
| `Api/DiagnosticsApiModels.cs`、`ApiHost/Program.cs` | `GET /api/v1/diagnostics/bundle`（`admin`） |
| `docs/diagnostics.md`（新） | 内容清单与扫描规则说明 |

**单元测试：** 白名单外内容被剔除、每类敏感模式命中即阻断且不回显原值、清单哈希、日志摘要不含原始消息、扫描仅对白名单外/命中项报告类别。
**集成测试：** 含 PHI 的合成日志/配置环境下导出被阻断并写审计；正常环境导出成功且包内逐文件扫描通过（SEC-004）。
**验证记录：** `docs/verification/m4b-t4-diagnostics.md`。

### 4.5 M4B-T5 安全基线与依赖漏洞扫描

| 文件 | 改动 |
|---|---|
| `.github/workflows/ci.yml` | 漏洞/弃用/许可证扫描 Job 与门禁 |
| `scripts/ci/check-vulnerabilities.sh`、`scripts/ci/generate-licenses.sh`（新） | 扫描脚本 |
| `docs/security-checklist.md`、`docs/security-risks.md`、`docs/dependency-licenses.md`（新） | 清单与处置记录 |

**单元测试：** 清单文件解析/策略校验脚本测试（如解析 `dotnet list package` 输出）、CI 配置断言（Job 存在性与门禁）。
**集成测试：** CI Job 实际运行并产出报告（无高危漏洞或登记处置）。
**验证记录：** `docs/verification/m4b-t5-security-baseline.md`。

---

## 5. 执行顺序

```mermaid
flowchart LR
    T1["T1 DICOM TLS"] --> T5["T5 安全基线与扫描"]
    T2["T2 管理 HTTPS"] --> T5
    T3["T3 License 边界"] --> T5
    T4["T4 诊断包脱敏"] --> T5
```

Task 门禁同前；TLS 与 HTTPS 需 DCMTK TLS 与 `openssl s_client` 证据；T4 需含 PHI 合成样本的阻断证据。

---

## 6. 进度记录

| 任务 | 状态 | 完成日期 | 单测 | 集成 | 证据 | 备注 |
|---|---|---|---|---|---|---|
| M4B-T1 DICOM TLS 与轮换 | 已完成 | 2026-12-23 | 1754/1754 | 84/84（新增 TLS 1）+ m3-e2e 26/26 | `docs/verification/m4b-t1-tls.md`；`Security` 97.9%/92.4%、`Dicom` 96.4%/93.7% | 依赖 M4；TLS-001 通过 |
| M4B-T2 管理 HTTPS | 已完成 | 2026-12-23 | 1772/1772（新增 18） | 86/86（新增 HTTPS 2）+ m3-e2e 26/26 | [m4b-t2-https.md](verification/m4b-t2-https.md)、`artifacts/verification/m4b-t2-https-*.json`；`Security` 98.1%/91.9% | 复用 T1 证书加载器；openssl s_client 与 307/HSTS 证据通过；无跳过校验 |
| M4B-T3 License 验签与边界 | 已完成 | 2026-12-23 | 1856/1856（新增 84） | 90/90（新增 4）+ m3-e2e 26/26 | [m4b-t3-license.md](verification/m4b-t3-license.md)、`artifacts/verification/m4b-t3-license.json`；`Licensing` 98.5%/96.4%、`Core` 98.1%/92.5% | 依赖 M4；SEC-005（M4B 范围）通过：过期/无效 License 下 C-ECHO、C-STORE 持久化、容量拒绝、保留 dry-run 与告警审计仍生效；Verified-before-Cleanup/脱敏 Fail-Closed 断言下沉 M5-T5/M6-T6 |
| M4B-T4 脱敏诊断包 | 已完成 | 2026-12-23 | 1893/1893（新增 37） | 93/93（新增 3）+ m3-e2e 26/26 | [m4b-t4-diagnostics.md](verification/m4b-t4-diagnostics.md)、`artifacts/verification/m4b-t4-diagnostics.json`；`Diagnostics` 91.6%/77.7%、`Api` 89.6%/94.4% | 依赖 M4；SEC-004 通过：白名单导出与清单哈希、逐文件扫描零命中；配置/合成日志 PHI 与秘密命中即 409 阻断且不回显原值并写审计；历史缺口未扩大 |
| M4B-T5 安全基线与漏洞扫描 | 已完成 | 2026-12-23 | 1917/1917（新增 24） | 95/95（新增 2） | [m4b-t5-security-baseline.md](verification/m4b-t5-security-baseline.md)、`artifacts/verification/m4b-t5-security-baseline.json`、`artifacts/security/*` | 最后执行；CI `security_baseline` 纳入 `ci_success`；28 项目/102 包漏洞 0，`xunit 2.9.3` 弃用已登记处置；许可证策略通过；历史缺口未扩大 |

---

## 7. 交付物与台账同步

**代码：** `Security.Tls`、`Licensing`、`Diagnostics`、节点 TLS 字段迁移、CI 安全扫描。
**文档：** `docs/licensing.md`、`docs/diagnostics.md`、`docs/security-checklist.md`、`docs/security-risks.md`、`docs/dependency-licenses.md`，更新 `security.md`/`deployment.md`/`README.md`。
**台账同步：** 1.1 看板 M4B → 已完成、4.6 任务状态、6 进度记录 5 行；tag `v0.4-m4b`。

---

## 8. 风险与待确认项

| 风险 | 应对 |
|---|---|
| TLS 引入导致既有 DCMTK 集成测试失败 | TLS 默认关闭；测试显式启用；CI 增加 TLS 与明文两套 Job |
| 证书轮换热加载引发连接抖动 | 轮换仅影响新连接，旧连接自然结束；失败保留旧证书 |
| License 被误解为安全边界 | 文档与代码双重声明“非强安全边界”，核心能力不门控 |
| 诊断包扫描误报阻塞支持流程 | 扫描规则可配置但默认严格；命中返回类别与处置建议，不含原值 |

**待确认：**

| 编号 | 决策 | 推荐 |
|---|---|---|
| Q1 | 出站 TLS 是否 M4B 全量支持（按节点配置） | 支持按节点开关，默认关闭 |
| Q2 | 诊断包是否包含脱敏前的指标明细 | 只含聚合指标与错误码统计 |
| Q3 | License 宽限期时长 | 30 天，可通过 License 载荷覆盖 |
