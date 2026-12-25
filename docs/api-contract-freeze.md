# API 与配置契约冻结清单（V1.0）

- **冻结版本：** 1.0.0（M8-T1）
- **冻结日期：** 2026-12-25
- **适用范围：** V1.0.0 发布候选与后续 V1.0.x 补丁；破坏性变更推迟至 V1.1 并按 [api-changelog.md](api-changelog.md) 登记。
- **唯一契约基线：** `contracts/` 下的五份快照文件；本文档为其人工导读与冻结说明。
- **自动校验：**
  - `bash scripts/ci/check-contracts.sh`：比对错误码、审计动作、端点、配置键快照（CI `build_and_static_checks` 执行）。
  - `tests/IntegrationTests/Api/ApiContractSnapshotIntegrationTests.cs`：启动 ApiHost 抓取 `/openapi/v1.json`，规范化后与 `contracts/openapi-v1.snapshot.json` 比对（CI `integration_tests` 执行）。
  - 任一快照与源码不一致且未声明更新即失败。

---

## 1. 冻结范围

| 类别 | 冻结内容 | 基线文件 |
|---|---|---|
| HTTP 路由 | `/api/v1` 管理端点、`/health/*`、`/login`、`/logout` 与 OpenAPI 3.1.1 文档（含请求/响应 schema） | `contracts/endpoints.snapshot.txt`、`contracts/openapi-v1.snapshot.json` |
| 错误码 | 管理 API 错误码、License/保留/清理原因码、TLS/存储/导出/映射错误码；统一错误响应体 `{ code, message, details }`（`details` 恒为字符串数组） | `contracts/error-codes.snapshot.txt` |
| 审计动作 | 认证、传输任务、归档/清理、诊断包、告警、导出/映射等审计动作常量与事件字面值 | `contracts/audit-actions.snapshot.txt` |
| 配置键 | `Gateway`、`Dicom`（含 `Compatibility`）、`Database`、`Auth`、`Storage`（含 `Archive`）、`Delivery`、`Research`、`Observability`、`Backup`、`Licensing`、`Security:Https`、`Security:Tls` 的节名、键名与类型 | `contracts/config-keys.snapshot.txt` |
| 数据库迁移 | EF Core 迁移版本链（只向前；V1.0 不回退已发布迁移） | 第 7 节 |
| 导出文件 | `manifest.csv` 列、`deidentification-report.json` 字段与包内布局 | 第 8 节 |

未列入冻结范围：内部 C# 类型/方法签名、HTML 结构与非契约性文案、日志文本细节（日志字段规范见 [logging-and-error-codes.md](logging-and-error-codes.md)）、性能指标（见各验证记录）。

---

## 2. 快照基线（M8-T1 生成）

| 快照 | 条目数 | SHA-256 |
|---|---|---:|
| `contracts/endpoints.snapshot.txt` | 68 | `61c4db6d0dc6dee4d8474271dc9f060b2d7f5954ccb9e3bf59340177ec768b36` |
| `contracts/error-codes.snapshot.txt` | 182 | `f59d15b9977e7f669a89a5a982568c619814f51b3116f515894ccea06e5cd24e` |
| `contracts/audit-actions.snapshot.txt` | 45 | `e9fe90a82fbf0e0bfdb9a04bfc69bbb2621ee3e21d03112d9e75bc298e3af6c5` |
| `contracts/config-keys.snapshot.txt` | 101 | `8fe50e2b93e60e54292f5fe6ff59763d412248ba300eaaaecb65d1b3aaf8131e` |
| `contracts/openapi-v1.snapshot.json` | OpenAPI 3.1.1 | `f963c02667f8b2df1e902181b37d41db08b27ddd7ade65adf75eb8eccf91f2aa` |

- 快照生成规则：`scripts/ci/contract_snapshot.py` 扫描 `src/**/*.cs`（排除 `bin/`、`obj/`）提取常量/属性/映射；OpenAPI 由集成测试启动真实 ApiHost 生成，键排序规范化后输出。
- 快照比对是“未声明变更即失败”的机器门禁；任何差异必须同步 [api-changelog.md](api-changelog.md)、本文件与 [release-notes-1.0.md](release-notes-1.0.md)/[migration-guide.md](migration-guide.md)。
- `contracts/endpoints.snapshot.txt` 同时记录字面映射（`GET /api/v1/...`）与路由常量（`ROUTE /api/v1/...`，来自 `*ApiContract` 常量并在 ApiHost 映射）。

---

## 3. 认证与授权契约

- **认证方式：** Cookie 会话（`POST /login` 表单登录，`POST /logout` 退出）、API Key（`X-Api-Key` 请求头，`/api/v1/auth/tokens` 管理）、`GET /api/v1/auth/me` 返回当前主体。
- **角色策略：** `Admin`、`Operator`、`Reader`、`Auditor`、`ResearchExporter`（JSON/契约中为 `research_exporter`）；未认证 401，越权 403 并写 `auth.authorization.denied` 审计。
- **敏感边界：**
  - 映射访问与重标识仅允许 `Research:MappingAccessRoles` 指定角色（默认 `admin`），重标识默认禁用（403 `REIDENTIFY_DISABLED`）。
  - 配置导出/备份/诊断包不得输出密码、连接串凭据、私钥、密钥环、`deident_mapping` 明文或 License 载荷。
  - License 失效不门控核心临床安全能力（接收、存储、容量保护、C-ECHO/C-STORE、清理判定等），仅影响商业功能；详见 [licensing.md](licensing.md) 与 [compliance-boundary.md](compliance-boundary.md)。

---

## 4. 错误响应与错误码冻结

- **统一错误体：** `{ "code": "...", "message": "...", "details": [] }`；`details` 恒为字符串数组。4xx/5xx 均遵循此结构（诊断包扫描阻断额外返回仅含匿名 `file` 与 `category` 的 `findings`）。
- **分页/排序契约：** 列表端点统一使用 `page`（默认 1）、`pageSize`（默认 50，1–200）与响应 `{ items, page, pageSize, total }`；`sort` 仅接受白名单字段与 `asc|desc`，非法返回对应 `*_QUERY_INVALID` 或 `QUERY_INVALID`（400）。
- **错误码清单：** 182 条冻结项见 [附录 A](#附录-a错误码快照182-条) 与 `contracts/error-codes.snapshot.txt`。分类覆盖：
  - 通用/校验：`VALIDATION_FAILED`、`QUERY_INVALID`、`AUTH_VALIDATION_FAILED`、`CONFIG_INVALID`；
  - 认证与用户：`AUTH_*`、`AUTHENTICATION_REQUIRED`、`FORBIDDEN` 等；
  - 节点/路由/对象/任务：`NODE_*`、`ROUTE_*`、`OBJECT_*`、`JOB_*`；
  - 存储/清理/归档：`STORAGE_*`、`CLEANUP_*`、`ARCHIVE_*`、`REMOTE_STORAGE_*`；
  - 备份恢复：`BACKUP_*`、`RESTORE_*`；
  - License：`license_*` 原因码与告警原因；
  - 脱敏/科研导出：`PROFILE_*`、`RESEARCH_*`、`EXPORT_*`、`MAPPING_*`、`REIDENTIFY_DISABLED`、`DEID_*`；
  - 诊断/指标/告警/TLS：`DIAGNOSTICS_*`、`METRICS_*`、`ALERT_*`、`TLS_*`。
- 新增错误码必须更新契约快照并在 [logging-and-error-codes.md](logging-and-error-codes.md) 登记；不得复用既有码表达不同语义。

---

## 5. 审计动作冻结

- 45 条冻结项见 [附录 B](#附录-b审计动作快照45-条) 与 `contracts/audit-actions.snapshot.txt`；包含认证（`auth.*`）、传输任务（`TRANSFER_JOB_*`/`C_STORE_*`）、归档清理（`ARCHIVE_*`/`LOCAL_OBJECT_DELETED`/`CLEANUP_*`/`CLEANUP_SKIPPED`）、诊断包（`DIAGNOSTICS_BUNDLE_*`）、告警（`ALERT_TRIGGERED`）、政策与宽容解析（`STORAGE_POLICY_CHANGED`、`PERMISSIVE_PARSING_USED`）、导出与映射（`EXPORT_*`、`DEIDENT_MAPPING_ACCESS`、`REIDENTIFY_REQUESTED`、`DEID_BURNED_IN_OVERRIDE`）。
- 审计记录字段（`actor`、`action`、`resource`、`outcome`、`occurredAt`、`details` 等）与敏感字段脱敏规则以 `docs/logging-and-error-codes.md` 为准；审计动作名称变更属于破坏性契约变更。

---

## 6. 配置键冻结

- 101 条冻结项（节名 + 键名 + 类型）见 [附录 C](#附录-c配置键快照101-条) 与 `contracts/config-keys.snapshot.txt`。
- 配置通过 `appsettings.json` 与环境变量（`__` 分隔层级，如 `Storage__Archive__Enabled`）提供；启动时严格校验，非法直接失败退出。默认值以源码与各配置文档为准（[deployment.md](deployment.md)、[operations.md](operations.md)、[storage-capacity-planning.md](storage-capacity-planning.md)、[anonymization-and-research-export.md](anonymization-and-research-export.md) 等）。
- 冻结规则：键名或类型变更属破坏性变更；新增可选键需默认值保持既有行为并同步 [migration-guide.md](migration-guide.md) 与快照。

---

## 7. 数据库迁移版本冻结

按迁移链顺序（`src/ImagingFlow.Gateway.Modules/Persistence/Migrations`）：

1. `20261220053914_InitialCreate`
2. `20261222004705_AddStorageProtectionSchema`
3. `20261222020047_AddTransferJobStateMachine`
4. `20261222072546_AddRoutingDecisionPersistence`
5. `20261222104456_AddAuthPersistence`
6. `20261222144350_AddAlertEvents`
7. `20261223072042_AddDicomNodeUseTls`
8. `20261225025451_AddStorageLifecycleSchema`
9. `20261225053759_M6ResearchSchema`

- 冻结约束：V1.0.0 从空库执行 `--migrate` 必须到达 `M6ResearchSchema`；迁移只向前，升级后不可用旧二进制直接回退迁移，回滚以备份恢复为准（见 [deployment.md](deployment.md)、[migration-guide.md](migration-guide.md)）。
- 迁移版本同时写入备份 `manifest.json` 的 `migrationVersion`，恢复前置检查拒绝目标库迁移版本高于备份版本。

---

## 8. 导出文件字段冻结

### 8.1 `manifest.csv`（UTF-8，LF，表头固定 10 列）

```text
anon_patient_key,anon_study_uid,anon_series_uid,anon_sop_uid,modality,body_part,shifted_study_date,relative_path,file_size_bytes,sha256
```

- 行按 `relative_path` 排序；`sha256` 为对象文件字节 SHA-256（小写 hex）。
- 不含原始患者标识、原始 UID 或映射表内容；未通过 Fail-Closed 校验的项不得进入清单。

### 8.2 `deidentification-report.json`（UTF-8，缩进 JSON）

字段冻结如下：

| 字段 | 类型 | 说明 |
|---|---|---|
| `export_job_id` | string(GUID) | 导出任务 ID |
| `generated_at_utc` | string(ISO-8601) | 报告生成时间（UTC，`O` 格式） |
| `profile_name` | string | Profile 名称 |
| `profile_version` | number | Profile 版本号 |
| `profile_mode` | string | `StrictSafeHarbor`/`LongitudinalShift`/`Custom` |
| `profile_basic_profile` | string | 基础规则集标识 |
| `rule_table_version` | string | 规则表版本（如 `ps315-annex-e.v1`） |
| `rule_snapshot_hash` | string | 规则表规范化 SHA-256 |
| `rule_summary` | object | `{ rule_count, default_action, private_tags, rules: [{ tag, vr, action, reason, option, applies_to }] }` |
| `total_count` | number | 任务项总数 |
| `exported_count` | number | 成功导出数 |
| `failed_count` | number | 失败/排除数 |
| `error_summary` | object | 错误码 → 计数（键排序） |
| `failed_items` | array | `[{ object_id, status, error_code }]`（按 `object_id` 排序） |
| `burned_in_risk_items` | array | `[{ object_id, relative_path, status, error_code }]` |
| `burned_in_override` | object/null | `{ actor, role, approved_at_utc }` 或 `null` |
| `manifest_sha256` | string | `manifest.csv` 字节 SHA-256 |
| `package_sha256` | string | 按 `relative_path` 排序累计 `"{relative_path}:{sha256}\n"` 的 SHA-256 |

### 8.3 包内布局与哈希

- 交付目录/压缩包包含 `manifest.csv`、`deidentification-report.json` 与 `files/` 下匿名化对象；可选确定性 ZIP。
- `package_sha256` 可按上述规则由清单项重算校验；失败项不进入 `manifest.csv`/`files/`，仅在报告 `failed_items` 中以匿名 `object_id` 与 `error_code` 记录，错误码/消息不得包含原始 PHI。

---

## 9. 变更控制与破坏性变更检查

1. **仅修复/非破坏性新增（V1.0.x）：** 修改后执行 `bash scripts/ci/check-contracts.sh --update` 更新对应静态快照，并按需在集成测试环境执行 `UPDATE_CONTRACT_SNAPSHOT=1 dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj --configuration Release --filter ApiContractSnapshotIntegrationTests` 更新 OpenAPI 快照；同步 [api-changelog.md](api-changelog.md)，评审差异后提交。
2. **破坏性变更：** 在 V1.0.x 冻结期内禁止；确需变更时推迟至 V1.1，登记 [api-changelog.md](api-changelog.md) 并保留兼容层。
3. **CI 门禁：** `build_and_static_checks` 执行 `bash scripts/ci/check-contracts.sh`；`integration_tests` 执行契约快照集成测试。未同步快照或未登记变更即阻断合并。
4. **回归证据：** 每次契约更新在 `docs/verification/m8-t1-contract-freeze.md`（或对应发布验证记录）记录差异摘要与评审结论。

---

## 附录 A：错误码快照（182 条）

```text
AlertApiErrorCodes.InvalidQuery = QUERY_INVALID
ApiErrorCodes.InvalidQuery = QUERY_INVALID
ApiErrorCodes.ValidationFailed = VALIDATION_FAILED
ArchiveApiErrorCodes.CopyNotFound = ARCHIVE_COPY_NOT_FOUND
ArchiveApiErrorCodes.InvalidQuery = ARCHIVE_QUERY_INVALID
ArchiveApiErrorCodes.JobNotFound = ARCHIVE_JOB_NOT_FOUND
ArchiveApiErrorCodes.RestoreRequestInvalid = ARCHIVE_RESTORE_REQUEST_INVALID
ArchiveApiErrorCodes.RetryNotAllowed = ARCHIVE_RETRY_NOT_ALLOWED
ArchiveApiErrorCodes.ValidationFailed = ARCHIVE_VALIDATION_FAILED
ArchiveAttemptErrorCodes.ChecksumMismatch = ARCHIVE_CHECKSUM_MISMATCH
ArchiveAttemptErrorCodes.LocalFileMissing = ARCHIVE_LOCAL_FILE_MISSING
ArchiveAttemptErrorCodes.LocalFileSizeMismatch = ARCHIVE_LOCAL_SIZE_MISMATCH
ArchiveAttemptErrorCodes.RemoteProbeFailed = ARCHIVE_REMOTE_PROBE_FAILED
ArchiveAttemptErrorCodes.RemoteReadFailed = ARCHIVE_REMOTE_READ_FAILED
ArchiveAttemptErrorCodes.ResumeOffsetInvalid = ARCHIVE_RESUME_OFFSET_INVALID
ArchiveAttemptErrorCodes.Shutdown = ARCHIVE_SHUTDOWN
ArchiveAttemptErrorCodes.SizeMismatch = ARCHIVE_SIZE_MISMATCH
ArchiveAttemptErrorCodes.StateConflict = ARCHIVE_STATE_CONFLICT
ArchiveAttemptErrorCodes.WindowEnded = ARCHIVE_WINDOW_ENDED
ArchiveErrorCodes.CopyNotFound = ARCHIVE_COPY_NOT_FOUND
ArchiveErrorCodes.InvalidQuery = ARCHIVE_INVALID_QUERY
ArchiveErrorCodes.InvalidRequest = ARCHIVE_INVALID_REQUEST
ArchiveErrorCodes.JobConflict = ARCHIVE_JOB_CONFLICT
ArchiveErrorCodes.JobNotFound = ARCHIVE_JOB_NOT_FOUND
ArchiveErrorCodes.NoCandidates = ARCHIVE_NO_CANDIDATES
ArchiveErrorCodes.OutsideWindow = ARCHIVE_OUTSIDE_WINDOW
ArchiveErrorCodes.RemoteNotConfigured = ARCHIVE_REMOTE_NOT_CONFIGURED
ArchiveErrorCodes.RestoreChecksumMismatch = ARCHIVE_RESTORE_CHECKSUM_MISMATCH
ArchiveErrorCodes.RestoreCommitFailed = ARCHIVE_RESTORE_COMMIT_FAILED
ArchiveErrorCodes.RestoreFailed = ARCHIVE_RESTORE_FAILED
ArchiveErrorCodes.RestoreFileMissing = ARCHIVE_RESTORE_FILE_MISSING
ArchiveErrorCodes.RestoreIntegrityFailed = ARCHIVE_RESTORE_INTEGRITY_FAILED
ArchiveErrorCodes.RestoreLocalFailed = ARCHIVE_RESTORE_LOCAL_FAILED
ArchiveErrorCodes.RestoreNotFound = ARCHIVE_RESTORE_NOT_FOUND
ArchiveErrorCodes.RestoreObjectMissing = ARCHIVE_RESTORE_OBJECT_MISSING
ArchiveErrorCodes.RestoreRemoteFailed = ARCHIVE_RESTORE_REMOTE_FAILED
ArchiveErrorCodes.RestoreSizeMismatch = ARCHIVE_RESTORE_SIZE_MISMATCH
ArchiveErrorCodes.SyncDisabled = ARCHIVE_SYNC_DISABLED
AuditApiErrorCodes.InvalidQuery = AUDIT_QUERY_INVALID
AuthApiErrorCodes.TokenNotFound = AUTH_TOKEN_NOT_FOUND
AuthApiErrorCodes.UserExists = AUTH_USER_EXISTS
AuthApiErrorCodes.UserNotFound = AUTH_USER_NOT_FOUND
AuthApiErrorCodes.ValidationFailed = AUTH_VALIDATION_FAILED
BackupApiErrorCodes.ConfigInvalid = CONFIG_INVALID
BackupApiErrorCodes.ValidationFailed = VALIDATION_FAILED
BackupErrorCodes.BackupFailed = BACKUP_FAILED
BackupErrorCodes.BackupProcessFailed = BACKUP_PROCESS_FAILED
BackupErrorCodes.BackupTimeout = BACKUP_TIMEOUT
BackupErrorCodes.RestoreBackupNotFound = RESTORE_BACKUP_NOT_FOUND
BackupErrorCodes.RestoreFailed = RESTORE_FAILED
BackupErrorCodes.RestoreIntegrityFailed = RESTORE_INTEGRITY_FAILED
BackupErrorCodes.RestoreManifestInvalid = RESTORE_MANIFEST_INVALID
BackupErrorCodes.RestoreMigrationIncompatible = RESTORE_MIGRATION_INCOMPATIBLE
BackupErrorCodes.RestoreProcessFailed = RESTORE_PROCESS_FAILED
BackupErrorCodes.RestoreSpoolNotWritable = RESTORE_SPOOL_NOT_WRITABLE
BackupErrorCodes.RestoreTargetNotEmpty = RESTORE_TARGET_NOT_EMPTY
BackupErrorCodes.RestoreTimeout = RESTORE_TIMEOUT
BackupErrorCodes.RestoreVerificationFailed = RESTORE_VERIFICATION_FAILED
CStoreErrorCodes.NoMatchingRule = NO_MATCHING_RULE
CStoreErrorCodes.NoRoute = NO_ROUTE
CStoreErrorCodes.NoRouteRules = NO_ROUTE_RULES
CleanupApiErrorCodes.ValidationFailed = STORAGE_VALIDATION_FAILED
DeidentificationValidationErrorCodes.BurnedInBlocked = DEID_BURNED_IN_BLOCKED
DeidentificationValidationErrorCodes.CanaryHit = DEID_CANARY_HIT
DeidentificationValidationErrorCodes.FileInvalid = DEID_FILE_INVALID
DeidentificationValidationErrorCodes.InvalidUid = DEID_INVALID_UID
DeidentificationValidationErrorCodes.MissingDeclaration = DEID_MISSING_DECLARATION
DeidentificationValidationErrorCodes.ResidualTag = DEID_RESIDUAL_TAG
DiagnosticsApiErrorCodes.BundleBlocked = DIAGNOSTICS_BUNDLE_BLOCKED
DiagnosticsApiErrorCodes.Unavailable = DIAGNOSTICS_BUNDLE_UNAVAILABLE
ExportErrorCodes.BurnedInOverrideNotAllowed = EXPORT_BURNED_IN_OVERRIDE_NOT_ALLOWED
ExportErrorCodes.BurnedInOverrideNotNeeded = EXPORT_BURNED_IN_OVERRIDE_NOT_NEEDED
ExportErrorCodes.BurnedInOverrideRequired = EXPORT_BURNED_IN_OVERRIDE_REQUIRED
ExportErrorCodes.CapacityInsufficient = EXPORT_CAPACITY_INSUFFICIENT
ExportErrorCodes.InvalidState = EXPORT_INVALID_STATE
ExportErrorCodes.IoFailed = EXPORT_IO_FAILED
ExportErrorCodes.JobNotFound = EXPORT_JOB_NOT_FOUND
ExportErrorCodes.ManifestNotReady = EXPORT_MANIFEST_NOT_READY
ExportErrorCodes.PackageNotReady = EXPORT_PACKAGE_NOT_READY
ExportErrorCodes.PausedByStorageProtection = EXPORT_PAUSED_BY_STORAGE_PROTECTION
ExportErrorCodes.PhiScanFailed = EXPORT_PHI_SCAN_FAILED
ExportErrorCodes.ProfileInvalid = EXPORT_PROFILE_INVALID
ExportErrorCodes.ProfileNotFound = EXPORT_PROFILE_NOT_FOUND
ExportErrorCodes.QueryNotFound = EXPORT_QUERY_NOT_FOUND
ExportErrorCodes.ReportNotReady = EXPORT_REPORT_NOT_READY
ExportErrorCodes.SourceFileMissing = EXPORT_SOURCE_FILE_MISSING
ExportErrorCodes.SourceObjectMissing = EXPORT_SOURCE_OBJECT_MISSING
ExportErrorCodes.StorageCritical = EXPORT_STORAGE_CRITICAL
LicenseFailureCodes.FileReadFailed = LICENSE_FILE_READ_FAILED
LicenseFailureCodes.FormatInvalid = LICENSE_FORMAT_INVALID
LicenseFailureCodes.Missing = LICENSE_MISSING
LicenseFailureCodes.PublicKeyInvalid = LICENSE_PUBLIC_KEY_INVALID
LicenseFailureCodes.SignatureInvalid = LICENSE_SIGNATURE_INVALID
LicenseFeatureReasonCodes.CoreCapabilityProtected = CORE_CAPABILITY_PROTECTED
LicenseFeatureReasonCodes.Expired = LICENSE_EXPIRED
LicenseFeatureReasonCodes.ExpiredGracePeriod = LICENSE_EXPIRED_GRACE_PERIOD
LicenseFeatureReasonCodes.FeatureEnabled = LICENSE_FEATURE_ENABLED
LicenseFeatureReasonCodes.FeatureNotGranted = LICENSE_FEATURE_NOT_GRANTED
LicenseFeatureReasonCodes.Missing = LICENSE_MISSING
LicenseFeatureReasonCodes.UnknownFeature = LICENSE_UNKNOWN_FEATURE
LicenseReasonCodes.Expired = LICENSE_EXPIRED
LicenseReasonCodes.ExpiredGracePeriod = LICENSE_EXPIRED_GRACE_PERIOD
LicenseReasonCodes.Invalid = LICENSE_INVALID
LicenseReasonCodes.Missing = LICENSE_MISSING
LicenseReasonCodes.Valid = LICENSE_VALID
MappingErrorCodes.KeyPermissionInsecure = MAPPING_KEY_PERMISSION_INSECURE
MappingErrorCodes.KeyUnavailable = MAPPING_KEY_UNAVAILABLE
MappingErrorCodes.MappingAccessDenied = MAPPING_ACCESS_DENIED
MappingErrorCodes.ReidentifyDisabled = REIDENTIFY_DISABLED
MappingErrorCodes.ReidentifyNotFound = REIDENTIFY_NOT_FOUND
MetricsApiErrorCodes.Unavailable = METRICS_UNAVAILABLE
NodeApiErrorCodes.EchoFailed = ECHO_FAILED
NodeApiErrorCodes.NodeNotFound = NODE_NOT_FOUND
NodeApiErrorCodes.ValidationFailed = VALIDATION_FAILED
ObjectApiErrorCodes.InvalidQuery = OBJECT_QUERY_INVALID
ObjectApiErrorCodes.ObjectNotFound = OBJECT_NOT_FOUND
ObjectApiErrorCodes.ValidationFailed = VALIDATION_FAILED
ProfileErrorCodes.InvalidDateShift = PROFILE_INVALID_DATE_SHIFT
ProfileErrorCodes.InvalidOptions = PROFILE_INVALID_OPTIONS
ProfileErrorCodes.NotFound = PROFILE_NOT_FOUND
ProfileErrorCodes.UnknownRuleTable = PROFILE_UNKNOWN_RULE_TABLE
ProfileErrorCodes.ValidationFailed = PROFILE_VALIDATION_FAILED
ProtectedCleanupReasonCodes.ArchiveChecksumMismatch = ARCHIVE_CHECKSUM_MISMATCH
ProtectedCleanupReasonCodes.ArchiveCopyMismatch = ARCHIVE_COPY_MISMATCH
ProtectedCleanupReasonCodes.ArchiveNotVerified = ARCHIVE_NOT_VERIFIED
ProtectedCleanupReasonCodes.ArchiveSizeMismatch = ARCHIVE_SIZE_MISMATCH
ProtectedCleanupReasonCodes.CopyNotVerified = COPY_NOT_VERIFIED
ProtectedCleanupReasonCodes.DeleteFailed = CLEANUP_DELETE_FAILED
ProtectedCleanupReasonCodes.DeleteFileMissing = CLEANUP_FILE_MISSING
ProtectedCleanupReasonCodes.DeleteIoError = CLEANUP_IO_ERROR
ProtectedCleanupReasonCodes.DeletePermissionDenied = CLEANUP_PERMISSION_DENIED
ProtectedCleanupReasonCodes.HighRiskNotAllowed = HIGH_RISK_NOT_ALLOWED
ProtectedCleanupReasonCodes.LicenseRestricted = LICENSE_RESTRICTED
ProtectedCleanupReasonCodes.LocalPathInvalid = LOCAL_PATH_INVALID
ProtectedCleanupReasonCodes.NoVerifiedCopy = NO_VERIFIED_COPY
ProtectedCleanupReasonCodes.VolumeLockNotHeld = VOLUME_LOCK_NOT_HELD
RemoteStorageErrorCodes.CapacityInsufficient = REMOTE_CAPACITY_INSUFFICIENT
RemoteStorageErrorCodes.InvalidPath = REMOTE_PATH_INVALID
RemoteStorageErrorCodes.IoError = REMOTE_IO_ERROR
RemoteStorageErrorCodes.NotFound = REMOTE_FILE_NOT_FOUND
RemoteStorageErrorCodes.PermissionDenied = REMOTE_PERMISSION_DENIED
RemoteStorageErrorCodes.Timeout = REMOTE_TIMEOUT
RemoteStorageErrorCodes.Unreachable = REMOTE_STORAGE_UNREACHABLE
ResearchErrorCodes.FilterInvalid = RESEARCH_FILTER_INVALID
ResearchErrorCodes.LimitBytesExceeded = RESEARCH_QUERY_LIMIT_BYTES
ResearchErrorCodes.LimitObjectsExceeded = RESEARCH_QUERY_LIMIT_OBJECTS
ResearchErrorCodes.QueryEmpty = RESEARCH_QUERY_EMPTY
ResearchErrorCodes.QueryNotFound = RESEARCH_QUERY_NOT_FOUND
RetentionReasonCodes.Candidate = CANDIDATE
RetentionReasonCodes.HighRiskNoArchive = HIGH_RISK_NO_ARCHIVE
RetentionReasonCodes.LocalNotPersisted = LOCAL_NOT_PERSISTED
RetentionReasonCodes.NoVerifiedArchive = NO_VERIFIED_ARCHIVE
RetentionReasonCodes.RetentionNotReached = RETENTION_NOT_REACHED
RetentionReasonCodes.TransferFailed = TRANSFER_FAILED
RetentionReasonCodes.TransferIncomplete = TRANSFER_INCOMPLETE
RouteApiErrorCodes.OperationFailed = ROUTE_OPERATION_FAILED
RouteApiErrorCodes.PriorityConflict = ROUTE_PRIORITY_CONFLICT
RouteApiErrorCodes.RouteNotFound = ROUTE_NOT_FOUND
RouteApiErrorCodes.ValidationFailed = VALIDATION_FAILED
StorageApiErrorCodes.HighRiskConfirmationRequired = HIGH_RISK_CONFIRMATION_REQUIRED
StorageApiErrorCodes.ValidationFailed = STORAGE_VALIDATION_FAILED
StorageApiErrorCodes.VolumeNotFound = STORAGE_VOLUME_NOT_FOUND
TlsFailureCodes.CertificateExpired = TLS_CERTIFICATE_EXPIRED
TlsFailureCodes.CertificateFileUnavailable = TLS_CERTIFICATE_FILE_UNAVAILABLE
TlsFailureCodes.CertificateLoadFailed = TLS_CERTIFICATE_LOAD_FAILED
TlsFailureCodes.CertificateMissing = TLS_CERTIFICATE_MISSING
TlsFailureCodes.CertificateMissingFromPeer = TLS_CERTIFICATE_MISSING
TlsFailureCodes.CertificateNotYetValid = TLS_CERTIFICATE_NOT_YET_VALID
TlsFailureCodes.HandshakeFailed = TLS_HANDSHAKE_FAILED
TlsFailureCodes.HandshakeProbeFailed = TLS_HANDSHAKE_PROBE_FAILED
TlsFailureCodes.KeyMismatch = TLS_CERTIFICATE_KEY_MISMATCH
TlsFailureCodes.NameMismatch = TLS_CERTIFICATE_NAME_MISMATCH
TlsFailureCodes.NotConfigured = TLS_NOT_CONFIGURED
TlsFailureCodes.PrivateKeyMissing = TLS_CERTIFICATE_PRIVATE_KEY_MISSING
TlsFailureCodes.Revoked = TLS_CERTIFICATE_REVOKED
TlsFailureCodes.TargetHostMissing = TLS_TARGET_HOST_MISSING
TlsFailureCodes.TrustedCaLoadFailed = TLS_TRUSTED_CA_LOAD_FAILED
TlsFailureCodes.Untrusted = TLS_CERTIFICATE_UNTRUSTED
TransferJobOperationErrorCodes.Conflict = JOB_OPERATION_CONFLICT
TransferJobOperationErrorCodes.InvalidQuery = JOB_QUERY_INVALID
TransferJobOperationErrorCodes.InvalidState = JOB_INVALID_STATE
TransferJobOperationErrorCodes.NotFound = JOB_NOT_FOUND
```

## 附录 B：审计动作快照（45 条）

```text
AlertAuditActions.Triggered = ALERT_TRIGGERED
ArchiveAuditActions.CleanupDeleted = LOCAL_OBJECT_DELETED
ArchiveAuditActions.CleanupFailed = CLEANUP_DELETE_FAILED
ArchiveAuditActions.CleanupSkipped = CLEANUP_SKIPPED
ArchiveAuditActions.Failed = ARCHIVE_FAILED
ArchiveAuditActions.RestoreFailed = ARCHIVE_RESTORE_FAILED
ArchiveAuditActions.Restored = ARCHIVE_RESTORED
ArchiveAuditActions.Retried = ARCHIVE_JOB_RETRIED
ArchiveAuditActions.Verified = ARCHIVE_VERIFIED
AuthAuditActions.AuthorizationDenied = auth.authorization.denied
AuthAuditActions.Bootstrap = auth.bootstrap
AuthAuditActions.Login = auth.login
AuthAuditActions.Logout = auth.logout
AuthAuditActions.TokenCreated = auth.token.create
AuthAuditActions.TokenRevoked = auth.token.revoke
AuthAuditActions.UserCreated = auth.user.create
AuthAuditActions.UserEnabledChanged = auth.user.enabled_change
AuthAuditActions.UserPasswordReset = auth.user.password_reset
AuthAuditActions.UserRoleChanged = auth.user.role_change
DiagnosticsAuditActions.BundleBlocked = DIAGNOSTICS_BUNDLE_BLOCKED
DiagnosticsAuditActions.BundleExported = DIAGNOSTICS_BUNDLE_EXPORTED
ExportAuditActions.BurnedInOverrideApproved = DEID_BURNED_IN_OVERRIDE
ExportAuditActions.DeidentificationMappingAccess = DEIDENT_MAPPING_ACCESS
ExportAuditActions.ExportCancelled = EXPORT_CANCELLED
ExportAuditActions.ExportCleanupExecuted = EXPORT_CLEANUP_EXECUTED
ExportAuditActions.ExportCompleted = EXPORT_COMPLETED
ExportAuditActions.ExportCreated = EXPORT_CREATED
ExportAuditActions.ExportManifestDownloaded = EXPORT_MANIFEST_DOWNLOADED
ExportAuditActions.ExportPackageDownloaded = EXPORT_PACKAGE_DOWNLOADED
ExportAuditActions.ExportReportDownloaded = EXPORT_REPORT_DOWNLOADED
ExportAuditActions.ReidentifyRequested = REIDENTIFY_REQUESTED
TransferJobAuditActions.Cancelled = TRANSFER_JOB_CANCELLED
TransferJobAuditActions.Claimed = TRANSFER_JOB_CLAIMED
TransferJobAuditActions.Delivered = C_STORE_DELIVERED
TransferJobAuditActions.DeliveryFailed = C_STORE_DELIVERY_FAILED
TransferJobAuditActions.LeaseExpired = TRANSFER_JOB_LEASE_EXPIRED
TransferJobAuditActions.Replayed = TRANSFER_JOB_REPLAYED
TransferJobAuditActions.Retried = TRANSFER_JOB_RETRIED
TransferJobAuditActions.Transitioned = TRANSFER_JOB_TRANSITIONED
TransferJobOperationAuditActions.Paused = TRANSFER_JOB_PAUSED
TransferJobOperationAuditActions.Resumed = TRANSFER_JOB_RESUMED
literal.Action = C_STORE_RECEIVED
literal.Action = REMOVE
literal.AuditAction = PERMISSIVE_PARSING_USED
literal.AuditAction = STORAGE_POLICY_CHANGED
```

## 附录 C：配置键快照（101 条）

```text
Auth:BootstrapAdminPasswordHash = string?
Auth:BootstrapAdminUser = string?
Auth:CookieName = string
Auth:KeyRingRelativePath = string
Auth:LockoutMaxAttempts = int
Auth:LockoutMinutes = int
Auth:SessionHours = int
Backup:BackupRootPath = string
Backup:PgDumpExecutablePath = string
Backup:PgRestoreExecutablePath = string
Backup:ProcessTimeoutSeconds = int
Database:ConnectionString = string
Delivery:BaseRetryDelaySeconds = int
Delivery:LeaseDurationSeconds = int
Delivery:LeaseRenewSeconds = int
Delivery:MaxRetryDelaySeconds = int
Delivery:RetryJitterRatio = double
Delivery:WorkerCount = int
Dicom:AeTitle = string
Dicom:Compatibility = DicomCompatibilityOptions
Dicom:Compatibility:AllowedCallingAeTitles = IList<string>
Dicom:Compatibility:AllowedTransferSyntaxUids = IList<string>
Dicom:Compatibility:PermissiveParsingEnabled = bool
Dicom:DeliveryMaxAttempts = int
Dicom:DeliveryPollIntervalSeconds = int
Dicom:DeliveryRequestTimeoutSeconds = int
Dicom:ListenIpAddress = string
Dicom:ListenPort = int
Dicom:MaxClientsAllowed = int
Dicom:MaxConcurrentStores = int
Dicom:MaxObjectSizeBytes = long
Gateway:DataRootPath = string
Gateway:EnvironmentName = string
Gateway:InstanceName = string
Licensing:GracePeriodDays = int
Licensing:LicenseFilePath = string?
Licensing:PublicKey = string?
Observability:AlertCooldownSeconds = int
Observability:AlertEvaluationIntervalSeconds = int
Observability:DeadLetterGrowthThreshold = int
Observability:DeadLetterGrowthWindowMinutes = int
Observability:DicomListenerHeartbeatIntervalSeconds = int
Observability:DicomListenerHeartbeatTimeoutSeconds = int
Observability:HealthCheckTimeoutSeconds = int
Observability:MetricsEndpointEnabled = bool
Observability:MetricsRefreshIntervalSeconds = int
Research:BurnedInOverrideEnabled = bool
Research:ExportCleanupEnabled = bool
Research:ExportCleanupRetentionDays = int
Research:ExportRelativePath = string
Research:MappingAccessRoles = List<string>
Research:MappingKeyPath = string
Research:MaxQueryBytes = long
Research:MaxQueryObjects = int
Research:ReidentificationEnabled = bool
Security:Https:CertificatePassword = string?
Security:Https:CertificatePath = string?
Security:Https:HstsEnabled = bool
Security:Https:HttpRedirectPort = int?
Security:Https:RequireHttps = bool
Security:Tls:AlertCooldownSeconds = int
Security:Tls:AllowedThumbprints = string[]
Security:Tls:CertificatePassword = string?
Security:Tls:CertificatePath = string?
Security:Tls:CertificateRotationCheckIntervalSeconds = int
Security:Tls:CheckCertificateRevocation = bool
Security:Tls:Enabled = bool
Security:Tls:Protocols = string[]
Security:Tls:RequireClientCertificate = bool
Security:Tls:TrustedCaPath = string?
Storage:AllowCleanupWithoutArchive = bool
Storage:Archive = StorageArchiveOptions
Storage:Archive:ChunkSizeBytes = long
Storage:Archive:Enabled = bool
Storage:Archive:MaxAttemptsPerObject = int
Storage:Archive:MaxBytesPerBatch = long
Storage:Archive:MaxObjectsPerBatch = int
Storage:Archive:MinObjectAgeDays = int
Storage:Archive:OperationTimeoutSeconds = int
Storage:Archive:PollIntervalSeconds = int
Storage:Archive:RemoteRootPath = string
Storage:Archive:RestoreJobRoutingMode = ArchiveRestoreJobRoutingMode
Storage:Archive:RetryBaseDelaySeconds = int
Storage:Archive:RetryMaxDelaySeconds = int
Storage:Archive:WindowEnd = string
Storage:Archive:WindowStart = string
Storage:CleanupEnabled = bool
Storage:CleanupMaxBytesPerBatch = long
Storage:CleanupMaxObjectsPerBatch = int
Storage:CleanupPollIntervalSeconds = int
Storage:CriticalFreePercent = double
Storage:EmergencyReserveBytes = long
Storage:InitialReservationBytes = long
Storage:MinimumFreeSpaceBytes = long
Storage:MonitorIntervalSeconds = int
Storage:ReceiveGuardChunkBytes = long
Storage:RecoveryBufferBytes = long
Storage:RecoveryHysteresisPercent = double
Storage:ReservationIncrementBytes = long
Storage:RetentionDays = int
Storage:WarningFreePercent = double
```

## 附录 D：端点快照（68 条）

```text
DELETE /api/v1/auth/tokens/{id:guid}
DELETE /api/v1/nodes/{id:guid}
DELETE /api/v1/routes/{id:guid}
GET /api/v1/archive/copies/{sopInstanceUid}
GET /api/v1/archive/jobs
GET /api/v1/archive/jobs/{id:guid}
GET /api/v1/audit-events
GET /api/v1/auth/me
GET /api/v1/auth/tokens
GET /api/v1/auth/users
GET /api/v1/cleanup/jobs
GET /api/v1/cleanup/jobs/{id:guid}/records
GET /api/v1/deidentification/mappings
GET /api/v1/deidentification/profiles
GET /api/v1/jobs
GET /api/v1/jobs/{id:guid}
GET /api/v1/license
GET /api/v1/nodes
GET /api/v1/nodes/{id:guid}
GET /api/v1/objects
GET /api/v1/objects/{id:guid}
GET /api/v1/research/exports
GET /api/v1/research/exports/{id:guid}
GET /api/v1/research/exports/{id:guid}/manifest
GET /api/v1/research/exports/{id:guid}/package
GET /api/v1/research/exports/{id:guid}/report
GET /api/v1/routes
GET /api/v1/routes/{id:guid}
GET /api/v1/storage/events
GET /api/v1/storage/policies
GET /api/v1/storage/status
GET /health/live
GET /health/ready
GET /login
PATCH /api/v1/nodes/{id:guid}
PATCH /api/v1/routes/{id:guid}
POST /api/v1/archive/jobs/{id:guid}/retry
POST /api/v1/archive/restore
POST /api/v1/auth/tokens
POST /api/v1/auth/users
POST /api/v1/auth/users/{userName}/enabled
POST /api/v1/auth/users/{userName}/password
POST /api/v1/auth/users/{userName}/role
POST /api/v1/cleanup/dry-run
POST /api/v1/deidentification/profiles
POST /api/v1/deidentification/reidentify
POST /api/v1/jobs/{id:guid}/cancel
POST /api/v1/jobs/{id:guid}/pause
POST /api/v1/jobs/{id:guid}/resume
POST /api/v1/jobs/{id:guid}/retry
POST /api/v1/nodes
POST /api/v1/nodes/{id:guid}/echo
POST /api/v1/research/exports
POST /api/v1/research/exports/{id:guid}/burned-in/override
POST /api/v1/research/exports/{id:guid}/cancel
POST /api/v1/research/exports/{id:guid}/retry
POST /api/v1/research/query
POST /api/v1/routes
POST /login
POST /logout
PUT /api/v1/storage/policies
ROUTE /api/v1/alerts
ROUTE /api/v1/backup
ROUTE /api/v1/config/export
ROUTE /api/v1/config/import
ROUTE /api/v1/diagnostics/bundle
ROUTE /api/v1/metrics
ROUTE /api/v1/restore
```
