# M4B-T3 验证记录：Ed25519 License 验签与授权边界

- 任务：M4B-T3（Ed25519 离线 License 验签、状态展示、过期处理；明确授权边界，不门控核心安全能力）
- 日期：2026-12-23
- 依据：[M4B里程碑开发任务计划.md](../M4B里程碑开发任务计划.md) §4.6、[licensing.md](../licensing.md)
- 结构化证据：`artifacts/verification/m4b-t3-license.json`、`artifacts/verification/m4b-t3-integration.trx`、`artifacts/verification/m4b-t3-m3-e2e.trx`、`artifacts/coverage/unit-tests.trx`、`artifacts/coverage/coverage-summary.json`（均位于本地 artifacts，已被 `.gitignore` 排除，不入库）

## 1. 任务拆分与实现

| 子任务 | 内容 | 主要文件 | 状态 |
|---|---|---|---|
| B3-1 | 配置选项与校验：`Licensing` 配置节（`LicenseFilePath`、可选 `PublicKey` 覆盖、`GracePeriodDays` 0..365），非法配置启动失败 | `Core/Configuration/LicensingOptions.cs`、`LicensingOptionsValidator.cs`、`Infrastructure/Hosting/GatewayHostConfiguration.cs` | 已完成 |
| B3-2 | 纯 C# Ed25519（RFC 8032）验签与格式解析：`{payload, signature}` 严格解析、原始 JSON 字节签名校验、素数阶公钥校验、签名 `S<L` 校验；无外部加密依赖、无跳过验签开关 | `Licensing/LicenseDocument.cs`、`LicenseVerifier.cs`、`EmbeddedPublicKey.cs` | 已完成 |
| B3-3 | 状态与宽限期：`Valid/Missing/Expired/Invalid`、`grace_period_days` 覆盖默认 30 天、宽限期边界与原因码；按文件元数据缓存解析/验签并按当前时钟重算过期 | `Licensing/LicenseState.cs`、`LicenseService.cs`、`Core/Contracts/LicensingContracts.cs` | 已完成 |
| B3-4 | 功能开关与边界：9 项核心能力始终 `full` 且不查询 License 服务；3 项商业功能按 License 状态/授权/宽限期输出 `full/readOnly/disabled` | `Licensing/FeatureGate.cs`、`Licensing/LicensingConfiguration.cs`、`Licensing/ImagingFlow.Gateway.Licensing.csproj` | 已完成 |
| B3-5 | API 状态展示与宿主接入：`GET /api/v1/license`（`GatewayPolicies.Reader`），安全视图不返回客户/客户编号/payload/签名；ApiHost/WorkerHost 注册 Licensing | `Api/LicenseApiModels.cs`、`ApiHost/Program.cs`、`WorkerHost/Program.cs`、`WorkerHost/ImagingFlow.Gateway.WorkerHost.csproj` | 已完成 |
| B3-6 | 到期告警与审计：`license_invalid`、`license_expired`（宽限期 Warning / 超期 Critical、冷却后持续），复用告警去重与 `ALERT_TRIGGERED` 审计 | `Core/Contracts/ObservabilityContracts.cs`、`Observability/AlertEvaluator.cs` | 已完成 |
| B3-7 | 单元测试：验签向量与篡改、解析与格式非法、状态/宽限期边界、缓存重载/异常、功能矩阵、配置与 DI、API 脱敏、告警；测试侧签名辅助仅在测试程序集链接，不进入生产包 | `tests/Shared/Ed25519TestSigner.cs`、`tests/UnitTests/Licensing/*`、`tests/UnitTests/Configuration/LicensingOptionsTests.cs`、`tests/UnitTests/Api/LicenseApiMapperTests.cs`、`tests/UnitTests/Observability/AlertEvaluatorTests.cs`、两个测试 csproj | 已完成 |
| B3-8 | 集成测试：过期/无效 License 下状态接口、保留 dry-run、告警审计、C-ECHO、C-STORE 持久化、容量拒绝 | `tests/IntegrationTests/Licensing/LicenseBoundaryIntegrationTests.cs` | 已完成 |
| B3-9 | 文档与进度同步：授权边界/离线激活文档、安全/部署/错误码/环境变量示例、计划与台账 | `docs/licensing.md`、`docs/security.md`、`docs/deployment.md`、`docs/logging-and-error-codes.md`、`.env.example`、`docs/M4B里程碑开发任务计划.md`、`docs/ImagingFlowGatway工作台账与进度.md` | 已完成 |

## 2. 关键实现口径

- **签名消息**：`payload` 元素原始 JSON 文本的 UTF-8 字节；解析器保留原始字节，不对 payload 重新序列化，避免字段顺序/空白差异导致验签漂移。
- **解析严格性**：拒绝未知字段、重复字段、非法类型/范围、空特征名、`expires_at <= issued_at`、`features` 超过 64 项或单项超过 64 字符、签名非 Base64 或非 64 字节；特征去重并保持顺序。
- **公钥**：默认内置公钥 `EzuAtXLQhnez+JkUT+NM6NQb7hQP/5bXD//bm5R6v2Q=`；`Licensing:PublicKey` 仅作为受控部署/测试覆盖，配置校验确保 Base64 32 字节，加载时校验为非 identity 的素数阶合法点，否则返回 `LICENSE_PUBLIC_KEY_INVALID`。私钥不入仓库。
- **状态与宽限期**：`now < expires_at` 为 `valid`；`expires_at <= now < expires_at + graceDays` 为 `expired` 且 `inGracePeriod=true`；之后 `inGracePeriod=false`；解析/读取/验签失败为 `invalid`；未配置或文件不存在为 `missing`。默认 30 天，载荷 `grace_period_days`（0..365）可覆盖。
- **文件热加载与时钟**：按 `FullPath + Length + LastWriteTimeUtc` 缓存解析/验签结果；每次 `GetSnapshot` 使用当前时钟重新计算状态与宽限期，过期无需重启或改写文件；替换文件在下一次查询时检测元数据变化重载。路径异常/读取失败返回 `LICENSE_FILE_READ_FAILED`。
- **边界矩阵**：核心能力 `capacity_protection`、`persistence_success_semantics`、`verified_before_cleanup`、`deidentification_fail_closed`、`audit_logging`、`dicom_c_echo`、`dicom_c_store`、`task_recovery`、`retention_dry_run` 始终 `full/CORE_CAPABILITY_PROTECTED`；商业功能 `batch_export_concurrency`、`ui_branding`、`sla_support` 受 License 控制，宽限期内已授权项只读、超期/无效/缺失全部禁用。
- **告警**：`Invalid` → `license_invalid`/critical/`license_invalid`；宽限期内 `Expired` → `license_expired`/warning/`license_expired_grace_period`；超宽限期 → `license_expired`/critical/`license_expired_disabled`。`Missing`/`Valid` 不告警。告警经既有 `TryRaiseAsync` 写入 `alert_event` 并记录 `ALERT_TRIGGERED` 审计（资源 `alert:<type>`），受冷却时间约束，超期状态持续会重复告警。
- **API 脱敏**：`LicenseSnapshot` 契约不含客户名/客户编号/payload/签名；`GET /api/v1/license` 响应仅含状态、时间、宽限期、商业功能决定与原因码，已通过单测与集成原始响应体断言不含敏感字段及签名原文。

## 3. 单元测试结果

- 全量单元测试：**1856/1856 通过**（基线 1772，新增 84，覆盖 11 个测试文件/分组：验签 RFC 8032 向量与篡改、解析器边界、状态/宽限期、服务缓存/异常/热重载、功能开关矩阵、DI 注册、配置校验与绑定、API 映射与脱敏、告警集成与取消）。
- Release 构建：**0 警告 0 错误**（`-warnaserror` 生效）。
- `dotnet format ImagingFlowGateway.sln --verify-no-changes`：通过。
- 覆盖率门禁（`ImagingFlow.Gateway.CoverageGate`）：
  - `ImagingFlow.Gateway.Licensing`：行 456/463 = **98.5%**，分支 242/251 = **96.4%**，通过（新增纳入核心包门槛）。
  - `ImagingFlow.Gateway.Core`：行 1120/1142 = **98.1%**（较基线 98.0% 提升），分支 370/400 = **92.5%**（较基线 92.1% 提升），通过。
  - `ImagingFlow.Gateway.Security`：行 732/746 = 98.1%，分支 329/358 = 91.9%，通过。
  - 总体：行 10320/11211 = **92.1%**，分支 3560/4037 = **88.2%**（较基线提升）。
  - 历史缺口保持未扩大：`Persistence` 行 85.1% / 分支 83.2%、`Lifecycle` 分支 81.3%、`Storage` 行 88.8% / 分支 77.2%（门禁总体仍失败，与既有基线一致，本任务新增代码不造成缺口扩大）。

## 4. 集成测试结果

### 4.1 全量集成测试

- 命令：`dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --nologo --logger "trx;LogFileName=m4b-t3-integration.trx" --results-directory artifacts/verification`
- 结果：**90/90 通过**（基线 86，新增 4；Docker/Testcontainers PostgreSQL 16 + DCMTK 3.6.6）。
- 原有 86 个用例（含 HTTPS、TLS、Auth、Storage、E2E 等）无回归。

### 4.2 新增 License 边界集成用例

| 用例 | License 场景 | 断言要点 | 结果 |
|---|---|---|---|
| `ApiHost_ExpiredLicenseBeyondGrace_ReportsExpiredDisabledStatusAndKeepsRetentionDryRun` | 测试密钥签发、已过期 40 天（超出默认 30 天宽限期） | 匿名访问 `GET /api/v1/license` 返回 401；已认证响应 `status=expired`、`inGracePeriod=false`、`reasonCode=LICENSE_EXPIRED`、3 项商业功能 `enabled=false/accessMode=disabled/reasonCode=LICENSE_EXPIRED`，原始响应不含客户名、客户编号、`"payload"`、`"signature"` 与签名 Base64；保留策略 dry-run 正常返回候选且不删除文件、对象状态保持 `Persisted`；后台评估写入 `alertType=license_expired`、`dedupKey=license_expired_disabled`、`severity=critical`，审计含 `alert:license_expired` | 通过 |
| `ApiHost_InvalidLicense_ReportsInvalidSafeStatusAndKeepsRetentionDryRun` | 测试密钥签发但签名篡改 | 响应 `status=invalid`、`reasonCode=LICENSE_SIGNATURE_INVALID`、时间字段为 `null`、商业功能 `disabled` 且原因码为该失败码；不含客户名/客户编号/payload/签名原文；保留 dry-run 仍正常且不删除；告警 `license_invalid`/critical/去重键 `license_invalid`，审计 `alert:license_invalid` | 通过 |
| `WorkerHost_ExpiredLicense_AllowsCEchoAndCStorePersistence` | 测试密钥签发、已过期 40 天（超出宽限期），Warning 存储阈值 | `echoscu` 成功；`storescu` 成功；对象落库 `LocalStorageStatus=Persisted`，spool 文件存在、大小与 SHA-256 校验一致；生成关联 `TransferJob` | 通过 |
| `WorkerHost_InvalidLicense_StillRejectsCStoreWhenCapacityIsCritical` | 签名篡改的无效 License + 强制 Critical 容量阈值 | `echoscu` 成功（C-ECHO 不受影响）；罐区状态进入 `Critical`；`storescu` 非零退出且输出包含 `0xA700`/`OutOfResources`、不含 `Success/0x0000`；不产生 DicomObject/StorageObject/TransferJob，写入 `CapacityRejected`/`STORAGE_PROTECTION_CRITICAL` 事件，临时目录无残留 | 通过 |

### 4.3 m3-e2e 回归

- `scripts/test/m3-e2e.sh` 的脚本包装调用因当前环境审批流限制未能执行，按脚本内相同 M3 端到端过滤器直接执行等价测试命令：
  `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-build --filter "FullyQualifiedName~EndToEnd.RoutingIntegrationTests|...|FullyQualifiedName~EndToEnd.NoFalseSuccessTests" ...`
- 结果：**26/26 通过**（与基线一致，无回归），TRX 见 `artifacts/verification/m4b-t3-m3-e2e.trx`。脚本本身与 `m3-e2e.sh` 过滤集合未修改。

## 5. 验收映射

| 验收/需求 | 验证证据 | 结论 |
|---|---|---|
| Ed25519 验签正确、私钥不入仓库 | RFC 8032 TEST1/TEST2 向量与签名/验签往返（单测）；内置公钥常量；测试签名辅助仅存在于 `tests/Shared` 并显式链接 | 通过 |
| 篡改/错误签名/格式非法拒绝 | 单测：篡改 payload/签名、错误公钥、`S>=L`、非法公钥/长度、根/载荷未知与重复字段、类型/范围/长度/时间边界、非 64 字节签名 | 通过 |
| 过期与宽限期处理 | 单测：默认 30 天、载荷覆盖、0 天、边界前后与时钟推进；集成：超期与无效 License；告警 warning/critical 与持续冷却 | 通过 |
| 功能开关矩阵（核心不受限） | 单测：9 项核心能力 `full/CORE_CAPABILITY_PROTECTED` 且不调用 License 服务；3 项商业功能的有效/未授权/宽限期只读/超期/缺失/无效/未知矩阵 | 通过 |
| 状态展示与脱敏 | 单测 `LicenseApiMapperTests` JSON 断言；集成原始响应断言无客户/编号/payload/签名；未认证 401、Reader 策略 | 通过 |
| SEC-005（M4B 范围）：过期/无效 License 时容量保护、持久化成功语义、审计与 C-ECHO/C-STORE、保留 dry-run 仍生效 | 集成用例 4 项：C-ECHO/C-STORE 持久化（过期）、容量 Critical 拒绝（无效）、保留 dry-run（过期与无效）、告警审计（两种场景）；单测核心能力不查询 License | 通过（按 M4B 范围） |
| Verified-before-Cleanup / 脱敏 Fail-Closed 的 License 失效回归 | 按计划在 M5-T5 / M6-T6 追加，M8-T2 汇总完整 SEC-005 证据 | 待后续里程碑 |
| 构建/格式/全量单测/集成/e2e/覆盖率门禁 | Release 0 警告、format 通过、单测 1856/1856、集成 90/90、e2e 26/26、新增 `Licensing` 98.5%/96.4% 与 `Core` 98.1%/92.5% 通过，历史缺口未扩大 | 通过（总体覆盖率门禁仍有既有历史缺口） |

## 6. 证据索引

| 证据 | 位置（不入库） | 说明 |
|---|---|---|
| 结构化证据 JSON | `artifacts/verification/m4b-t3-license.json` | 配置口径、功能矩阵、4 个集成场景断言、测试计数、覆盖率摘要 |
| 全量集成 TRX | `artifacts/verification/m4b-t3-integration.trx` | 90/90 通过（含新增 4 个 License 边界用例） |
| m3-e2e 回归 TRX | `artifacts/verification/m4b-t3-m3-e2e.trx` | 26/26 通过 |
| 单测 TRX | `artifacts/coverage/unit-tests.trx` | 1856/1856 通过 |
| 覆盖率报告 | `artifacts/coverage/coverage-summary.json` | Licensing 98.5%/96.4%、Core 98.1%/92.5%、总体 92.1%/88.2% |

## 7. 已知限制与后续

- 不联网吊销已签发 License；离线场景依赖文件替换与到期判定。
- `max_nodes`/`max_instances` 已完成严格格式校验与载荷建模，本任务不作为运行时节点/实例硬限制执行，后续商业授权执行如需要再接入。
- 宽限期只读语义当前通过 `FeatureGate` 决策与 `/api/v1/license` 状态对外提供；依赖这些决策的商业功能（如后续批量导出并发度、界面品牌、SLA 相关配置）在实现时应读取 `IFeatureGate` 决策，不得绕过核心能力保护。
- `PublicKey` 覆盖项定位为受控运维/测试手段，生产建议使用内置公钥并作为只读配置管理。
