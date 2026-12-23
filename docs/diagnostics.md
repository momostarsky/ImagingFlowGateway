# 脱敏诊断包规范

本文档说明 ImagingFlow Gateway 诊断包（`Diagnostics` 模块）的内容白名单、脱敏规则、PHI/秘密扫描与阻断行为。对应 [M4B 里程碑开发任务计划.md](M4B里程碑开发任务计划.md) §3.4/§4.4 与用例 SEC-004。

## 1. 端点与授权

| 项 | 说明 |
|---|---|
| 路径 | `GET /api/v1/diagnostics/bundle` |
| 授权 | `GatewayPolicies.Admin`（仅 `admin` 角色）；未认证返回 401，非 `admin` 返回 403 并写 `auth.authorization.denied` 审计 |
| 成功响应 | `200 OK`，`Content-Type: application/zip`，`Content-Disposition: attachment; filename="diagnostics-{bundleId:N}.zip"` |
| 阻断响应 | `409 Conflict`，`{ "code": "DIAGNOSTICS_BUNDLE_BLOCKED", "message": "...", "findings": [{ "file": "...", "category": "..." }] }` |
| 异常响应 | `503 Service Unavailable`，`{ "code": "DIAGNOSTICS_BUNDLE_UNAVAILABLE", "message": "..." }`；日志仅记录异常类型名 |

生成流程：在系统临时目录创建 `ifgw-diagnostics-{bundleId:N}` 工作目录 → 收集白名单内容 → 写入暂存文件与 `manifest.json` → 对包内每个文件执行敏感扫描 → 全部通过后打包 ZIP 并写 `DIAGNOSTICS_BUNDLE_EXPORTED` 审计，响应结束释放时清理临时目录；任一文件命中时删除临时目录、不返回 ZIP，写 `DIAGNOSTICS_BUNDLE_BLOCKED` 审计（Resource 固定 `diagnostics:bundle`）。

## 2. 包内文件白名单

ZIP 根目录仅允许以下文件（`BundleContentPolicy`，格式版本 `1`；`manifest.json` 由构建器生成，不列入自身清单）：

| 文件 | 内容 | 禁止内容 |
|---|---|---|
| `version.json` | `formatVersion`、`bundleId`、`generatedAt`、`serviceName`、`hostRole`、`applicationVersion`、`runtimeVersion`、OS/进程架构 | 主机名、用户名、绝对路径、环境变量值 |
| `configuration.json` | 白名单配置键的结构快照：`key`、`isSet`、非敏感 `value` | 白名单外的键（如自定义键）完全剔除；敏感键 `value` 恒为 `null` |
| `database.json` | `available`（数据库探针是否可用）、`isEmpty`、`migrationVersion`（≤128 字符） | 连接字符串、数据库名、用户、异常消息 |
| `health.json` | 聚合 `status` 与各健康检查条目 `{ name, status }` | 健康检查描述、异常、数据字典（可能含 PHI） |
| `license.json` | `state`、`inGracePeriod`、时间字段、`reasonCode` | 客户名、客户编号、原始 payload、签名、公钥材料 |
| `log-summary.json` | 24 小时时间窗起止、`sourceFileCount`、`totalEntries`、`levels` 计数、`errorCodes` 计数 | 原始日志消息、日志原文、真实日志文件名/路径 |
| `metrics.json` | 任务按状态计数、投递尝试总数/失败数/成功率、按安全错误码归一后的接收拒绝计数、清理候选数、存储卷聚合指标（不含路径） | 原始 UID、SOP Instance UID、对象标识、文件路径、用户名 |
| `manifest.json` | `bundleId`、`generatedAt`、`formatVersion`、`files: [{ path, sizeBytes, sha256 }]`（按路径排序） | 自身以外的清单外文件 |

内容文件收集口径：

- `configuration.json` 只遍历 `BundleContentPolicy` 中的固定键规则：`None` 仅输出 `isSet`（如 `Database:ConnectionString`、`Auth:BootstrapAdminPasswordHash`、各类证书/私钥路径、密码与公钥字段）；`Boolean`/`Integer`/`Number` 仅输出可解析的规范值；`Scheme` 仅输出 `http`/`https`（如 `Api:ListenUrl` 丢弃主机、端口与路径）；`Text` 仅用于低敏名称（实例名、环境名、AE Title、Cookie 名）。
- 错误码统计仅接受 `^[A-Z][A-Z0-9_]{2,63}$` 形式的安全错误码，其他键归并为 `other`，避免通过错误码字段夹带敏感值。
- 日志摘要按行读取 `<DataRoot>/logs/*.log`（仅顶层 `*.log`），支持 JSON 行与文本行，仅输出窗口内计数；原始日志内容直接交给同一敏感扫描器，命中时以匿名文件标识 `logs/log-NNN.log` 报告类别。
- 所有外部数据源（数据库探针、健康检查、指标数据源、存储卷快照、清理候选）失败时安全降级为 `available=false`/零值/空集合，不输出异常消息。
- 暂存文件写入前再次校验文件名必须在 `BundleContentPolicy.AllowedContentFiles` 中，清单只登记白名单内容文件；ZIP 打包仅包含暂存目录顶层文件。

## 3. PHI/秘密扫描规则

`SensitiveDataScanner` 对每个待打包文件（含 `manifest.json`）同时执行正则扫描与 JSON 结构化扫描，命中后按 `(file, category)` 去重排序，仅返回文件匿名标识与类别，不回显任何原始命中值。正则超时（250ms）按命中处理（Fail-Closed）；非合法 JSON 时仅依赖正则结果。

| 类别（`category`） | 覆盖特征 | 示例 |
|---|---|---|
| `phi_pattern` | DICOM PN 格式（`姓^名^中间名`）、SSN（`NNN-NN-NNNN`）、`patient name/id/identifier`、`medical record number`/`MRN`、`accession number`、`date of birth`/`birth date` 等标签键值；JSON 属性名 `patientName`、`patientId`、`mrn`、`accessionNumber`、`birthDate`、`ssn` 等 | `DOE^JOHN`、`accessionNumber=ACC-1` |
| `dicom_uid` | 标准 DICOM UID 根（`1.2.840.10008.*`）与 UUID 派生 UID（`2.25.<≥8 位数字>`）；JSON 属性名 `sopInstanceUid`、`studyInstanceUid`、`seriesInstanceUid`、`dicomUid` | `1.2.840.10008.5.1.4...`、`2.25.1234...` |
| `token_or_secret` | 网关 API 令牌（`ifg_<8位>_<64位十六进制>`）、`Bearer` 令牌、JWT、`password/passwd/pwd/secret/api_key/access_token/refresh_token/client_secret` 键值；JSON 属性名 `token`、`accessToken`、`refreshToken`、`apiKey`、`password`、`passwordHash`、`secret`、`bootstrapAdminPasswordHash`、`certificatePassword`、`authorization` 等 | `password=SuperSecret`、`Authorization: Bearer ...` |
| `private_key` | PEM 私钥块标记（`-----BEGIN ... PRIVATE KEY-----`）；JSON 属性名 `privateKey` | `-----BEGIN PRIVATE KEY-----` |
| `connection_string` | ADO.NET 风格键值连接串（`Host/Server=...;...`）、PostgreSQL URI（`postgres(ql)://user:pass@host`）；JSON 属性名 `connectionString` | `Host=db;Password=...` |

说明：

- 命中结果中的 `file` 仅使用包内相对名称或日志匿名名称，不使用绝对路径；`findings` 不含命中行号、片段或原值，便于安全地在 API 响应与审计中记录。
- 白名单内容自身必须不触发扫描，例如诊断包输出的配置键名（如 `Database:ConnectionString` 的键名）与规范化的时间/状态值不会命中；保留 `license.json` 不含签名与载荷，`configuration.json` 不含敏感值。
- 扫描在内存中对文件字节执行（UTF-8 解码），不对临时目录之外的路径进行递归扫描；原始日志目录中非 `.log` 文件不纳入摘要。

## 4. 审计与日志

| 动作 | 触发 | Outcome | Resource |
|---|---|---|---|
| `DIAGNOSTICS_BUNDLE_EXPORTED` | 扫描通过并成功打包返回 | `Success` | `diagnostics:bundle` |
| `DIAGNOSTICS_BUNDLE_BLOCKED` | 任一文件扫描命中并阻断 | `Denied` | `diagnostics:bundle` |

- 审计 `Actor` 取当前请求主体名（空白回退 `unknown` 并 trim）。
- 导出异常路径仅记录 `Diagnostics bundle export failed ({ExceptionType}).`（`Error` 级别，`ApiHostLog.DiagnosticsBundleFailed`），不输出异常消息或堆栈细节。
- 诊断包端点与审计记录不写入密码、连接字符串、令牌、私钥、客户信息、原始 UID 或 PHI。

## 5. 错误码

| 错误码 | HTTP | 含义 | 后续动作 |
|---|---|---|---|
| `DIAGNOSTICS_BUNDLE_BLOCKED` | 409 | 包内文件命中 PHI/UID/令牌/私钥/连接字符串扫描规则 | 查看 `findings` 中的文件与类别，清理来源数据后重试；不返回原始值 |
| `DIAGNOSTICS_BUNDLE_UNAVAILABLE` | 503 | 诊断包构建异常（如临时目录/IO 失败） | 检查服务日志 `Diagnostics bundle export failed` 与磁盘/临时目录可用性 |

## 6. 运维与已知限制

- 端点要求 `admin` 权限，建议仅通过本机回环或受控管理网络访问，并纳入代理访问日志审计；下载的 ZIP 本身仍包含配置键名、聚合指标等运维信息，应按内部敏感资料保管。
- 扫描基于正则与 JSON 属性名，无法识别所有自由文本形式的 PHI（例如非标准缩写、嵌在二进制文件中的 PHI）；因此诊断包仍采用白名单内容收集，不打包原始日志文件、原始 DICOM 对象或配置原文。
- 诊断包不包含脱敏前的指标明细、完整 DICOM 值、原始 UID（仅统计计数或丢弃）与连接凭据；如需排查具体对象请使用受控审计/对象查询接口。
- 当前仅扫描 `<DataRoot>/logs` 顶层 `*.log` 文件生成日志摘要；轮转归档子目录、压缩历史日志或外部日志系统不在本诊断包范围内。
- 临时目录在响应释放时清理；异常路径 `finally` 清理；如进程被强制终止可能残留系统临时目录下的 `ifgw-diagnostics-*` 目录，可由系统临时目录清理策略回收。
