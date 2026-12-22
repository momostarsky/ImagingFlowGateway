# M4-T2 管理 API 完整化、OpenAPI 与统一错误响应验证记录

- 日期：2026-12-22
- 范围：`docs/M4里程碑开发任务计划.md` 4.2 / 技术方案 7.1、9.x 与 SEC-001/002 回归、OPS-002（契约冻结准备）
- 结论：已完成；全部列表端点统一 `page`/`pageSize`/`sort` 与 `{items,page,pageSize,total}`，全部错误响应统一为 `{code,message,details}`；新增 `GET /api/v1/audit-events` 与 `/openapi/v1.json`（26 个路径）；SEC-001/002 回归通过；`Api` 覆盖率行 95.1%/分支 96.4%，历史模块缺口未扩大。

## 1. 实现摘要

- **统一分页与排序（`Api` 层）**：新增 `Api/Pagination.cs`（`PagedResponse<T>`、`PageRequest`、`Pagination.TryParse`/`TryParseSort`/`Slice`）与 `Api/ApiResults.cs`（`ApiResults.Error`/`Paged`/`PagedFromOffset`）。列表统一 `page`（默认 1、≥1）、`pageSize`（默认 50、1–200，越界不再截断）、`sort`（`field[:asc|desc]`，字段名/方向忽略大小写或白名单校验），非法参数返回 400 与对应错误码；`total` 为过滤后总条数。
- **统一错误响应**：`ApiErrorResponse` 字段由 `{errorCode,errorMessage,errors}` 改为 `{code,message,details}`；新增 `ApiErrorCodes.ValidationFailed`/`InvalidQuery`，列表端点错误码分别为节点/路由 `QUERY_INVALID`、对象 `OBJECT_QUERY_INVALID`、任务 `JOB_QUERY_INVALID`、存储事件/清理任务 `STORAGE_VALIDATION_FAILED`、用户/令牌 `AUTH_VALIDATION_FAILED`、审计 `AUDIT_QUERY_INVALID`。
- **列表端点完整化**：
  - 节点：`GET /api/v1/nodes` 支持 `page`/`pageSize`/`sort`（`name` 默认 asc、`id`、`aeTitle`），内存排序分页。
  - 路由：`GET /api/v1/routes` 支持分页/排序（`priority` 默认 asc、`id`）。
  - 对象：`GET /api/v1/objects` 支持 `routingStatus`、分页/排序（`receivedAt` 默认 desc、`id`、`sizeBytes`）；`DicomObjectQuery` 扩展 `SortField`/`SortDescending`，持久化层 `DicomObjectQueryStore` 排序+Count+Skip/Take。
  - 任务：`GET /api/v1/jobs` 保留 `status`/`destinationId`/`objectId` 过滤，支持分页/排序（`createdAt` 默认 desc、`statusChangedAt`、`id`）；`TransferJobQueryStore` 排序+过滤+Count。
  - 存储事件：`GET /api/v1/storage/events` 支持 `from`/`to`（ISO-8601 闭区间校验）、`eventType`、分页/排序（`occurredAt` 默认 desc、`id`、`eventType`）；旧 `limit` clamp 改为 400。
  - 清理任务：`GET /api/v1/cleanup/jobs` 支持分页/排序（`startedAt` 默认 desc、`id`、`status`）。
  - 用户/令牌：`GET /api/v1/auth/users`（`userName` 默认 asc、`role`、`createdAt`）与 `GET /api/v1/auth/tokens`（`createdAt` 默认 desc、`name`、`expiresAt`）支持分页/排序。
- **审计查询**：新增契约 `Core/Contracts/AuditContracts.cs`（`AuditEventQuery`、`AuditEventRecord`、`AuditEventSortField`、`AuditEventQueryResult`、`IAuditEventQueryStore`）、持久化 `Persistence/AuditEventQueryStore.cs`（过滤、Count、白名单排序 + `Id` 稳定 tie-break、分页、参数范围校验）、API `Api/AuditApiModels.cs`/`AuditApiMapper.cs` 与端点 `GET /api/v1/audit-events`（`RequireAuthorization(GatewayPolicies.Auditor)`，仅返回 `id/actor/action/resource/timestamp/outcome` 元数据）。
- **OpenAPI 与指标契约**：`ApiHost` 接入 `Microsoft.AspNetCore.OpenApi` 10.0.16（`AddOpenApi()` + `MapOpenApi()`），匿名暴露 `/openapi/v1.json`（OpenAPI 3.1.1）；新增 `Api/MetricsApiModels.cs` 预留 `MetricsApiContract.Path`/`PrometheusContentType`/`MetricsApiErrorCodes.Unavailable`/`MetricsQuery`/`MetricSampleResponse`（`GET /api/v1/metrics` 在 M4-T4 实现）。
- **文档同步**：新增 `docs/api-changelog.md`；更新 `docs/logging-and-error-codes.md`（统一错误体、分页/排序/各端点白名单与错误码、审计查询、OpenAPI、指标契约；修正旧 `limit/offset` 与 clamp 描述）、`docs/ci.md`、`docs/routing-operations.md`、`docs/storage-capacity-planning.md`、`docs/M4里程碑开发任务计划.md`、`docs/ImagingFlowGatway工作台账与进度.md`。

## 2. 验收映射

| 用例/要求 | 验证方式与结果 |
|---|---|
| SEC-001 未认证拒绝（回归） | `ApiContractIntegrationTests.ListEndpoints_SharePaginationSortAndErrorContract_AndAuditEventRbacIsEnforced`：匿名访问 `/api/v1/audit-events` 返回 401；既有认证/会话/令牌集成测试全部通过。通过 |
| SEC-002 只读越权拒绝并审计（回归） | 契约测试：`readonly`、`operator` 访问 `/api/v1/audit-events` 均 403，`auditor` 200；既有 RBAC 集成测试通过。通过 |
| SEC-003 响应不含 PHI/秘密（回归） | 审计查询响应字段断言仅含 `id/actor/action/resource/timestamp/outcome`，不含请求体、PHI、令牌或密码；既有日志/响应秘密断言测试通过。通过 |
| OPS-002 契约冻结准备 | `/openapi/v1.json` 匿名 200 且 `openapi=3.1.1`，包含全部 26 个预期 `/api/v1` 路径；`docs/api-changelog.md` 记录破坏性变更（错误体、分页参数与响应、`sort`）与迁移；统一错误体和列表契约由集成测试覆盖。通过 |
| 参数校验与错误码 | 单元测试覆盖 `Pagination`/`ApiResults`/全部 API Mapper 的默认值、边界（`pageSize=0/201`、`page=0`、溢出）、非法过滤、未知排序字段/方向、空结果与 `ToPagedResponse`；集成测试对 8 个错误码共 24 个非法查询断言 400 与 `{code,message,details}`（`details` 非空）。通过 |
| 查询转换（对象/任务/审计） | 单元测试覆盖对象/任务/存储事件/清理任务/审计查询映射、排序字段白名单、过滤 Trim/精确匹配、时间范围与 `from > to`；`AuditEventQueryStoreTests`、`CleanupJobQueryStoreTests`、`DicomObjectQueryStoreTests`、`TransferJobQueryStoreTests`、`StoragePolicyAndEventStoreTests` 覆盖持久化排序/分页/`Total`/空结果/参数越界。通过 |

## 3. 测试验证

| 项目 | 结果 |
|---|---|
| Release 构建 | `dotnet build ImagingFlowGateway.sln -c Release --nologo`：0 警告、0 错误 |
| 格式检查 | `dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore`：通过 |
| 单元测试 | 1520/1520 通过（M4-T1 基线 1439，新增 81：分页/排序解析与边界、统一错误体、对象/任务/存储/清理/审计查询转换、`AuditEventQueryStore`、清理任务存储、API 契约适配） |
| 集成测试 | 67/67 通过（M4-T1 基线 65，新增 2：`ApiContractIntegrationTests.ListEndpoints_SharePaginationSortAndErrorContract_AndAuditEventRbacIsEnforced`、`OpenApiDocument_IsAvailableAnonymously_AndContainsAllEndpoints`；既有节点/路由/任务/存储/认证/E2E 用例适配新分页与错误字段后全部通过） |
| 端到端回归 | `bash scripts/test/m3-e2e.sh`：26/26 通过（Docker 29.10.2、DCMTK 3.6.6，exitCode=0；`artifacts/verification/m3-e2e-results.json`） |
| 覆盖率 | 总体行 92.7%（7908/8527）、分支 89.4%（2708/3030）；`Api` 行 95.1%（1068/1123）、分支 96.4%（345/358）；`Core` 98.6%/94.9%、`Dicom` 96.7%/93.8%、`Infrastructure` 90.2%/93.3%、`Jobs` 99.4%/93.0%、`Routing` 97.4%/95.4%、`Auth` 98.7%/93.5% |

集成测试关键断言：

- 审计查询：`auditor` 访问 `action=m4t2.seed` 分页 `page=1&pageSize=2` 返回 `total=3`、2 条；`page=2` 返回 1 条；`sort=actor:asc` 返回 `alpha/beta/gamma`；组合过滤 `actor/resource/outcome/from/to` 只返回 1 条；响应项仅含 6 个元数据字段。
- 列表契约：8 个列表端点（节点/路由/对象/任务/存储事件/清理任务/用户/令牌）使用 `page`/`pageSize`/`sort` 均返回 200 与 `{items,page,pageSize,total}`，`items` 条数不超过 `pageSize`。
- 错误契约：24 个非法查询（`pageSize=201`、`pageSize=0`、非法枚举过滤、非法日期、`from > to`、未知 `sort`）全部返回 400，JSON 仅含 `code/message/details`，`code` 与端点对应的错误码一致且 `details` 非空。
- OpenAPI：匿名 `GET /openapi/v1.json` 返回 200，`openapi` 版本 `3.1.1`，包含鉴权/用户/令牌、存储/清理、节点/路由/对象/任务与审计共 26 个路径。

## 4. 覆盖率与历史缺口说明

- 新增查询逻辑集中在 `Api`（95.1%/96.4%，非核心包但高于 90% 门槛）与 `Persistence`（`AuditEventQueryStore`、清理任务查询新增单测）；`Persistence` 由 M4-T1 的 82.1%/78.0% 提升至 84.4%/81.9%。
- 仓库既有历史缺口仍存在：`Persistence`（84.4%/81.9%，低于核心 90% 门槛）、`Storage`（88.8%/77.2%）、`Lifecycle`（分支 78.6%）；均为 M2/M3 已记录项，本次未扩大，总体行/分支 92.7%/89.4% 通过总体 80% 门禁。`./scripts/ci/check-coverage.sh` 仍因上述历史项返回非零，与 M4-T1 记录一致。

## 5. 证据与文档

- 单元测试/覆盖率：`artifacts/coverage/coverage-summary.json`、`artifacts/coverage/*/coverage.cobertura.xml`。
- 端到端回归：`artifacts/verification/m3-e2e-results.json`。
- 验证摘要：`artifacts/verification/m4-t2-api.json`。
- 文档同步：`docs/api-changelog.md`、`docs/logging-and-error-codes.md`、`docs/ci.md`、`docs/routing-operations.md`、`docs/storage-capacity-planning.md`、`docs/M4里程碑开发任务计划.md`、`docs/ImagingFlowGatway工作台账与进度.md`。
