# M4B-T2 管理 API HTTPS 配置与证书管理验证记录

- **任务：** M4B-T2 管理 API HTTPS 配置、HTTP 到 HTTPS 强制跳转、HSTS 与证书 fail-fast 校验
- **计划依据：** [M4B 里程碑开发任务计划.md](../M4B里程碑开发任务计划.md) §4.2、§6；[技术方案](../ImagingFlowGatway技术方案.md) 8.1、9.2、10
- **日期：** 2026-12-23
- **子任务进度：** 实现、单元测试、集成测试、openssl 证据、全量质量门禁与文档同步均已完成

---

## 0. 子任务分解与进度

| 子任务 | 范围 | 状态 | 证据/备注 |
|---|---|---|---|
| B2-1 HTTPS 配置与校验 | `HttpsOptions`（`CertificatePath`、`CertificatePassword`、`RequireHttps`、`HstsEnabled`、`HttpRedirectPort`）；`HttpsConfiguration.Validate/Resolve` 校验非法组合、必须 HTTPS 才允许证书/跳转、证书复用 T1 `TlsCertificateLoader` | 已完成 | `HttpsConfigurationTests` 通过 |
| B2-2 Kestrel HTTPS 绑定与错误输出 | `ApiHost/Program.cs` 在 `Api:ListenUrl=https://` 时调用 `HttpsConfiguration.ConfigureKestrel` 绑定证书与可选 HTTP 重定向端口；启动校验失败抛出可读 `Invalid Security HTTPS configuration: ...`；无跳过校验开关 | 已完成 | 单测 + 集成测试启动失败场景通过 |
| B2-3 HTTP 307 跳转与 HSTS | `HttpsEnforcementMiddleware` 对 HTTP 请求返回 `307 Temporary Redirect`，`Location` 保留路径/查询并指向 HTTPS 端口；HTTPS 响应及重定向响应输出 `Strict-Transport-Security: max-age=31536000`；默认仅回环 HTTP 监听不变 | 已完成 | 单测与集成测试断言 Header/状态码/端口通过 |
| B2-4 单元测试 | 非法/缺失/密码错误/过期证书拒绝、`RequireHttps` 组合校验、多监听主机校验、`ConfigureKestrel` 绑定、中间件 307/HSTS、默认回环监听 | 已完成 | 新增 18 个用例；全量单测 1772/1772 通过 |
| B2-5 集成测试与外部证据 | HTTPS 健康端点可用（证书指纹/自定义链校验、TLS1.2/1.3）、HTTP 请求 307 跳转与 HSTS、证书错误启动失败且不泄露密码；`openssl s_client` 与 curl 证据 | 已完成 | 新增 2 个集成测试；全量集成 86/86 通过；证据见 §4 |
| B2-6 质量门禁与回归 | Release 构建、`dotnet format --verify-no-changes`、全量单测/集成、`m3-e2e`、覆盖率门禁 | 已完成 | 零警告、格式通过、`m3-e2e` 26/26 通过；`Security` 行 98.1%/分支 91.9% |
| B2-7 文档与台账同步 | 更新 `docs/deployment.md`，新增 `docs/security.md`、本验证记录、`artifacts/verification/` 本地 JSON（gitignored），同步 M4B 计划与工作台账 | 已完成 | 文档变更与中文提交 |

---

## 1. 实现范围

### 1.1 配置（`Security:Https`）

| 字段 | 默认 | 说明 |
|---|---|---|
| `CertificatePath` | 空 | HTTPS 监听必填；支持单文件 PEM（证书+私钥）或 PKCS#12/PFX；HTTP 监听时配置会被拒绝 |
| `CertificatePassword` | 空 | PFX 密码；错误密码/加载失败以 `TLS_CERTIFICATE_LOAD_FAILED` 拒绝，异常信息不回显密码 |
| `RequireHttps` | `false` | 需配合 `https://` 的 `Api:ListenUrl`；启用后在同 IP 额外绑定 HTTP 重定向端口 |
| `HstsEnabled` | `true` | 启用 HTTPS 时输出 HSTS 头；默认 HTTP 场景不输出 |
| `HttpRedirectPort` | `5080`（仅 `RequireHttps=true` 生效） | 范围 `1..65535`，不得与 HTTPS 端口相同；未启用 `RequireHttps` 时配置会被拒绝 |

### 1.2 运行时行为

- 仅当 `Api:ListenUrl` Scheme 为 `https` 时启用 HTTPS；默认 `http://127.0.0.1:5080/` 行为与既有测试保持不变。
- Kestrel 单端口不能同时承载 TLS 与明文，因此 `RequireHttps=true` 通过独立 `HttpRedirectPort` 绑定明文端口，HTTPS 与 HTTP 共用同一监听地址解析规则（`localhost`、`*`、`+`、IP）。
- `HttpsEnforcementMiddleware` 注册在 `UseRequestLocalization()` 之前；HTTP 请求直接返回 `307`，不回落到业务管道；HTTPS 请求在响应头写入 HSTS 后继续执行。
- 证书校验复用 M4B-T1 `TlsCertificateLoader`：文件存在性、加载/密码、私钥存在且匹配、有效期、回环 TLS 握手探测（协议 TLS1.2/1.3）。
- 错误格式：`Invalid Security HTTPS configuration: certificate validation failed (<失败码>): <原因>`；未提供禁用校验的配置或环境变量。

### 1.3 安全与部署边界

- 默认仅绑定 `127.0.0.1` 回环；`0.0.0.0`/`+` 等公网暴露需显式配置，风险与加固要求在 [deployment.md](../deployment.md) §9 与 [security.md](../security.md) 中说明。
- 反向代理终止 TLS 时不信任 `X-Forwarded-Proto`，需由代理完成跳转并始终以 HTTPS 访问 API。
- 管理 API HTTPS 证书在进程启动时绑定，轮换通过原子替换文件并重启生效；DICOM TLS 热轮换仍由 M4B-T1 机制负责。

---

## 2. 验证环境

- 仓库：`/home/dhz/proj/ImagingFlowGatway`，.NET SDK `10.0.405`，Release 配置。
- 数据库：Testcontainers PostgreSQL `postgres:16-alpine`（集成测试）；openssl 证据场景使用本地 Docker PostgreSQL `postgres:16-alpine`。
- 证书：集成测试复用 `TlsIntegrationCertificates.Create`（测试 CA + `CN=localhost` 叶子证书，SAN 含 `DNS:localhost` 与 `IP:127.0.0.1`）；openssl 证据场景单独生成同结构证书。
- 工具：`dotnet`、`openssl`、`curl`、`docker`。

---

## 3. 自动化门禁结果

| 门禁 | 命令 | 结果 |
|---|---|---|
| 格式校验 | `dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore` | 通过（无变更） |
| Release 构建 | `dotnet build ImagingFlowGateway.sln -c Release --nologo` | 通过，0 warning / 0 error |
| 全量单元测试 | `dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release --no-build --nologo --collect:"XPlat Code Coverage" --results-directory artifacts/coverage --logger "trx;LogFileName=unit-tests.trx"` | 1772 passed / 0 failed / 0 skipped（含新增 18 个 HTTPS 用例） |
| 全量集成测试 | `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-build --nologo --logger "trx;LogFileName=m4b-t2-integration.trx" --results-directory artifacts/verification` | 86 passed / 0 failed / 0 skipped（含新增 2 个 HTTPS 用例） |
| m3-e2e 回归 | `bash scripts/test/m3-e2e.sh` | 26/26 通过 |
| 覆盖率门禁 | `dotnet tools/ImagingFlow.Gateway.CoverageGate/bin/Release/net10.0/ImagingFlow.Gateway.CoverageGate.dll --report artifacts/coverage --summary artifacts/coverage/coverage-summary.json` | `Security` 通过：行 732/746 = 98.1%，分支 329/358 = 91.9%（≥90%）；整体门禁退出码 1 仅因既有历史缺口 |

覆盖率说明（与 M4B-T1 基线一致，未扩大既有缺口）：

- 整体：行 9700/10584 = 91.6%，分支 3280/3748 = 87.5%。
- 仍低于 90% 的历史包：`Lifecycle` 分支 81.3%；`Persistence` 行 85.1%、分支 83.2%；`Storage` 行 88.8%、分支 77.2%。
- `Security` 包本次新增 HTTPS 实现与测试后行/分支覆盖率均满足门禁，且覆盖了 `HttpsConfiguration` 全部主要分支。

---

## 4. 集成与外部证据

### 4.1 HTTPS 端点和跳转行为

集成测试 `HttpsApiIntegrationTests.HttpsEndpoint_WithValidCertificate_ServesHttpsAndRedirectsHttpWithHsts` 启动真实 API Host（`Api__ListenUrl=https://127.0.0.1:<port>`、`RequireHttps=true`、`HstsEnabled=true`、独立 `HttpRedirectPort`）并验证：

- HTTPS 客户端通过 `SocketsHttpHandler.SslOptions.RemoteCertificateValidationCallback` 以预期证书 SHA-256 常量时间比对 + 自定义根信任链构建完成校验（不关闭校验），观察到协议仅 `Tls13`。
- `GET https://127.0.0.1:<port>/health/live` 返回 `200`，响应头 `Strict-Transport-Security: max-age=31536000`。
- `GET http://127.0.0.1:<http-port>/api/v1/nodes?probe=1`（客户端禁用自动跟随）返回 `307 Temporary Redirect`，`Location: https://127.0.0.1:<https-port>/api/v1/nodes?probe=1`，响应头同样包含 HSTS。
- API 进程输出不包含证书密码。

### 4.2 外部 openssl s_client 与 curl 证据

使用独立 PostgreSQL 容器与生成的 CA/服务器证书启动 API Host 后采集：

```text
openssl s_client -connect 127.0.0.1:<https-port> -servername localhost -CAfile ca.crt -verify_return_error -brief
CONNECTION ESTABLISHED
Protocol version: TLSv1.3
Ciphersuite: TLS_AES_256_GCM_SHA384
Peer certificate: CN = localhost
Hash used: SHA256
Signature type: RSA-PSS
Verification: OK
Server Temp Key: X25519, 253 bits
DONE
```

- `curl --cacert ca.crt --resolve localhost:<https-port>:127.0.0.1 https://localhost:<https-port>/health/live`：`200`，响应头含 `strict-transport-security: max-age=31536000`。
- `curl -sS -D - -o /dev/null http://127.0.0.1:<http-port>/api/v1/nodes?probe=1`：`307`，`location: https://127.0.0.1:<https-port>/api/v1/nodes?probe=1`，响应头含 `strict-transport-security: max-age=31536000`。
- 完整命令与输出见 [m4b-t2-https-openssl.json](../../artifacts/verification/m4b-t2-https-openssl.json)（本地证据，gitignored）。

### 4.3 证书错误启动失败

集成测试 `HttpsApiIntegrationTests.HttpsStartup_WithInvalidCertificateConfigurations_FailsFastWithReadableError` 依次使用过期证书、错误密码、缺失文件启动 API Host，结果如下（退出码 134 为 Linux 未处理异常终止，但错误已先输出可读信息）：

| 场景 | 期望失败码 | 退出码 | 输出含 `Invalid Security HTTPS configuration` | 密码泄露 |
|---|---|---|---|---|
| expired | `TLS_CERTIFICATE_EXPIRED` | 134 | 是 | 否 |
| wrong-password | `TLS_CERTIFICATE_LOAD_FAILED` | 134 | 是 | 否 |
| missing | `TLS_CERTIFICATE_MISSING` | 134 | 是 | 否 |

- 错误示例：`Invalid Security HTTPS configuration: certificate validation failed (TLS_CERTIFICATE_EXPIRED): TLS certificate has expired.`
- 证据见 [m4b-t2-https-startup-failures.json](../../artifacts/verification/m4b-t2-https-startup-failures.json)（本地证据，gitignored）。

---

## 5. 验收映射

| 验收要求 | 实现/证据 | 状态 |
|---|---|---|
| HTTPS 仅在显式 `https://` 监听时启用，证书/Pfx/PEM 校验严格，缺失/密码错误/过期证书拒绝并给出可读错误，不提供跳过校验开关 | `HttpsConfiguration.Resolve/Validate`、单测 18 例、集成启动失败 3 场景 | 通过 |
| `RequireHttps` 将 HTTP 请求 307 跳转到 HTTPS，保留路径/查询；HSTS 默认启用并可配置 | `HttpsEnforcementMiddleware`、集成测试与 openssl/curl 证据 | 通过 |
| `Api:ListenUrl=https://` 时 Kestrel 正确绑定证书与协议 TLS1.2/1.3 | `HttpsConfiguration.ConfigureKestrel`、集成测试证书链/指纹与协议断言、openssl `Verification: OK` | 通过 |
| 默认不暴露公网：未配置时仅 `http://127.0.0.1:5080/` | `HttpsConfigurationTests` 默认回环断言；既有全量回归通过 | 通过 |
| 文档说明证书准备、权限、轮换、公网暴露风险与安全策略 | `docs/deployment.md` §9、`docs/security.md`、本记录 | 通过 |
| Release 零警告、格式校验、全量单测/集成、m3-e2e 回归、覆盖率门禁 | §3 门禁结果 | 通过 |
| 每任务中文提交，不主动 tag/force push | 提交 `feat(m4b-t2): 实现管理 API HTTPS 配置与证书管理` | 通过 |

---

## 6. 证据索引

| 证据 | 路径 | 入库 |
|---|---|---|
| 本验证记录 | [docs/verification/m4b-t2-https.md](m4b-t2-https.md) | 是 |
| 集成测试结果 TRX | `artifacts/verification/m4b-t2-integration.trx` | 否（gitignored） |
| 单元测试覆盖率 | `artifacts/coverage/coverage-summary.json`、Cobertura 报告 | 否（gitignored） |
| HTTPS 集成结构化证据 | [artifacts/verification/m4b-t2-https-integration.json](../../artifacts/verification/m4b-t2-https-integration.json) | 否（gitignored） |
| openssl s_client / curl 证据 | [artifacts/verification/m4b-t2-https-openssl.json](../../artifacts/verification/m4b-t2-https-openssl.json) | 否（gitignored） |
| 证书错误启动失败证据 | [artifacts/verification/m4b-t2-https-startup-failures.json](../../artifacts/verification/m4b-t2-https-startup-failures.json) | 否（gitignored） |

---

## 7. 备注与后续

- 本次未对默认 HTTP 监听方式进行变更，未新增环境变量切换开关；HTTPS 行为完全由 `Api:ListenUrl` 与 `Security:Https` 决定。
- Kestrel 单端口限制导致 `RequireHttps` 需额外绑定 HTTP 重定向端口；该端口默认 `5080`，与 HTTPS 端口冲突或非法配置会在启动时拒绝。
- 后续任务 M4B-T3 及安全基线/诊断文档按 [M4B 里程碑开发任务计划.md](../M4B里程碑开发任务计划.md) 与工作台账继续推进。
