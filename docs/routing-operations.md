# 路由规则运维指南（Routing Operations）

本文档面向部署与运维人员，说明 ImagingFlow Gateway M3 路由引擎的规则配置、优先级与默认规则、多目标投递、`NO_ROUTE` 语义、决策持久化与只读快照、路由/对象 API、故障排查与验证方法。错误码与审计动作的完整清单见 [logging-and-error-codes.md](./logging-and-error-codes.md)。

## 1. 路由决策流程

```text
C-STORE 接收
   │
   ├─ 校验 SOP Class / Transfer Syntax / 对象大小 / 存储容量（不通过则按 DICOM 错误拒绝，不产生成功记录）
   ├─ 持久化对象文件与元数据（dicom_object + storage_object，同一事务）
   ├─ RoutingEngine 评估启用规则：
   │    1. 非默认规则（conditions 不含 default）：按 priority 升序、同优先级按 id 稳定排序
   │    2. 全部未命中后再评估默认规则（conditions 为 {"default":true}）：同样排序
   │    3. 命中第一条即决策，不合并多条规则；条件非法（TryValidate 失败）的规则被跳过
   │
   ├─ 命中：dicom_object.routing_status=Routed + route_rule_id
   │        为每个目标节点创建独立 transfer_job（route_rule_id、route_snapshot_hash）
   │        C-STORE 返回 Success，写 C_STORE_RECEIVED 审计
   │
   └─ 未命中：dicom_object.routing_status=NoRoute、route_rule_id=NULL
              不创建 transfer_job、不隔离文件、不删除对象
              C-STORE 仍返回 Success，写 C_STORE_RECEIVED 审计
```

投递阶段与路由解耦：`transfer_job` 由队列调度器按租约领取并由 Worker 投递到目标 PACS/节点；各目标任务的 `attempts`、`status`、错误码和审计彼此独立。同一对象发往两个目标时，一个目标离线不会阻塞或回滚另一个目标的投递。

## 2. 规则条件语法

`conditions` 为 JSON 对象，允许字段及语义：

| 字段 | 类型 | 匹配语义 |
|---|---|---|
| `sourceAeTitle` | 字符串 | 与来源 Calling AE Title 比较，忽略大小写，双方去首尾空白 |
| `sopClassUid` | 字符串 | 与 SOP Class UID 比较，忽略大小写，双方去首尾空白 |
| `modality` | 字符串 | 与 `(0008,0060)` Modality 比较，忽略大小写，去首尾空白 |
| `studyDescription` | 字符串 | 与 `(0008,1030)` Study Description 比较，忽略大小写，去首尾空白 |
| `default` | 布尔 | 仅允许 `true`；表示兜底规则，不参与条件比较（恒匹配） |

匹配规则：

- 多个条件按 **AND** 组合，必须全部满足。
- 条件所需元数据缺失（例如对象无 Modality）时，该条件视为不匹配（不会把“缺失”当作通配）。
- 非 `default` 字段必须为非空字符串且去首尾空白后非空；空串/纯空白在规范化时按未提供处理。
- `default` 不可与其它条件字段同时出现；不允许空对象 `{}`；不允许未知字段或类型不符（如 `default: false`、数字型 `priority` 放在条件里）。
- 条件对象校验失败时，创建/更新 API 返回 `400 VALIDATION_FAILED`，引擎评估时直接跳过该规则。

示例：

```json
{"modality":"CT","sourceAeTitle":"CT_SCANNER_01"}
```

```json
{"sopClassUid":"1.2.840.10008.5.1.4.1.1.2"}
```

```json
{"default":true}
```

## 3. 优先级、冲突与默认规则

- **优先级唯一**：`priority` 必须为 `>= 0` 的整数，且不能与任何其他规则重复。创建或修改时与其他规则冲突返回 `409 ROUTE_PRIORITY_CONFLICT`；更新时保持自身原优先级不算冲突。
- **决策顺序**：先评估所有启用的非默认规则，`priority` 越小越先；同优先级（历史数据或绕过 API 写入）按 `id` 的稳定排序保证确定性。全部非默认未命中才评估启用默认规则，默认规则之间同样按 `priority`、`id` 排序。
- **命中即止**：只取第一条匹配规则的目标列表，不做多规则目标合并。需要多目标时，在同一规则 `destinationIds` 中配置多个目标。
- **修改不影响既有任务**：`transfer_job` 持久化了 `route_rule_id` 与 `route_snapshot_hash`；规则被修改、停用或删除后，已生成任务的决策记录不变，投递仍按任务已存储的目标和内容进行。
- **不追溯重路由**：修改或新增规则只影响后续接收的对象；历史 `NoRoute` 对象不会被自动重新路由。需要重新投递时，需保留规则后重新发送对象。
- **禁用/删除规则**：`enabled=false` 的规则不参与决策；删除规则后引用它的历史对象 `route_rule_id` 保留为历史值，新接收对象不再命中该规则。禁用或删除最后一条规则后，新对象进入 `NoRoute`。

## 4. 决策持久化字段

| 表/字段 | 说明 |
|---|---|
| `dicom_object.routing_status` | `Pending`（默认初始值）、`Routed`、`NoRoute`；字符串枚举，长度 16 |
| `dicom_object.route_rule_id` | 命中规则 UUID；`NoRoute` 时为 NULL |
| `transfer_job.route_rule_id` | 生成任务时命中规则的 UUID；无规则相关的老数据可为 NULL |
| `transfer_job.route_snapshot_hash` | 规范化规则条件 JSON 的 SHA-256 大写十六进制（varchar(128)） |
| `storage_object` | 对象文件索引、大小、SHA-256 校验值与 `local_storage_status`（`NoRoute` 仍为 `Persisted`） |

规范化 JSON 规则：条件字段按字段名 Ordinal 排序、仅包含存在的字段（省略 null/未提供值），随后对 UTF-8 字节计算 SHA-256 并转为大写十六进制。例如 `{"modality":"OT"}` 的哈希为 `Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("{\"modality\":\"OT\"}")))`。相同语义条件和字段顺序不会改变快照哈希。

## 5. `NO_ROUTE` 运维语义

无规则、无匹配规则（原因 `NO_ROUTE_RULES` / `NO_MATCHING_RULE`）时：

- 对象文件写入 spool，`dicom_object` 与 `storage_object` 正常持久化，`local_storage_status=Persisted`；
- `dicom_object.routing_status=NoRoute`、`route_rule_id=NULL`；
- **不创建** `transfer_job`，**不隔离**、不删除对象文件；
- C-STORE 返回 `Success`，并写 `C_STORE_RECEIVED` 审计（避免发送端把已接收对象误判为失败而重复发送）；
- 对象文件与 `storage_object`、`dicom_object` 记录一致，后续可按保留策略治理或人工排查重发，不会成为无记录的孤儿文件。

排查无路由：

1. `GET /api/v1/objects?routingStatus=NoRoute` 查看对象；
2. `GET /api/v1/routes` 检查是否存在启用规则、条件是否覆盖该对象的 Modality/来源 AE/SOP Class/Study Description；
3. 查看 `dicom_object.routing_status` 与 `route_rule_id`，确认规则是否被禁用或删除；
4. 修复规则后重新发送对象（不会自动补路由）。

## 6. 路由规则 CRUD API

基础路径：`/api/v1/routes`，JSON 字段为 camelCase。错误响应统一格式：

```json
{
  "code": "ROUTE_PRIORITY_CONFLICT",
  "message": "The route priority is already used by another rule.",
  "details": []
}
```

| 方法与路径 | 请求体 | 成功响应 | 失败 |
|---|---|---|---|
| `GET /api/v1/routes` | — | `200` 分页对象 `{items,page,pageSize,total}`（支持 `page`/`pageSize`/`sort`，默认按 `priority` 升序） | `400 QUERY_INVALID` |
| `GET /api/v1/routes/{id:guid}` | — | `200` 单条规则 | `404 ROUTE_NOT_FOUND` |
| `POST /api/v1/routes` | `priority`、`conditions`、`destinationIds`、`enabled`（可选，默认 `true`） | `201` + `Location: /api/v1/routes/{id}` | `400 VALIDATION_FAILED`、`409 ROUTE_PRIORITY_CONFLICT`、`400 ROUTE_OPERATION_FAILED` |
| `PATCH /api/v1/routes/{id:guid}` | 仅需提供要修改的字段；未提供字段保持原值 | `200` 更新后规则 | `404 ROUTE_NOT_FOUND`、`400 VALIDATION_FAILED`、`409 ROUTE_PRIORITY_CONFLICT`、`400 ROUTE_OPERATION_FAILED` |
| `DELETE /api/v1/routes/{id:guid}` | — | `204` | `404 ROUTE_NOT_FOUND` |

字段要求：

- `priority`：必填（创建）/可选（更新），整数 `>= 0`、全局唯一；
- `conditions`：必填（创建）/可选（更新），JSON 对象字符串，校验与规范化规则见第 2 节；持久化的是规范化后的 JSON；
- `destinationIds`：必填（创建）/可选（更新），GUID 数组，必须非空、不能包含 `Guid.Empty`，重复项去重后保存；
- `enabled`：可选布尔值，创建默认 `true`。

说明：当前 API 不校验 `destinationIds` 对应节点是否存在或启用，请在创建规则前通过 `GET /api/v1/nodes` 与 `POST /api/v1/nodes/{id}/echo` 确认目标节点可用；不存在的目标会导致对应 `transfer_job` 投递失败并按重试策略进入 `DeadLetter`。

示例（创建规则）：

```bash
curl -sS -X POST http://127.0.0.1:5080/api/v1/routes \
  -H 'Content-Type: application/json' \
  -d '{
    "priority": 10,
    "conditions": "{\"modality\":\"CT\",\"sourceAeTitle\":\"CT_SCANNER_01\"}",
    "destinationIds": ["11111111-1111-1111-1111-111111111111"],
    "enabled": true
  }'
```

更新为默认兜底规则（保留原目标）：

```bash
curl -sS -X PATCH http://127.0.0.1:5080/api/v1/routes/<rule-id> \
  -H 'Content-Type: application/json' \
  -d '{"priority": 1000, "conditions": "{\"default\":true}"}'
```

## 7. 对象查询 API

- `GET /api/v1/objects`：分页列出接收对象，默认按接收时间倒序、同一时间按 `id` 倒序稳定排序。
  - `routingStatus`：可选，`Pending`/`Routed`/`NoRoute`，忽略大小写；
  - `page`：默认 1；`pageSize`：默认 50，范围 1–200；`sort`：`receivedAt`（默认 desc）、`id`、`sizeBytes`，格式 `field[:asc|desc]`；
  - 参数非法返回 `400 OBJECT_QUERY_INVALID`；
  - 响应：`{"items":[...],"page":1,"pageSize":50,"total":N}`。
- `GET /api/v1/objects/{id:guid}`：返回 `ObjectSummaryResponse`，不存在返回 `404 OBJECT_NOT_FOUND`。

对象摘要字段：`id`、`sopInstanceUid`、`sopClassUid`、`studyUid`、`seriesUid`、`modality`、`sizeBytes`、`sha256`、`sourceAeTitle`、`receivedAt`、`routingStatus`、`routeRuleId`、`localStorageStatus`、`archiveStatus`、`jobCount`。

示例：

```bash
# 查看全部 NoRoute 对象
curl -sS 'http://127.0.0.1:5080/api/v1/objects?routingStatus=NoRoute&page=1&pageSize=50'

# 查看单个对象及其任务数/路由状态
curl -sS http://127.0.0.1:5080/api/v1/objects/<object-id>
```

## 8. 多目标与部分失败运维

- 一条规则配置多个 `destinationIds` 时，每个目标对应一条独立 `transfer_job`，拥有独立 `status`、`attempts`、`last_error_code`、`next_retry_at` 与审计事件。
- 典型场景：目标 A 在线、目标 B 离线。对象与两条任务均创建成功；A 在首次尝试后进入 `Delivered`，B 按 `Delivery` 退避策略重试，达到 `Dicom:DeliveryMaxAttempts` 后进入 `DeadLetter`。可通过对象详情的 `jobCount` 与任务查询 API 分辨每个目标的结果。
- 目标恢复后：
  - 仍在 `RetryWait` 的任务自动重试；
  - 已进入 `DeadLetter` 的任务不会自动重试，可通过 `POST /api/v1/jobs/{jobId}/retry`（`Failed`/`DeadLetter → Pending`，`Unknown → RetryWait`，理由 `MANUAL_RETRY`）生成后续投递尝试；详见 [logging-and-error-codes.md](./logging-and-error-codes.md) 的 2.3.4 节。
- 常见目标故障定位：先确认节点地址/端口/AE Title/是否启用，再用 `POST /api/v1/nodes/{id}/echo` 验证 C-ECHO；检查任务 `last_error_code` 与 `transfer_attempt` 记录，结合 `C_STORE_DELIVERY_FAILED` 审计。

## 9. 关键配置

路由与投递相关环境变量/配置项（完整校验规则见 [logging-and-error-codes.md](./logging-and-error-codes.md) 第 4 节）：

| 配置项 | 默认/要求 | 作用 |
|---|---|---|
| `Dicom:ListenPort`、`Dicom:AeTitle` | 1–65535、非空≤16 字符 | Gateway C-STORE SCP 监听与 AE Title |
| `Dicom:DeliveryPollIntervalSeconds` | > 0（示例 1） | 任务调度轮询间隔 |
| `Dicom:DeliveryMaxAttempts` | > 0（默认 5） | 单个任务最大投递尝试次数 |
| `Dicom:DeliveryRequestTimeoutSeconds` | > 0 | SCU 连接/Association/请求及 SCP 请求超时 |
| `Delivery:WorkerCount` | 1–16（默认 2） | 投递 Worker 并发数 |
| `Delivery:LeaseDurationSeconds` / `LeaseRenewSeconds` | > 0 且 renew < duration | 任务租约时长与续租/回收间隔 |
| `Delivery:BaseRetryDelaySeconds` / `MaxRetryDelaySeconds` / `RetryJitterRatio` | base > 0、max ≥ base、jitter ∈ [0,1) | 指数退避参数 |
| `Gateway:DataRootPath` | 非空 | spool 与数据根目录 |
| `Database:ConnectionString` | 非空 | PostgreSQL 连接串（含迁移） |

API 与 Worker 通常作为两个宿主进程运行：`ImagingFlow.Gateway.ApiHost` 暴露路由/节点/任务/对象/存储 API；`ImagingFlow.Gateway.WorkerHost` 提供 C-STORE SCP 与投递 Worker。两者必须指向同一数据库与共享 spool 目录。

## 10. 可观测性：审计与日志

| 事件/动作 | 触发 | 资源 |
|---|---|---|
| `C_STORE_RECEIVED` | 对象、存储记录（及命中时的任务）提交后；`NoRoute` 也写 | `dicom_object:{ObjectId}` |
| `C_STORE_DELIVERED` | 某目标任务投递成功 | `transfer_job:{JobId}` |
| `C_STORE_DELIVERY_FAILED` | 某次投递失败（可重试/永久/UNKNOWN/DeadLetter） | `transfer_job:{JobId}` |
| `TRANSFER_JOB_CLAIMED` / `TRANSFER_JOB_LEASE_EXPIRED` | 队列领取 / 租约过期回收 | `transfer_job:{JobId}` |
| `TRANSFER_JOB_RETRIED` / `TRANSFER_JOB_REPLAYED` | 人工重试 / DeadLetter 重放 | `transfer_job:{JobId}` |
| `TRANSFER_JOB_PAUSED` / `TRANSFER_JOB_RESUMED` / `TRANSFER_JOB_CANCELLED` | 暂停/恢复/取消 | `transfer_job:{JobId}` |

排查步骤建议：

1. 用 `callingAeTitle`/`sourceAeTitle`、`sopInstanceUid` 在结构化日志中定位接收请求；
2. 用 `GET /api/v1/objects?routingStatus=...` 确认对象是否落库及 `routeRuleId`；
3. 用 `GET /api/v1/jobs?objectId=<id>` 查看每个目标任务的 `status`、`attempts`、`lastErrorCode`、`nextRetryAt`，或用 `GET /api/v1/objects/{id}` 的 `jobCount` 定位任务数；
4. 查询 `audit_event` 中 `resource = 'dicom_object:{id}'` 或 `transfer_job:{jobId}` 的完整链路；
5. 核对 `transfer_job.route_snapshot_hash` 与当前规则条件规范化哈希，确认是否为规则变更后的预期差异（既有任务快照应保持不变）。

## 11. 验证与回归

- 单元测试：`dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release`（覆盖条件校验、规范化快照、匹配语义、优先级/默认规则稳定排序、规则 CRUD/冲突、对象查询、持久化与 API 映射）。
- 端到端与可靠性测试（需要 Docker/Testcontainers、PostgreSQL、DCMTK `storescu`/`storescp`/`echoscu`）：

```bash
bash scripts/test/m3-e2e.sh
```

脚本会构建 Release、运行 M3 端到端与可靠性用例，并输出 `artifacts/verification/m3-e2e-results.json`。覆盖：

- `RoutingIntegrationTests`：ROUTE-001 单规则落库与任务、ROUTE-002 多规则优先级与快照不变、ROUTE-003 无匹配 `NoRoute` 成功持久化且不建任务；
- `MultiTargetPartialFailureIntegrationTests`：双 `storescp` 目标部分失败（A `Delivered`、B 离线重试至 `DeadLetter`）、每目标独立任务/审计、INT-001 对象大小/SHA-256/UID/数据集一致性；
- `EndToEndCStoreLoopTests`：DCMTK → Gateway → DCMTK 全链路与数据集保持；
- `DeliveryRetryIntegrationTests`、`KillRecoveryIntegrationTests`、`LeaseRecoveryIntegrationTests`、`JobReconciliationIntegrationTests`、`JobOperationsE2eIntegrationTests`：SEND/REC 重试、租约回收、进程崩溃恢复、启动对账与人工操作。

无 Docker 环境可先执行 `bash scripts/test/m3-e2e.sh --compile-only` 完成构建与测试编译检查（不产出结果 JSON）。
