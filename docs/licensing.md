# 离线 License 授权与边界说明（M4B-T3）

本文档说明 ImagingFlow Gateway 的 Ed25519 离线 License 文件格式、验签实现、配置与离线激活流程、到期/宽限期处理、管理 API 状态展示以及授权边界矩阵。验证记录见 [m4b-t3-license.md](verification/m4b-t3-license.md)，安全总览见 [security.md](security.md)，部署与升级见 [deployment.md](deployment.md)。

## 1. 设计原则

- **离线验签**：License 为本地 JSON 文件，使用 Ed25519（RFC 8032）公钥验签，运行时不访问授权服务器。
- **不门控核心安全能力**：容量保护、持久化成功语义、Verified-before-Cleanup、脱敏 Fail-Closed 校验、审计、C-ECHO/C-STORE、任务恢复与保留 dry-run 在 License 缺失/过期/无效时保持原有行为（SEC-005 边界）。
- **商业功能受控**：`batch_export_concurrency`、`ui_branding`、`sla_support` 按 License 状态与已授权特性启用、只读或关闭。
- **不提供绕过开关**：不存在“跳过验签”或“强制有效”的配置项；公钥覆盖仅用于受控部署或自动化测试，且仍完整执行 Ed25519 验签与素数阶公钥校验。
- **最小暴露**：管理 API 仅返回状态/时间/宽限期/商业功能决定/原因码，不返回客户名、客户编号、原始 payload 或签名。

## 2. License 文件格式

文件为 UTF-8 JSON，根对象仅允许两个字段：

```json
{
  "payload": {
    "license_id": "lic-2026-acme-001",
    "customer": "ACME Hospital",
    "issued_at": "2026-12-01T00:00:00Z",
    "expires_at": "2027-12-01T00:00:00Z",
    "features": ["batch_export_concurrency", "ui_branding"],
    "max_nodes": 100,
    "max_instances": 2,
    "grace_period_days": 30
  },
  "signature": "<Base64 编码的 64 字节 Ed25519 签名>"
}
```

### 2.1 必需与可选字段

| 字段 | 类型与约束 |
|---|---|
| `license_id` | 必需，非空字符串，长度 ≤ 128 |
| `customer` | 必需，非空字符串，长度 ≤ 256 |
| `issued_at` | 必需，ISO-8601 时间字符串（按 UTC 解析） |
| `expires_at` | 必需，必须晚于 `issued_at` |
| `features` | 必需，字符串数组，最多 64 项、单项长度 ≤ 64、项不得为空白；重复项按首次出现顺序去重 |
| `max_nodes` | 必需，整数，1..1,000,000 |
| `max_instances` | 必需，整数，1..1,000,000 |
| `grace_period_days` | 可选，整数，0..365；缺省时使用 `Licensing:GracePeriodDays`（默认 30） |

解析器严格拒绝：未知字段、重复 JSON 字段、字段类型错误、超出范围/长度、`expires_at <= issued_at`、非法时间格式、无效 Base64 或非 64 字节签名。任何格式问题返回 `LICENSE_FORMAT_INVALID`。

### 2.2 签名消息与签发规则

- 签名算法：Ed25519（RFC 8032），公钥 32 字节原始编码，签名 64 字节。
- **签名消息是 `payload` 元素原始 JSON 文本的 UTF-8 字节**（等价于 `payloadElement.GetRawText()`），不包含外层 `payload`/`signature` 字段。
- 解析器保留 JSON 中 `payload` 的原始字节用于验签；因此签发与部署时必须保证同一份文件字节不变。建议签发工具输出紧凑 JSON 并原样分发，不要重新格式化或压缩。
- 验签还要求签名 `S < L`（群阶），公钥为合法非 identity 的素数阶点（`[L]A == identity`）；不合法公钥统一返回 `LICENSE_PUBLIC_KEY_INVALID`。
- **私钥永不进入仓库、构建产物或诊断包**。签发由离线受控工具/HSM 完成，仓库仅保存内置公钥（`EmbeddedPublicKey.Base64`）。

### 2.3 签发与离线激活流程

1. 离线环境或受控签发机生成 Ed25519 密钥对；私钥仅保存在签发端安全介质（HSM/离线机），公钥 32 字节 Base64 用于构建内置公钥或受控覆盖。
2. 根据客户合同生成 payload，按第 2.1 节校验字段，并将 `payload` 原始 JSON 字节用私钥签名得到 64 字节签名。
3. 生成 `{"payload":...,"signature":"..."}` 文件，建议命名为只读文件（例如 `/etc/imagingflow-gateway/license.json`，权限 `0400` 或 `0440` 且属主为服务用户）。
4. 在目标实例设置 `Licensing__LicenseFilePath` 指向该文件；使用内置公钥时无需其他配置，受控覆盖时额外设置 `Licensing__PublicKey`（Base64 32 字节）。
5. 重启服务使配置生效；之后替换 License 文件时，服务按文件全路径、长度与最后写入时间检测变更并在下一次查询/评估时重新解析与验签，无需重启。到期状态完全按当前时钟重新计算，也不依赖重启。
- 原子替换建议：先写同目录临时文件并设置权限，再 `mv` 覆盖，避免读取到半个文件。

## 3. 配置项

配置节：`Licensing`。

| 配置键 | 环境变量 | 默认值 | 说明 |
|---|---|---|---|
| `Licensing:LicenseFilePath` | `Licensing__LicenseFilePath` | 空 | License JSON 路径；空白、文件不存在或路径不是普通文件时为 `Missing` |
| `Licensing:PublicKey` | `Licensing__PublicKey` | 空（使用内置公钥） | 可选 Base64 32 字节 Ed25519 公钥覆盖；必须能解码为 32 字节，否则启动校验失败；密码学合法性在加载时检查，非法则已有 License 文件判定 `Invalid`（`LICENSE_PUBLIC_KEY_INVALID`） |
| `Licensing:GracePeriodDays` | `Licensing__GracePeriodDays` | `30` | 默认宽限期天数，范围 0..365；载荷 `grace_period_days` 优先 |

启动时 `GatewayHostConfiguration.BindLicensingOptions` 校验范围与 Base64 长度，非法配置启动失败并输出去敏可读错误。ApiHost 与 WorkerHost 均注册 `Licensing` 模块。

## 4. 状态、宽限期与原因码

### 4.1 状态判定

| 状态 | 条件 | 原因码（`reasonCode`） |
|---|---|---|
| `Missing` | 未配置路径、文件不存在、路径为目录 | `LICENSE_MISSING` |
| `Valid` | 验签通过且 `now < expires_at` | `LICENSE_VALID` |
| `Expired` | 验签通过且 `now >= expires_at`；宽限期结束时间为 `expires_at + gracePeriodDays` | 宽限期内 `LICENSE_EXPIRED_GRACE_PERIOD`；超出宽限期 `LICENSE_EXPIRED` |
| `Invalid` | 读取失败、格式非法、验签失败、公钥非法 | `LICENSE_FILE_READ_FAILED` / `LICENSE_FORMAT_INVALID` / `LICENSE_SIGNATURE_INVALID` / `LICENSE_PUBLIC_KEY_INVALID` |

宽限期边界：`expires_at <= now < expires_at + graceDays` 时 `Expired` 且 `inGracePeriod=true`；`now >= graceEndsAt` 后 `Expired` 且 `inGracePeriod=false`。宽限期为 0 天时到期立即关闭商业功能。时间统一为 UTC。

### 4.2 告警与审计

API 告警评估器在每次 `AlertEvaluator.EvaluateAsync` 中评估 License（受既有告警冷却与去重约束）：

| 场景 | 告警类型 | 严重级别 | 去重键 | 审计资源 |
|---|---|---|---|---|
| `Invalid` | `license_invalid` | `critical` | `license_invalid` | `alert:license_invalid` |
| `Expired` 宽限期内 | `license_expired` | `warning` | `license_expired_grace_period` | `alert:license_expired` |
| `Expired` 超出宽限期 | `license_expired` | `critical` | `license_expired_disabled` | `alert:license_expired` |

`Missing` 与 `Valid` 不产生告警。过期后即使超出宽限期，只要状态持续为 `Expired`，评估器会在冷却到期后继续告警（持续告警）；`Invalid` 与超出宽限期的 `Expired` 均为 `critical`。告警写入 `alert_event` 并记录 `ALERT_TRIGGERED` 审计。宽限期只读期间商业功能保持 `readOnly`，不会覆盖或绕过核心安全能力。

## 5. 功能边界矩阵

### 5.1 核心能力（始终开启，不受 License 门控）

判定结果为 `enabled=true`、`accessMode=full`、`reasonCode=CORE_CAPABILITY_PROTECTED`，且 `FeatureGate` 不查询 License 服务：

| 能力标识 | 说明 |
|---|---|
| `capacity_protection` | 存储容量预留、Warning/Critical 拒绝与恢复 |
| `persistence_success_semantics` | C-STORE 成功语义：先持久化并可验证后才返回成功 |
| `verified_before_cleanup` | 远端副本校验通过后才允许受保护清理（M5-T5 追加 License 失效回归） |
| `deidentification_fail_closed` | 脱敏校验失败即拒绝（M6-T6 追加 License 失效回归） |
| `audit_logging` | 认证、授权、操作与告警审计 |
| `dicom_c_echo` | C-ECHO 连通性校验 |
| `dicom_c_store` | C-STORE 接收与落盘 |
| `task_recovery` | 启动 reconciliation、租约回收与任务恢复 |
| `retention_dry_run` | 保留策略 dry-run 判定与报告 |

### 5.2 商业功能（受 License 控制）

| 功能标识 | `Valid` 已授权 | `Valid` 未授权 | `Expired` 宽限期内已授权 | `Expired` 宽限期内未授权 | `Expired` 超出宽限期 / `Invalid` / `Missing` |
|---|---|---|---|---|---|
| `batch_export_concurrency` | `full` / `LICENSE_FEATURE_ENABLED` | `disabled` / `LICENSE_FEATURE_NOT_GRANTED` | `readOnly` / `LICENSE_EXPIRED_GRACE_PERIOD` | `disabled` / `LICENSE_FEATURE_NOT_GRANTED` | `disabled`，原因码取状态原因码（`LICENSE_EXPIRED`、`LICENSE_SIGNATURE_INVALID` 或 `LICENSE_MISSING`） |
| `ui_branding` | 同上 | 同上 | 同上 | 同上 | 同上 |
| `sla_support` | 同上 | 同上 | 同上 | 同上 | 同上 |

未知功能标识返回 `disabled` / `LICENSE_UNKNOWN_FEATURE`；空白功能名在程序内部契约中直接抛参数异常。

## 6. 管理 API 状态展示

路由：`GET /api/v1/license`，要求已认证且具备 Reader 或更高权限（未认证返回 401/RFC 7807 错误体）。响应示例：

```json
{
  "status": "expired",
  "inGracePeriod": true,
  "issuedAt": "2025-12-01T00:00:00+00:00",
  "expiresAt": "2026-12-01T00:00:00+00:00",
  "gracePeriodEndsAt": "2026-12-31T00:00:00+00:00",
  "features": [
    { "feature": "batch_export_concurrency", "enabled": true, "accessMode": "readOnly", "reasonCode": "LICENSE_EXPIRED_GRACE_PERIOD" },
    { "feature": "ui_branding", "enabled": false, "accessMode": "disabled", "reasonCode": "LICENSE_FEATURE_NOT_GRANTED" },
    { "feature": "sla_support", "enabled": false, "accessMode": "disabled", "reasonCode": "LICENSE_FEATURE_NOT_GRANTED" }
  ],
  "reasonCode": "LICENSE_EXPIRED_GRACE_PERIOD"
}
```

- `status` 映射为 `missing` / `valid` / `expired` / `invalid`；`accessMode` 映射为 `full` / `readOnly` / `disabled`。
- `Missing` 与 `Invalid` 时 `issuedAt`、`expiresAt`、`gracePeriodEndsAt` 为 `null`，商业功能均为 `disabled`。
- 响应不含 `customer`、`license_id`、`payload`、`signature` 或公钥材料；结构化审计与日志同样不记录原始 payload 或签名。

## 7. 到期处理与运维操作

1. **宽限期内（`Expired` + `inGracePeriod=true`）**：商业功能对已授权项为只读，产生 `warning` 级 `license_expired` 告警；核心能力不受影响。此时安排续期：离线签发新 License，按第 2.3 节原子替换并观察状态变为 `valid`。
2. **宽限期结束（`Expired` + `inGracePeriod=false`）**：商业功能全部关闭，产生 `critical` 级 `license_expired` 告警并在冷却后持续；核心能力继续按既有安全语义运行。
3. **无效/损坏（`Invalid`）**：商业功能关闭，产生 `critical` 级 `license_invalid` 告警；检查文件权限、传输损坏、字段变更或公钥配置是否匹配。不得通过禁用验签绕过，应修复文件或配置。
4. **缺失（`Missing`）**：商业功能关闭但不产生告警；配置 `Licensing:LicenseFilePath` 后生效。
5. 轮换公钥：仅在内置公钥更新版本中随发布替换代码；受控部署可用 `Licensing__PublicKey` 临时覆盖，但应视为敏感配置管理项并审计变更。当前内置公钥为公开信息（`EzuAtXLQhnez+JkUT+NM6NQb7hQP/5bXD//bm5R6v2Q=`），对应私钥不在仓库中。

## 8. 验证与限制

- 单元测试覆盖：RFC 8032 测试向量、合法签名、篡改 payload/签名、错误公钥、格式非法、重复/未知字段、状态与宽限期边界、文件变更重载、文件异常、功能矩阵、配置校验与 DI、API 映射脱敏、告警与冷却。
- 集成测试覆盖：过期（超出宽限期）与无效 License 下 `GET /api/v1/license` 安全状态、保留 dry-run 不受影响、`license_expired` / `license_invalid` 告警与审计；WorkerHost 在过期 License 下 C-ECHO 与 C-STORE 持久化成功；无效 License 下容量 Critical 仍以 `0xA700` 拒绝且不落库。
- 验证命令与结果见 [m4b-t3-license.md](verification/m4b-t3-license.md)；结构化证据输出在 `artifacts/verification/`（不入库）。
- **SEC-005 范围说明**：M4B-T3 验证当前已存在的核心安全能力在 License 失效时不受门控；`verified_before_cleanup` 的完整清理门禁断言在 M5-T5 追加回归，`deidentification_fail_closed` 在 M6-T6 追加回归，完整 SEC-005 证据由 M8-T2 汇总。
- 已知限制：运行时不联网吊销已签发 License；`max_nodes`/`max_instances` 作为载荷字段严格校验并保留给后续授权执行扩展，当前 M4B-T3 不据此限制节点注册或实例并发，仅作为商业功能授权边界与后续任务输入。
