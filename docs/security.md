# ImagingFlow Gateway 安全说明

本文档说明当前已实现的安全能力、管理 API HTTPS 与 DICOM TLS 的运维约束及已知威胁边界。部署步骤见 [deployment.md](deployment.md)，授权边界见 [licensing.md](licensing.md)，诊断包规则见 [diagnostics.md](diagnostics.md)，发布前人工检查见 [security-checklist.md](security-checklist.md)，风险处置登记见 [security-risks.md](security-risks.md)，依赖许可证清单见 [dependency-licenses.md](dependency-licenses.md)，M4B-T2 验证记录见 [m4b-t2-https.md](verification/m4b-t2-https.md)，M4B-T3 验证记录见 [m4b-t3-license.md](verification/m4b-t3-license.md)，M4B-T4 验证记录见 [m4b-t4-diagnostics.md](verification/m4b-t4-diagnostics.md)，M4B-T5 验证记录见 [m4b-t5-security-baseline.md](verification/m4b-t5-security-baseline.md)。

## 1. 安全基线

- 默认最小暴露：API Host 未配置 `Api:ListenUrl` 时仅监听本机回环 `http://127.0.0.1:5080/`，不绑定公网网卡。该默认值用于本机运维与反向代理场景，不是公网部署配置。
- 传输加密：
  - 管理 API 在 `Api:ListenUrl` 使用 `https://` 时启用 Kestrel HTTPS，协议限定 TLS 1.2/1.3（`SslProtocols.Tls12 | SslProtocols.Tls13`）。
  - DICOM TLS 由 `Security:Tls` 控制，支持 TLS 1.2/1.3、可选 mTLS、受信 CA 与节点白名单（详见 M4B-T1 验证记录）。
- 严格证书校验：证书缺失、加载失败、私钥不匹配、未生效、过期或回环握手失败时，服务启动失败（HTTPS）或拒绝切换/连接（DICOM TLS），并输出结构化失败码；不存在“跳过证书校验”的配置开关。
- 敏感信息保护：证书密码、令牌、管理员口令哈希等仅通过环境变量/密钥注入；启动错误、审计、结构化日志与配置导出/备份清单不写入密码、私钥、完整证书或原始令牌。
- 访问控制：管理 API 写操作与用户/令牌管理由认证与 RBAC 强制约束（Admin/Operator/ReadOnly/Auditor），会话 Cookie 使用 `HttpOnly`、`SameSite=Strict`；支持 `X-Api-Key` 方式，API Key 仅在创建时返回一次明文。

## 2. 管理 API HTTPS 策略（M4B-T2）

### 2.1 配置与强制行为

| 项 | 行为 |
|---|---|
| HTTPS 启用条件 | `Api:ListenUrl` Scheme 为 `https`，且 `Security:Https:CertificatePath` 指向可用证书；否则启动失败并给出可读错误 |
| HTTP 强制跳转 | `Security:Https:RequireHttps=true` 时，在 HTTPS 同一监听 IP 的 `Security:Https:HttpRedirectPort`（默认 `5080`）额外绑定明文端口，对 HTTP 请求返回 `307 Temporary Redirect`，`Location` 保留方法语义、路径与查询字符串并指向 HTTPS 端口 |
| HSTS | `Security:Https:HstsEnabled` 默认 `true`；HTTPS 响应及 HTTP 重定向响应输出 `Strict-Transport-Security: max-age=31536000`。未启用 HTTPS 时不输出，避免对明文站点误加 HSTS |
| 非法组合拒绝 | `RequireHttps` 搭配 HTTP 监听、HTTP 监听携带证书/重定向端口、重定向端口等于 HTTPS 端口、端口越界或不受支持的监听主机名均在启动时拒绝 |

说明：Kestrel 单端口无法同时承载 TLS 与明文，因此强制跳转使用独立端口；重定向端口需在防火墙中按需放行。

### 2.2 证书与私钥运维

- 使用受信 CA 签发的证书；自签名证书仅可用于本地验证/测试，不应替换生产信任链。
- 证书文件支持 PEM（证书与私钥同文件）或 PKCS#12/PFX；文件权限应限制为服务用户只读，禁止进入版本库、备份包或配置快照。
- PFX 密码仅通过 `Security__Https__CertificatePassword` 环境变量或密钥管理注入；启动失败信息不回显密码。
- 轮换流程：原子替换证书文件（先写临时文件并设置权限，再 `mv`）并重启 API 使新 HTTPS 绑定生效；轮换前确认新证书 SANS、有效期与私钥匹配。
- 部署边界：`https://0.0.0.0:<port>` / `https://+:<port>` 会将管理 API 暴露到所有网卡，必须配合来源限制、受信证书、强认证与最小权限角色；更推荐仅监听回环并由受控反向代理或 VPN 接入。反向代理终止 TLS 时，应由代理完成明文到 HTTPS 的跳转并始终以 HTTPS 访问后端 API，避免 Kestrel 因不信任 `X-Forwarded-Proto` 造成跳转循环。

## 3. DICOM TLS 策略（M4B-T1 摘要）

- 协议仅允许 TLS 1.2/1.3；`Security:Tls:Enabled=false` 时默认明文行为保持不变。
- 入站/出站均校验证书有效期、信任链、主机名与可选指纹白名单；mTLS 场景强制校验客户端证书。
- 证书热轮换失败时保留旧证书并告警，成功切换后旧连接保持不受影响；握手失败、拒绝、白名单命中与轮换事件写入审计或告警。
- 详细配置、证据与限制见 [m4b-t1-tls.md](verification/m4b-t1-tls.md)。

## 4. 日志、审计与密钥

- 审计日志记录认证、授权、节点/路由变更、备份恢复、证书与 TLS 事件等关键操作；不得记录明文口令、API Key、证书密码、会话令牌或私钥内容。
- 配置导出/备份仅包含脱敏配置快照与环境变量存在性标记，不包含凭据、密钥环或 DataProtection 密钥。
- 管理员引导口令通过 `Auth:BootstrapAdminUser` 与 `Auth:BootstrapAdminPasswordHash` 提供哈希；首次登录后应修改口令并按最小权限创建运维账号。

## 5. 离线 License 授权边界（M4B-T3）

- **验签算法与信任根**：License 文件为 `{ payload, signature }` JSON，使用 Ed25519（RFC 8032）验签；签名消息为 `payload` 元素原始 JSON 文本的 UTF-8 字节，签名 64 字节且要求 `S < L`，公钥必须是非 identity 的素数阶点。内置发布公钥保存在 `Licensing/EmbeddedPublicKey.cs`，**私钥不进入仓库、构建产物或诊断包**。
- **不提供绕过开关**：代码与配置中不存在“跳过验签”“强制有效”或忽略格式错误的选项；`Licensing:PublicKey` 仅用于受控部署或自动化测试的 Base64 32 字节公钥覆盖，且仍执行完整验签与公钥合法性校验。非法公钥、格式错误、重复/未知字段、类型/范围/长度非法、`expires_at <= issued_at` 与篡改一律判定 `Invalid`。
- **授权边界（SEC-005）**：License 仅控制商业功能（`batch_export_concurrency`、`ui_branding`、`sla_support`）的 `full/readOnly/disabled` 决策，**绝不门控核心安全与临床能力**：容量保护、持久化成功语义、Verified-before-Cleanup、脱敏 Fail-Closed 校验、审计、C-ECHO/C-STORE、任务恢复与保留 dry-run 在 License 缺失、过期、宽限期结束或无效时仍保持既有行为。Verified-before-Cleanup 与脱敏 Fail-Closed 的 License 失效回归分别由 M5-T5、M6-T6 追加，M8-T2 汇总完整 SEC-005 证据。
- **状态与到期**：`Missing`/`Valid`/`Expired`/`Invalid` 按 UTC 当前时间与宽限期（默认 30 天，载荷 `grace_period_days` 可覆盖）判定；宽限期内已授权商业功能只读并产生 `warning` 级 `license_expired` 告警，超出宽限期或 `Invalid` 关闭商业功能并产生 `critical` 告警（冷却后持续），`Missing`/`Valid` 不告警。告警写入 `alert_event` 并记录 `ALERT_TRIGGERED` 审计（`alert:license_expired`/`alert:license_invalid`）。
- **敏感信息最小暴露**：`LicenseSnapshot` 与管理 API `GET /api/v1/license`（要求 Reader 及以上，未认证 401）仅返回状态、时间、宽限期、商业功能决定与原因码，不返回客户名、客户编号、原始 payload、签名或公钥材料；解析失败日志与错误不输出 payload/签名原文。
- **文件与公钥运维**：License 文件建议只读（例如 `0400`/`0440`）并原子替换；按文件元数据缓存解析/验签结果，替换后下一次查询/评估重载，到期无需重启。详细格式、配置与离线激活见 [licensing.md](licensing.md)。

## 7. 脱敏诊断包（M4B-T4）

- `GET /api/v1/diagnostics/bundle` 要求 `Admin` 策略（未认证 401，非 `admin` 403 并写 `auth.authorization.denied` 审计）；响应为临时目录构建的 ZIP（`application/zip`），仅包含 `version.json`、`configuration.json`、`database.json`、`health.json`、`license.json`、`log-summary.json`、`metrics.json` 与 `manifest.json`，清单记录每个内容文件的 SHA-256。
- 内容收集采用白名单：配置仅输出白名单键的 `key`/`isSet` 与非敏感结构化值，连接字符串、密码、哈希、私钥/证书路径与公钥一律仅输出 `isSet`；日志仅输出 24 小时时间窗、层级与安全错误码计数，使用匿名文件标识；指标仅输出聚合计数，不输出原始 UID、对象标识或路径；License 仅输出状态、时间、宽限期与原因码。
- 导出前对包内每个文件执行 PHI/秘密扫描（`phi_pattern`、`dicom_uid`、`token_or_secret`、`private_key`、`connection_string`），命中即阻断（409 `DIAGNOSTICS_BUNDLE_BLOCKED`），仅返回命中文件标识与类别，不回显原值；扫描规则在 [diagnostics.md](diagnostics.md) 与 [logging-and-error-codes.md](logging-and-error-codes.md) 中说明。
- 成功与阻断分别写入 `DIAGNOSTICS_BUNDLE_EXPORTED`（`Success`）、`DIAGNOSTICS_BUNDLE_BLOCKED`（`Denied`）审计，Resource 固定 `diagnostics:bundle`；导出异常返回 503 `DIAGNOSTICS_BUNDLE_UNAVAILABLE`，日志仅记录异常类型。
- 诊断包不得包含 PHI、原始 UID、令牌、私钥、连接凭据与绝对路径中的用户名；正则/属性扫描为兜底而非唯一屏障，构建器不会打包原始日志、DICOM 文件或配置原文。

## 8. 安全基线与依赖扫描（M4B-T5）

- CI 新增 `security_baseline` Job（已纳入 `ci_success` 必需汇总）：执行 `bash scripts/ci/check-vulnerabilities.sh` 与 `bash scripts/ci/generate-licenses.sh --check`，并上传 `artifacts/security/` 报告（成功/失败均上传）。
- 漏洞扫描覆盖顶层与传递依赖（`dotnet list package --vulnerable --include-transitive --format json`）：`high`/`critical` 或未知级别命中即失败，必须修复或在 [security-risks.md](security-risks.md) 登记有效且未到期的处置记录（类型、包通配、公告匹配、处置、责任人、UTC 截止日）；到期处置自动失效并阻断。`low`/`moderate` 仅写入报告告警。
- 弃用包扫描（`dotnet list package --deprecated --format json`，顶层）命中即失败，除非在风险登记中有有效处置；当前 `xunit 2.9.3` 的 Legacy 弃用仅影响测试项目，已登记跟踪 xunit v3 迁移（截止 `2027-06-30`），不进入运行时镜像。
- 处置表由脚本解析 `docs/security-risks.md` 中 `<!-- security-risks:dispositions:begin -->`/`end` 标记之间的固定列表格；解析失败、格式非法或缺少标记按失败处理（Fail-Closed），不提供跳过扫描的 CI 开关。
- 依赖许可证清单 [dependency-licenses.md](dependency-licenses.md) 由 `scripts/ci/generate-licenses.sh` 基于 NuGet 依赖图与本地包元数据（`~/.nuget/packages/<id>/<version>/*.nuspec`）自动生成，CI 以 `--check` 拒绝漂移；未知/缺失许可证、`GPL`/`AGPL` 等强 Copyleft 及未映射旧式 `licenseUrl` 直接失败。当前 102 个包全部通过策略检查。
- 发布前人工核对 [security-checklist.md](security-checklist.md)，覆盖认证、最小权限、端口暴露、日志脱敏、TLS、备份密钥、容器非 root 与只读根文件系统等检查项；已知风险与补偿措施记录在 [security-risks.md](security-risks.md)。
- `.github/dependabot.yml` 已配置 NuGet、GitHub Actions 与 Docker 镜像每周更新检查；高危漏洞优先通过依赖升级修复，无法立即修复需登记处置与期限。

## 9. 已知限制与责任边界

- HTTPS 保护传输链路与证书校验，不替代主机安全、数据库加固、备份介质加密与网络隔离。
- `HttpRedirectPort` 仅监听 HTTPS 相同 IP；多宿主或多网卡部署需分别配置并确保端口不冲突。
- 管理 API HTTPS 证书在进程启动时绑定，不执行无重启热轮换；计划内轮换需安排服务重启窗口。
- 反向代理头（`X-Forwarded-*`）默认不受信任；如需代理终止 TLS，需由代理承担跳转并按部署基线限制代理访问来源。
- 离线 License 不联网吊销，仅按本地文件验签与到期/宽限期处理；`max_nodes`/`max_instances` 已建模并校验，但 M4B-T3 不作为运行时节点/实例硬限制执行。
- 诊断包扫描无法穷举自由文本/非标准形式 PHI，依赖白名单内容收集与聚合摘要限制暴露面；日志摘要仅覆盖 `<DataRoot>/logs` 顶层 `*.log` 文件，不包含轮转归档。
- 漏洞与许可证扫描基于 NuGet 官方公告与包元数据；无公告的未知漏洞、未发布到 NuGet 的私有依赖以及许可证元数据缺失的包需人工评审并在 `docs/security-risks.md` 登记。版本过期本身不自动升级依赖，由 Dependabot 与定期升级处理。
- 容器只读根文件系统、备份卷加密与数据库独立最小权限账号为部署加固项，由发布前检查清单逐项验证；仓库默认 Compose 面向本地开发/演示。后续安全基线以 [M4B 里程碑开发任务计划.md](M4B里程碑开发任务计划.md) 与工作台账为准。
