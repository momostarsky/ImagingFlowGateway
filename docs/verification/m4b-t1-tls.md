# M4B-T1 DICOM TLS 与证书轮换验证记录

- **任务：** M4B-T1 DICOM TLS 1.2/1.3、可选 mTLS、证书校验、热轮换与受控白名单
- **计划依据：** [M4B 里程碑开发任务计划.md](../M4B里程碑开发任务计划.md) §1、§3.1、§4.1；[技术方案](../ImagingFlowGatway技术方案.md) 8.1、9.2、10
- **日期：** 2026-12-23
- **子任务进度：** 实现、单元测试、DCMTK 集成测试、质量门禁与证据归档均已完成；验收用例 TLS-001 通过

---

## 0. 子任务分解与进度

| 子任务 | 范围 | 状态 | 证据/备注 |
|---|---|---|---|
| B1-1 Security TLS 配置与严格校验 | `TlsOptions`/`TlsOptionsValidator`（协议仅 TLS1.2/TLS1.3、mTLS、受信 CA、轮换周期、指纹白名单格式）；无“跳过校验”配置；证书加载/有效期/链/名称/吊销校验与白名单命中仍强制校验有效期并告警 | 已完成 | `TlsOptionsValidatorTests`、`TlsCertificateLoaderAndValidatorTests` 通过 |
| B1-2 证书热轮换 | `TlsCertificateProvider` 原子交换、失败保留旧证书并告警；`TlsCertificateRotationService` 文件监听 + 周期校验；旧连接保留旧 `SslStream` 不受影响 | 已完成 | `TlsRuntimeTests`、DCMTK 集成测试通过 |
| B1-3 TLS 事件与审计 | `TlsEventReporter` 写入审计与告警（握手失败、证书拒绝、白名单命中、轮换成功/失败）；结构化日志不含私钥/完整证书/密码 | 已完成 | 单测与集成测试审计/告警断言通过 |
| B1-4 入站/出站适配器 | `DicomTlsAcceptor`、`DicomTlsInitiator`（fo-dicom 5.2.6 同步 `ITlsAcceptor`/`ITlsInitiator`）；`DicomScpHostedService` 仅在 `Security:Tls:Enabled=true` 时启用 TLS，默认明文不回归；`DicomStoreScu` 按节点 `UseTls` 接入 `ITlsInitiator` | 已完成 | `DicomTlsAdapterTests`、`DicomStoreScuTests`、全量集成回归通过 |
| B1-5 节点级 TLS 配置 | `dicom_node.use_tls` 实体/配置/EF 迁移 `AddDicomNodeUseTls`、Node Store/Registry/API/Mapper 与投递传递 | 已完成 | `DicomNodeStoreTests`、`NodeRegistryTests`、`NodeApiMapperTests`、`TransferDeliveryProcessorTests`、`GatewayMigrationTests` 通过 |
| B1-6 单元测试 | 配置校验、协议/指纹解析、证书接受/拒绝、轮换成功/失败保留旧证书、无跳过校验断言、白名单告警、Dicom 适配器与 StoreScu 用例 | 已完成 | Release 单测 1754/1754 通过；`Security` 行 97.9%/分支 92.4%，`Dicom` 行 96.4%/分支 93.7% |
| B1-7 集成测试与全量门禁 | DCMTK TLS 双向、错误 CA/过期拒绝不落库、轮换失败保留旧证书、成功切换且旧连接不受影响、日志敏感内容检查、`m3-e2e` 回归 | 已完成 | 集成 84/84 通过、`m3-e2e` 26/26 通过；[结构化证据](../../artifacts/verification/m4b-t1-tls.json) |

---

## 1. 实现范围

### 1.1 配置（`Security:Tls`）

- `Enabled`（默认 `false`，TLS 默认关闭，节点级仍由 `dicom_node.use_tls` 控制出站 TLS）。
- `CertificatePath`、`CertificatePassword`（PEM 用同文件证书/私钥；PFX/P12 带口令，口令由环境变量/Secret 提供）。
- `TrustedCaPath`（PEM/DER 受信 CA；空则使用系统信任根）、`RequireClientCertificate`（入站 mTLS）、`Protocols`（仅允许 `Tls12`/`Tls13`，默认两者）、`CheckCertificateRevocation`。
- `AllowedThumbprints`（SHA-1/SHA-256 白名单，规范化去分隔符）、`CertificateRotationCheckIntervalSeconds`、`AlertCooldownSeconds`。
- **不存在跳过校验开关**，`TlsOptions` 无 `SkipValidation` 类属性；未知协议、缺失路径、未启用 TLS 却配置 mTLS/非法指纹格式等在启动校验失败。

### 1.2 证书加载、校验与轮换

- 加载：PEM/PFX 解析，支持带口令私钥；使用回环 TLS 握手探针验证证书与私钥匹配/可用；失败返回明确错误码且不替换当前材料。
- 校验：有效期（未生效/过期）、受信 CA 链（服务端/客户端）、目标主机名/SAN（DNS/IP、DNS 回退 CN，匹配目标为 `localhost`/连接主机）、吊销状态；错误码包含 `TLS_CERTIFICATE_EXPIRED`、`TLS_CERTIFICATE_NOT_YET_VALID`、`TLS_CERTIFICATE_UNTRUSTED`、`TLS_CERTIFICATE_REVOKED`、`TLS_CERTIFICATE_NAME_MISMATCH` 等。
- 白名单：SHA-1/SHA-256 指纹命中时跳过链与名称校验，但**仍强制有效期校验**，并写 `TLS_CERTIFICATE_WHITELISTED` 审计与 `Warning` 告警。
- 轮换：`FileSystemWatcher` + 周期校验（测试配置 1 秒）；新证书加载/校验通过后原子替换 provider 当前材料并把旧材料保留至 `Dispose`；失败保留旧证书、写 `TLS_CERTIFICATE_ROTATION_FAILED`（`Critical` 告警）并保持旧连接不受影响；成功写 `TLS_CERTIFICATE_ROTATED` 审计（`Resource=证书 Subject`）。

### 1.3 入站/出站 TLS

- 入站 `DicomScpHostedService`：注入 `ITlsAcceptor`，仅在 `TlsOptions.Enabled=true` 时传入 fo-dicom 服务器，避免默认明文测试被误切为 TLS；启用后 `DicomTlsAcceptor.AcceptTls` 使用 `SslStream` 同步握手，可选请求并校验客户端证书（mTLS）。
- 出站 `DicomStoreScu`：节点 `UseTls=true` 且注册 `ITlsInitiator` 时使用 `DicomClientFactory.Create(host, port, _tlsInitiator, callingAe, calledAe)`；`DicomTlsInitiator.InitiateTls` 校验服务端证书与主机名并执行握手。当前 Initiator 不发送客户端证书（DCMTK `storescp` 需 `-vc` 或 `-ic`），信任由 `TrustedCaPath`/系统根及回调节点校验保证。

### 1.4 事件、审计与敏感数据

| 事件 | 审计 `Action` | 告警 `AlertType` | 级别 |
|---|---|---|---|
| 握手失败 | `TLS_HANDSHAKE_FAILED` | `tls_handshake_failed` | warning |
| 证书拒绝 | `TLS_CERTIFICATE_REJECTED` | `tls_certificate_rejected` | warning |
| 白名单命中 | `TLS_CERTIFICATE_WHITELISTED` | `tls_whitelist_matched` | warning |
| 轮换成功 | `TLS_CERTIFICATE_ROTATED` | 无 | 日志/审计 |
| 轮换失败 | `TLS_CERTIFICATE_ROTATION_FAILED` | `tls_certificate_rotation_failed` | critical |

- 日志与消息仅包含角色、错误码、Subject/主机/端口等非秘密信息，不记录私钥、完整证书内容或 PFX 口令；集成测试对 Worker 输出断言不含 `BEGIN PRIVATE KEY`、`BEGIN CERTIFICATE`、PFX 口令。

---

## 2. 验证环境

| 项 | 值 |
|---|---|
| 操作系统 | Linux（Asia/Shanghai） |
| .NET SDK | `10.0.405` |
| fo-dicom | `5.2.6` |
| EF Core | `10.0.16` |
| DCMTK | `3.6.6`（`storescu`/`storescp`/`echoscu` 均支持 `+tls`） |
| Docker | `29.10.2`（Testcontainers PostgreSQL） |
| 配置 | `Release` |

### 2.1 集成测试证书与 DCMTK 命令

集成测试 `TlsIntegrationCertificates` 在临时目录生成独立测试 PKI（每证书独立序列号）：`ca.crt`、`server.pfx`（CN=localhost，SAN 含 `localhost`/`127.0.0.1`）、`server-next.pfx`、`server-expired.pfx`、`client.key`/`client.crt`、`untrusted-client.key`/`untrusted-client.crt`、`expired-client.key`/`expired-client.crt`、`destination.key`/`destination.crt` 与 512 字节随机 `dcmtk-seed.bin`（`+rs` 随机种子）。

- 出站目标 DCMTK SCP：

```bash
storescp +tls "$CERTS/destination.key" "$CERTS/destination.crt" \
  +cf "$CERTS/ca.crt" +rs "$CERTS/dcmtk-seed.bin" \
  -vc -od "$WORK/destination" -aet DEST_TLS "$DEST_PORT"
```

- 入站 Gateway Worker 关键配置：

```text
Security__Tls__Enabled=true
Security__Tls__CertificatePath=$CERTS/server.pfx
Security__Tls__CertificatePassword=<测试口令，不写入文档/仓库>
Security__Tls__TrustedCaPath=$CERTS/ca.crt
Security__Tls__RequireClientCertificate=true
Security__Tls__Protocols__0=Tls12
Security__Tls__Protocols__1=Tls13
Security__Tls__CertificateRotationCheckIntervalSeconds=1
```

- 合法 mTLS 发送（首次与轮换后均成功）：

```bash
storescu +tls "$CERTS/client.key" "$CERTS/client.crt" \
  +cf "$CERTS/ca.crt" +rs "$CERTS/dcmtk-seed.bin" \
  -aet TEST_SCU -aec IMAGINGFLOW 127.0.0.1 "$GATEWAY_PORT" "$WORK/source-tls.dcm"
```

- 错误 CA 客户端证书与过期客户端证书拒绝用例：分别替换为 `untrusted-client.key/.crt`、`expired-client.key/.crt`，其他参数相同。
- TLS 就绪探测：`echoscu +tls ... +cf "$CERTS/ca.crt" +rs "$CERTS/dcmtk-seed.bin" -aet READY_CHECK -aec <AE> 127.0.0.1 <PORT>`。

---

## 3. 自动化验证结果

| 检查 | 命令 | 结果 |
|---|---|---|
| Release 全量构建 | `dotnet build ImagingFlowGateway.sln -c Release --nologo` | 0 警告、0 错误 |
| 格式校验 | `dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore` | 通过 |
| 单元测试（Release） | `dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release --no-build --nologo` | 1754/1754 通过 |
| 集成测试（Release） | `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-build --nologo` | 84/84 通过（含新增 `TlsProtocolIntegrationTests` 1 项；TRX：`artifacts/verification/m4b-t1-integration.trx`） |
| M3 E2E 回归 | `bash scripts/test/m3-e2e.sh` | 26/26 通过 |
| 覆盖率采集 | `dotnet test tests/UnitTests/... -c Release --collect:"XPlat Code Coverage" --results-directory artifacts/coverage` + `bash scripts/ci/check-coverage.sh` | 新模块达标；历史缺口未扩大（详见下） |

覆盖率采集命令：

```bash
rm -rf artifacts/coverage
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release --no-build --nologo \
  --collect:"XPlat Code Coverage" --results-directory artifacts/coverage \
  --logger "trx;LogFileName=unit-tests.trx"
COVERAGE_REPORT_DIR=artifacts/coverage bash scripts/ci/check-coverage.sh
```

覆盖率结果（`artifacts/coverage/coverage-summary.json`，排除迁移/实体/obj/ApiHost）：

| 包 | 行 | 分支 | 门槛/结果 |
|---|---|---|---|
| 总体 | 9578/10461（91.6%） | 3208/3668（87.5%） | 历史缺口未扩大 |
| `ImagingFlow.Gateway.Security` | 610/623（97.9%） | 257/278（92.4%） | 核心 ≥90%/≥90% 通过 |
| `ImagingFlow.Gateway.Dicom` | 1085/1126（96.4%） | 461/492（93.7%） | 核心 ≥90%/≥90% 通过 |
| `ImagingFlow.Gateway.Core` | 1054/1076（98.0%） | 350/380（92.1%） | 核心 ≥90%/≥90% 通过 |
| `ImagingFlow.Gateway.Nodes` | 86/86（100.0%） | 45/46（97.8%） | ≥80% 行通过 |
| `ImagingFlow.Gateway.Delivery` | 308/315（97.8%） | 80/86（93.0%） | ≥80% 行通过 |
| `ImagingFlow.Gateway.Routing` | 266/273（97.4%） | 165/173（95.4%） | 核心 ≥90%/≥90% 通过 |
| `ImagingFlow.Gateway.Persistence` | 2078/2443（85.1%） | 515/619（83.2%） | 历史缺口（较 M4-T5 84.7%/82.6% 提升） |
| `ImagingFlow.Gateway.Lifecycle` | 104/104（100.0%） | 26/32（81.3%） | 历史缺口（未变化） |
| `ImagingFlow.Gateway.Storage` | 716/806（88.8%） | 227/294（77.2%） | 历史缺口（未变化） |

> `check-coverage.sh` 退出码为 1 仅因上述 3 个历史缺口包；本次新增 `Security`/`Dicom` 及涉及的 `Nodes`/`Delivery`/`Routing` 均通过门槛，未扩大历史缺口。全量集成测试并行执行期间 `CStoreProtocolIntegrationTests` 偶发一次端口竞争导致的 in-process SCP 启动超时，单独与该类复跑均通过，最终全量 84/84 通过。

---

## 4. 集成测试场景与证据

用例：`TlsProtocolIntegrationTests.DcmtkTls_BidirectionalDelivery_RotationAndRejections_AreAudited`（PostgreSQL Testcontainer + WorkerHost + DCMTK）。

| 场景 | 断言与结果 |
|---|---|
| 入站 mTLS 合法证书 | DCMTK `storescu +tls`（客户端证书）退出码 0；Gateway 落库并生成投递任务，审计含 `C_STORE_RECEIVED` |
| 出站节点 TLS 送达 | Gateway `DicomStoreScu` 按节点 `UseTls=true` 连接 DCMTK `storescp +tls ... -vc`，目标目录生成 DICOM 文件，任务状态 `Delivered`，审计含 `C_STORE_DELIVERED` |
| 错误 CA 客户端证书拒绝 | DCMTK 退出码 1，输出 `F: Association Request Failed: 0006:0317 Peer aborted Association (or never connected)`；该 SOP UID 未写入 `DicomObjects`；审计 `TLS_CERTIFICATE_REJECTED` + `TLS_HANDSHAKE_FAILED`，告警 `tls_certificate_rejected`/`tls_handshake_failed`，消息含 `TLS_CERTIFICATE_UNTRUSTED` |
| 过期客户端证书拒绝 | DCMTK 退出码 1（同上）；SOP UID 未落库；审计/告警同链路，消息含 `TLS_CERTIFICATE_EXPIRED` |
| 轮换失败保留旧证书 | 原子覆盖为已过期 `server-expired.pfx` 后产生 `TLS_CERTIFICATE_ROTATION_FAILED`（`Resource=security:tls`、`Outcome=Failure`）与 `tls_certificate_rotation_failed` `critical` 告警（消息含 `TLS_CERTIFICATE_EXPIRED`）；随后新 TLS 连接仍呈现旧证书序列号 |
| 轮换成功与旧连接隔离 | 原子覆盖为 `server-next.pfx` 后产生 `TLS_CERTIFICATE_ROTATED`（`Resource=CN=localhost`、`Outcome=Success`）；新 TLS 握手服务端序列号为 `server-next.pfx`；预先建立的旧 `SslStream` 仍 `IsAuthenticated=true` 且远端序列号保持旧值；新 DCMTK `storescu +tls` 退出码 0 并送达第二份文件 |
| 敏感数据检查 | Worker 输出不含 `BEGIN PRIVATE KEY`、`BEGIN CERTIFICATE` 与 PFX 口令（JSON 断言均为 false） |

DCMTK 输出与审计摘要（详见 [m4b-t1-tls-integration.json](../../artifacts/verification/m4b-t1-tls-integration.json)）：

```text
storescu +tls（合法） exit=0
storescu +tls（错误 CA） exit=1: F: Association Request Failed: 0006:0317 Peer aborted Association (or never connected)
storescu +tls（过期） exit=1: F: Association Request Failed: 0006:0317 Peer aborted Association (or never connected)
轮换后 storescu +tls exit=0

tls_certificate_rejected: TLS Client certificate rejected with code 'TLS_CERTIFICATE_UNTRUSTED': Peer certificate is not trusted.
tls_certificate_rejected: TLS Client certificate rejected with code 'TLS_CERTIFICATE_EXPIRED': Peer certificate has expired.
tls_certificate_rotation_failed (critical): TLS certificate rotation failed with code 'TLS_CERTIFICATE_EXPIRED': TLS certificate has expired.
旧连接远端证书序列号: 4F7695FB6470B9241F035E0C4149151B（轮换前后不变）
轮换后新连接证书序列号: 2B494871426FE9BF97F995E7DA43E306
```

---

## 5. 验收映射（TLS-001）

| 验收点 | 验证方式 | 结果 |
|---|---|---|
| TLS 仅允许 TLS1.2/TLS1.3，无跳过校验配置 | `TlsOptionsValidatorTests`（非法协议拒绝、缺失证书拒绝、mTLS 依赖、指纹格式）、配置模型无 SkipValidation 断言 | 通过 |
| 证书校验严格（过期/未生效/链不受信/名称不匹配/吊销） | `TlsCertificateLoaderAndValidatorTests`、`DicomTlsAdapterTests` | 通过 |
| 受控白名单仅限指纹命中且告警、仍检查有效期 | `TlsCertificateLoaderAndValidatorTests`、`TlsRuntimeTests` | 通过 |
| 证书加载/轮换成功、失败保留旧证书并告警 | `TlsRuntimeTests`、集成测试轮换失败/成功场景 | 通过 |
| 入站 mTLS 与出站节点 TLS 双向 DCMTK 成功 | `TlsProtocolIntegrationTests` + `DicomStoreScuTests` + `DicomTlsAdapterTests` | 通过 |
| 错误 CA/过期证书拒绝且不落库，审计/告警 | `TlsProtocolIntegrationTests` + `TlsEventReporter` 单测 | 通过 |
| 轮换后新连接使用新证书、旧连接不受影响 | 集成测试原始 `SslStream` 旧连接与新连接序列号断言 | 通过 |
| 默认关闭 TLS 不回归明文业务流程 | `DicomScpHostedService` 条件传入 acceptor；全量集成 84/84 与 `m3-e2e` 26/26 | 通过 |
| 节点 `use_tls` 持久化/API/投递传递 | `DicomNodeStoreTests`、`NodeRegistryTests`、`NodeApiMapperTests`、`TransferDeliveryProcessorTests`、迁移 `AddDicomNodeUseTls` | 通过 |
| 日志/事件不泄露私钥或完整证书 | 事件单测与集成测试 Worker 输出敏感内容断言 | 通过 |

---

## 6. 结构化证据

- [artifacts/verification/m4b-t1-tls.json](../../artifacts/verification/m4b-t1-tls.json)：构建、格式、单测/集成/E2E、覆盖率分项与验收映射。
- [artifacts/verification/m4b-t1-tls-integration.json](../../artifacts/verification/m4b-t1-tls-integration.json)：DCMTK 命令参数、退出码/输出、审计/告警记录、序列号对比、旧连接状态与 Worker 输出敏感检查。
- 本地原始产物（`.gitignore` 忽略，不入库）：`artifacts/coverage/coverage-summary.json`、`artifacts/coverage/unit-tests.trx`、`artifacts/verification/m4b-t1-integration.trx`、`artifacts/verification/m3-e2e-results.json`。
- 代码同步：`docs/M4B里程碑开发任务计划.md` §6、`docs/ImagingFlowGatway工作台账与进度.md` §1.1/§4.6 已同步；源码、测试与配置示例中文提交，不主动打 tag、不 force push。

---

## 7. 说明与后续

- 出站 TLS Initiator 当前不携带客户端证书，故 DCMTK `storescp +tls` 使用 `-vc`（不强制客户端证书）；Gateway 入站 mTLS 独立通过 `RequireClientCertificate=true` 强制校验 DCMTK `storescu` 客户端证书。后续如需出站 mTLS，可在 `DicomTlsInitiator` 追加客户端证书加载并保持校验不降级。
- TLS1.3 下客户端证书认证失败可能在客户端握手返回后才体现为服务端断连；集成测试以 DCMTK 非零退出码、SOP 不落库与服务端审计/告警为判定依据。
- 失败轮换若配置的周期检测继续运行，会在源证书仍非法时按冷却策略重复上报轮换失败（测试将冷却设为 0 验证首次及后续告警）；运维应替换为合法证书或恢复旧文件。
