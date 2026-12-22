# M3-T5 验证记录：Routing Engine 完整化、路由/对象 API 与决策持久化

- **日期：** 2026-12-22
- **任务：** [M3-T5](../M3里程碑开发任务计划.md)（默认规则、条件匹配语义、优先级稳定排序、规则 CRUD、`NO_ROUTE` 持久化语义、路由决策快照）
- **版本：** 0.3（进行中）

## 实现摘要

| 项 | 内容 |
|---|---|
| 路由决策与快照契约 | `Core/Domain/DomainEnums.cs` 新增 `RoutingStatus { Pending, Routed, NoRoute }`；`Core/Contracts/CStoreContracts.cs` 补充 `CStoreErrorCodes.NoRoute`/`NoRouteRules`/`NoMatchingRule`，`RoutingDecision` 与 `PersistedObjectData` 增加 `RouteSnapshotHash`，`PersistedObjectData` 增加 `RuleId` |
| 规则与对象查询契约 | `Core/Contracts/RouteRuleContracts.cs`（新）：`RouteRuleRegistration`、`RouteRuleUpdate`、`RouteRuleDetails`、`RouteRuleOperationStatus`（`Success`/`Invalid`/`NotFound`/`Conflict`）、`RouteRuleOperationResult`（`VALIDATION_FAILED`/`ROUTE_NOT_FOUND`）、`IRouteRuleService`、`IRouteRuleRepository`；`Core/Contracts/ObjectQueryContracts.cs`（新）：`DicomObjectQueryLimits.MaxListLimit=200`、`DicomObjectQuery`、`DicomObjectSummary`、`DicomObjectQueryResult`、`IDicomObjectQueryService` |
| 条件校验与规范化 | `Routing/RouteRuleCondition.cs`：保留宽容 `Parse`，新增严格 `TryValidate`（JSON 对象、字段白名单 `sourceAeTitle`/`sopClassUid`/`modality`/`studyDescription`/`default`、类型校验、禁止空对象、`default` 不得与其它条件混用、字符串去首尾空白、空串归一为 null）、`ToCanonicalJson`（字段按 Ordinal 排序并省略 null）与 `ComputeSnapshotHash`（SHA-256 大写十六进制） |
| 条件匹配 | `Routing/RouteMatcher.cs`：多条件 AND；字符串忽略大小写并 Trim；元数据缺失不匹配；`sopClassUid` 同样忽略大小写；`default=true` 恒匹配 |
| 路由引擎 | `Routing/RoutingEngine.cs`：无规则返回 `NoRoute("NO_ROUTE_RULES")`；先非默认规则后默认规则，各按 `Priority` 升序、同优先级 `Id` 稳定排序；跳过 `TryValidate` 失败规则；命中第一条即决策并带规则 ID 与快照哈希；全部未命中返回 `NoRoute("NO_MATCHING_RULE")` |
| 规则服务与持久化 | `Routing/RouteRuleService.cs`（新）：创建/更新校验（`Priority >= 0`、条件校验、`DestinationIds` 非空且不含空 GUID 并去重）、优先级全局唯一冲突 `ROUTE_PRIORITY_CONFLICT`、部分更新字段合并后校验、`NotFound` 返回 `ROUTE_NOT_FOUND`；`Persistence/RouteRuleStore.cs` 实现 `IRouteRuleRepository`（List/Get/FindByPriority/Add/Update/Delete，按 `Priority`/`Id` 排序） |
| 决策持久化与 NO_ROUTE | `Persistence/Entities/DicomObject.cs` 增加 `RoutingStatus`、`RouteRuleId`；`Persistence/Configurations/GatewayEntityConfigurations.cs` 映射 `routing_status`（varchar(16)，枚举字符串）与 `route_rule_id`（uuid）；`Persistence/CStorePersistence.cs` 按目标是否为空区分 routed/no-route，写对象 `RoutingStatus`/`RouteRuleId`、`transfer_job.route_rule_id`/`route_snapshot_hash`；`Ingestion/CStoreIngestionService.cs` 删除 NO_ROUTE 隔离失败分支，统一持久化并返回成功，NO_ROUTE 不创建任务 |
| 数据库迁移 | `Persistence/Migrations/20261222072546_AddRoutingDecisionPersistence.cs`（含 Designer）与更新 `GatewayDbContextModelSnapshot.cs`；仅新增 `dicom_object.routing_status`、`dicom_object.route_rule_id`（`transfer_job` 路由字段已由 M3-T1 迁移提供） |
| 对象查询 | `Persistence/DicomObjectQueryStore.cs`（新）：按 `RoutingStatus` 过滤、`limit` 1–200（默认 50）与 `offset >= 0` 校验（越界抛 `ArgumentOutOfRangeException`）、按接收时间/Id 倒序，批量构建 `DicomObjectSummary`（含存储状态、归档状态与任务计数） |
| 路由与对象 API | `Api/RouteApiModels.cs`、`RouteApiMapper.cs`、`ObjectApiModels.cs`、`ObjectApiMapper.cs`（新）：`GET/POST /api/v1/routes`、`GET/PATCH/DELETE /api/v1/routes/{id:guid}`（201 带 Location、204 删除、400 `VALIDATION_FAILED`/`ROUTE_OPERATION_FAILED`、404 `ROUTE_NOT_FOUND`、409 `ROUTE_PRIORITY_CONFLICT`）；`GET /api/v1/objects`（`routingStatus` 过滤、`limit`/`offset` 分页，非法 400 `OBJECT_QUERY_INVALID`）与 `GET /api/v1/objects/{id:guid}`（404 `OBJECT_NOT_FOUND`）；`ApiHost/Program.cs` 注册服务与端点，`ApiHost.csproj` 增加 Routing 引用 |
| 日志与文档 | `docs/logging-and-error-codes.md` 补充 `NO_ROUTE` 新语义、路由决策/快照与 NO_ROUTE 小节、路由规则与对象查询 API 及错误码；`RepositoryDocumentationTests` 新增 4 个错误码的文档/源码一致性检查 |

## 设计决策与偏差

1. **NO_ROUTE 不丢弃、不隔离、不建任务**：无匹配时对象与 `storage_object` 正常持久化（`local_storage_status=Persisted`），`dicom_object.routing_status=NoRoute`，不创建 `transfer_job`，不隔离文件，C-STORE 返回成功并写 `C_STORE_RECEIVED` 审计。原 M0/M2 中“NO_ROUTE 隔离且失败”的测试期望已同步更新。
2. **默认规则兜底且不抢占**：非默认规则优先，全部未命中后才评估 `default=true` 规则；两类内部均按 `Priority` 升序、同优先级按 `Id` 稳定排序，命中第一条即决策，不合并多规则。
3. **快照哈希规范化**：`route_snapshot_hash` 为规范化条件 JSON（字段按名称排序、省略 null）的 SHA-256 大写十六进制，存 `transfer_job.route_snapshot_hash`（varchar(128)）；既有任务的规则 ID 与快照不因后续规则修改而变化。
4. **优先级冲突范围**：其他规则已占用相同 `Priority` 即返回 `ROUTE_PRIORITY_CONFLICT`（HTTP 409）；更新自身保持原优先级不视为冲突。本任务未增加目标节点存在性校验。
5. **对象查询边界**：`routingStatus` 仅接受枚举名称并忽略大小写；`limit` 范围 1–200（默认 50），`offset >= 0`；非法参数返回 400 `OBJECT_QUERY_INVALID`，响应含 `items`/`total`/`limit`/`offset`。

## 测试证据

### 单元测试（已执行）

命令：

```bash
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release
```

结果：`Passed: 1336, Failed: 0`（T4 基线 1263，本任务新增 73 个用例）。新增/调整覆盖：

- `Routing/RouteRuleConditionTests`：Trim/空白归一化、仅 `default` 规则、10 组非法条件（非 JSON/非对象/未知字段/错误类型/空对象/`default` 混用等）、规范化 JSON 字段排序与省略 null、快照哈希稳定性/长度/差异。
- `Routing/RouteMatcherTests`：`sopClassUid` 大小写与 Trim、全条件组合、未声明字段忽略、元数据缺失条件不匹配、`default=true` 恒匹配。
- `Routing/RoutingEngineTests`：默认规则不抢占非默认规则、默认规则兜底、同优先级按 Id 稳定排序、快照哈希稳定、条件校验失败规则跳过、无规则/无匹配返回 `NoRoute` 及原因。
- `Routing/RouteRuleServiceTests`（新）：创建校验/规范化、空目标或重复目标拒绝、优先级冲突与更新自身不冲突、部分更新合并后校验、NotFound、List/Get/Delete、空参数校验。
- `Persistence/RouteRuleStoreTests`：List 排序、Add/Get/FindByPriority/Update/Delete 往返、空参数异常。
- `Persistence/CStorePersistenceTests`：routed 写入对象 `RoutingStatus=Routed`/`RouteRuleId` 与任务 `RouteRuleId`/`RouteSnapshotHash`；NO_ROUTE 用例验证对象与 `storage_object` 正常持久化、0 任务、1 条审计、`RoutingStatus=NoRoute` 且快照字段归一为 null。
- `Persistence/DicomObjectQueryStoreTests`（新）：空库、按 `RoutingStatus` 过滤与分页排序、summary 字段（含存储状态与任务计数）、Get 命中/未命中、`limit`/`offset` 越界抛 `ArgumentOutOfRangeException`、空查询。
- `Persistence/GatewayDbContextModelTests`：补充 `dicom_object.routing_status`（varchar(16)）与 `route_rule_id`（uuid）映射及枚举转字符串校验。
- `Ingestion/CStoreIngestionServiceTests`：NO_ROUTE 返回成功且持久化、无隔离；routed 透传规则 ID、目标与快照哈希。
- `Api/RouteApiMapperTests`、`Api/ObjectApiMapperTests`（新）：创建/更新请求映射、响应与错误映射、对象查询参数解析（默认值、大小写、非法枚举/分页）与响应映射。
- `Docs/RepositoryDocumentationTests`：新增 `ROUTE_NOT_FOUND`、`ROUTE_PRIORITY_CONFLICT`、`ROUTE_OPERATION_FAILED`、`OBJECT_QUERY_INVALID` 文档与源码一致性检查。

### 集成测试（已编写，本环境未执行）

- `tests/IntegrationTests/Api/RouteApiIntegrationTests`（PostgreSQL/Testcontainers + ApiHost 进程）：路由规则 CRUD、参数校验、优先级冲突 409、404、对象列表分页/过滤与对象详情查询 API（含 `Routed`/`NoRoute` 对象及错误码）。
- `tests/IntegrationTests/EndToEnd/RoutingIntegrationTests`（PostgreSQL/Testcontainers + 进程内 C-STORE SCP + fo-dicom 发送）：
  - ROUTE-001：单规则匹配后对象 `Routed`、规则 ID 与任务快照写入数据库；
  - ROUTE-002：多规则优先级决策与快照哈希稳定，规则修改后既有任务快照不变；
  - ROUTE-003：无匹配时返回成功、对象持久化为 `NoRoute`、无 `transfer_job`、写成功审计、对象查询可见、隔离目录为空。
- `tests/IntegrationTests/EndToEnd/NoFalseSuccessTests`：原 NO_ROUTE 用例改为验证“DCMTK `storescu` 返回成功、对象持久化、无任务、无隔离文件”。

未执行原因：当前执行环境无可用 Docker/PostgreSQL，Testcontainers 无法启动；上述 2 个新增文件及既有 `NoFalseSuccessTests` 已随 Release 构建通过编译。不依赖 Docker 的集成测试仍全部通过：

```bash
dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~StorageRealDiskBudgetTests|FullyQualifiedName~NoFalseSuccessTests|FullyQualifiedName~CStoreProtocolIntegrationTests|FullyQualifiedName~DicomProtocolAcceptanceTests|FullyQualifiedName~DicomCompatibilityAndBidirectionalTests"
```

结果：`Passed: 21, Failed: 0`（含更新后的 NO_ROUTE 无虚假成功回归）。完整集成测试需在具备 Docker 的 CI/开发机执行：

```bash
dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj --configuration Release
```

## 构建、格式与覆盖率

- `dotnet build ImagingFlowGateway.sln -c Release`：成功，0 warning / 0 error（`TreatWarningsAsErrors` 开启）。
- `dotnet format ImagingFlowGateway.sln --no-restore --verify-no-changes`：通过。
- 单元测试覆盖率（`dotnet test --collect:"XPlat Code Coverage"` + CoverageGate）：
  - `ImagingFlow.Gateway.Routing` 行 259/266（97.4%）、分支 162/169（95.9%）PASS；
  - `ImagingFlow.Gateway.Api` 行 592/628（94.3%）、分支 135/142（95.1%）PASS；
  - `ImagingFlow.Gateway.Ingestion` 行 88/95（92.6%）、分支 43/46（93.5%）PASS；
  - `ImagingFlow.Gateway.Core` 行 761/775（98.2%）、分支 280/294（95.2%）PASS；
  - `ImagingFlow.Gateway.Persistence` 行 1434/1789（80.2%）、分支 312/409（76.3%）（较 T4 78.4%/73.8% 提升，未达 90% 门禁）；
  - 全仓门禁仍因既有模块历史缺口失败：`Persistence` 80.2%/76.3%、`Storage` 88.8%/77.2%、`Infrastructure` 89.2%、`Lifecycle` 分支 78.6%，Overall 91.1%/87.8%（均非本任务引入，未扩大修改范围）。

## 后续衔接

- M3-T6：端到端与可靠性测试报告（DCMTK Sender → Gateway → DCMTK 目标、多目标部分失败可观察、INT-001 对象完整性校验）、`docs/routing-operations.md`、`scripts/test/m3-e2e.sh` 与 `artifacts/verification/m3-*.json`，并复核 ROUTE-001~003 在 Docker/DCMTK 环境中的执行证据。
