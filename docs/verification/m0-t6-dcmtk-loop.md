# M0-T6 最小端到端闭环验证报告（DCMTK 双端）

**日期：** 2026-12-20  
**任务：** M0-T6 实现最小端到端闭环：C-STORE 接收 → 落盘 → 路由任务 → C-STORE 转发  
**验证环境：** Linux（Ubuntu 24.04.5 LTS）、.NET SDK 10.0.405、DCMTK 3.6.6、PostgreSQL 16（Testcontainers `postgres:16-alpine`）、fo-dicom 5.2.6、fo-dicom.Codecs 6.1.3（Efferent Health）

---

## 1. 验证目标

1. DCMTK `storescu` 向 Gateway（DICOM SCP）发送 C-STORE，Gateway 完成接收、Spool 原子落盘、路由匹配、PostgreSQL 持久化（对象 + 传输任务 + 审计事件）。
2. WorkerHost 的 Delivery Worker 领取任务，通过 C-STORE SCU 转发至 DCMTK `storescp` 目标节点。
3. 转发前后对象 UID、数据集内容、Transfer Syntax 一致；Gateway 落盘文件大小与 SHA-256 与数据库记录一致。
4. 失败路径不返回虚假成功（C-STORE Failure 状态码、隔离对象、不产生持久化记录）。

---

## 2. 自动化测试

### 2.1 端到端闭环测试

**测试类：** `tests/IntegrationTests/EndToEnd/EndToEndCStoreLoopTests.cs`  
**测试方法：** `DcmtkStorescu_ToGateway_ToDcmtkStorescp_DeliversObjectAndPreservesDataset`

**执行命令：**

```bash
sg docker -c 'dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj --configuration Release --no-build --filter "FullyQualifiedName~EndToEnd" --logger "console;verbosity=normal"'
```

**结果：** 4/4 通过（含 3 个无虚假成功测试），耗时 6.9s。

**流程：**

1. Testcontainers 启动 PostgreSQL 16，执行 EF Core 迁移。
2. 写入目标节点 `DicomNode`（AE Title `DEST_SCP`，`127.0.0.1:<destinationPort>`）与默认路由规则 `RouteRule`（`{"default":true}`，优先级 1）。
3. 启动 DCMTK `storescp -od <destinationOutput> -aet DEST_SCP <destinationPort>`，通过 `echoscu` 轮询确认就绪。
4. 启动 WorkerHost（`dotnet ImagingFlow.Gateway.WorkerHost.dll`），通过环境变量配置数据库、数据根目录、DICOM SCP 监听地址/端口/AE Title（`IMAGINGFLOW`）与 Delivery 轮询参数；通过 `echoscu` 确认 Gateway SCP 就绪。
5. 使用 `SyntheticDicomFixtureGenerator` 生成合成 DICOM 文件（64×64 Secondary Capture，Explicit VR Little Endian）。
6. 执行 `storescu -aet TEST_SCU -aec IMAGINGFLOW 127.0.0.1 <gatewayPort> <sourcePath>`，退出码 0。
7. 轮询数据库等待 `TransferJob.Status == Delivered`，轮询目标目录等待输出文件生成。
8. 校验数据库记录、Spool 文件、目标文件与数据集内容。

### 2.2 无虚假成功测试

**测试类：** `tests/IntegrationTests/EndToEnd/NoFalseSuccessTests.cs`

| 测试方法 | 场景 | 断言 |
|---|---|---|
| `Storescu_ReceivesFailure_WhenIngestionFails` | 接收服务返回持久化失败 | `storescu` 退出码非 0；接收服务被调用 1 次 |
| `Storescu_ReceivesFailure_WhenIngestionThrows` | 接收服务抛出异常 | `storescu` 退出码非 0；接收服务被调用 1 次 |
| `Storescu_ReceivesFailure_WhenNoRoute_AndQuarantinesObject` | 无路由规则匹配 | `storescu` 退出码非 0；未调用持久化；`spool/objects` 无文件；`spool/quarantine` 非空 |

---

## 3. 端到端验证结果

**报告文件：** `artifacts/verification/m0-t6-dcmtk-loop.json`

### 3.1 对象标识与 Transfer Syntax

| 字段 | 值 |
|---|---|
| SOP Instance UID | `2.25.13961874915884477038.1.1.1` |
| SOP Class UID | `1.2.840.10008.5.1.4.1.1.7`（Secondary Capture Image Storage） |
| Study Instance UID | `2.25.13961874915884477038.1` |
| Series Instance UID | `2.25.13961874915884477038.1.1` |
| Transfer Syntax UID | `1.2.840.10008.1.2.1`（Explicit VR Little Endian） |
| 源/落盘/目标 UID 一致 | 是 |
| 源/落盘/目标 Transfer Syntax 一致 | 是 |

### 3.2 文件大小与哈希

| 位置 | 大小（字节） | 整文件 SHA-256 | 数据集 SHA-256（规范化） |
|---|---:|---|---|
| 源文件（`storescu` 输入） | 4914 | `5E7746C4F2DCAC60C8E743105394BA5A9F512215F35F1B816290BD11161B7D97` | `15598D54AF1B44302F3D94040FC57B2FE004CC9036905603124AFE44324C66AC` |
| Gateway Spool 落盘 | 4908 | `738FC4F768B1780476CD17CA6DFCBA88AFB30DC90ED3E876C0534A64BC300D55` | `15598D54AF1B44302F3D94040FC57B2FE004CC9036905603124AFE44324C66AC` |
| DCMTK `storescp` 目标 | 4922 | `AA70693C0DD30B90316540A0E073AB31D0B819754528FED35CC48B16A168A0BB` | `15598D54AF1B44302F3D94040FC57B2FE004CC9036905603124AFE44324C66AC` |

**数据库校验：**

- `DicomObject.Size` = 4908，`DicomObject.Checksum` = `738FC4F768B1780476CD17CA6DFCBA88AFB30DC90ED3E876C0534A64BC300D55`，与 Spool 文件实际大小/SHA-256 一致。
- `StorageObject.LocalStorageStatus` = `Persisted`，`ArchiveStatus` = `NotArchived`，`ChecksumAlgorithm` = `SHA-256`，`ChecksumValue` 与 `DicomObject.Checksum` 一致，`LocalPath` 与 `DicomObject.FilePath` 一致。
- `TransferJob.Status` = `Delivered`，`Attempts` = 1；`TransferAttempt.Result` = `Success`，`ErrorCode` 为空。
- `AuditEvent` 包含 `C_STORE_RECEIVED` 与 `C_STORE_DELIVERED`，`Outcome` 均为 `Success`。

### 3.3 数据集一致性

- 源文件与 Gateway Spool 文件：规范化数据集哈希一致，逐项比较无差异。
- 源文件与 DCMTK 目标文件：规范化数据集哈希一致，逐项比较无差异。
- 规范化数据集哈希覆盖所有非 Group 0002 标签（按 Tag 排序，含 VR、元素字节、序列递归、封装像素数据片段与偏移表）。

### 3.4 File Meta（Group 0002）说明

**整文件 SHA-256 在三个位置不同，这是 DICOM 协议与实现行为，不是数据丢失：**

- fo-dicom 接收时按 Association 协商结果重建 File Meta（`MediaStorageSOPClassUID`、`MediaStorageSOPInstanceUID`、`TransferSyntax`、`ImplementationClassUID`、`ImplementationVersionName`、`SourceApplicationEntityTitle`）。
- DCMTK `storescp` 接收时同样重写 File Meta（Group Length、Implementation Class UID、Implementation Version Name、Source AE Title 等），即使启用 `+B --bit-preserving` 也会重写。
- 因此 M0-T6 验收采用**数据集级一致性**（UID、Transfer Syntax、全部非 Group 0002 标签与像素数据）作为对象内容一致的判定依据；Gateway 自身落盘文件与数据库校验和保持字节级一致。

---

## 4. 单元测试覆盖（M0-T6 相关模块）

| 模块 | 测试类 | 数量 | 结果 |
|---|---|---:|---|
| Core | `DicomOptionsTests`、`DicomUidRulesTests` | 31 | 通过 |
| Storage | `SpoolLayoutTests`、`SpoolStorageTests` | 20 | 通过 |
| Routing | `RouteRuleConditionTests`、`RouteMatcherTests`、`RoutingEngineTests` | 20 | 通过 |
| Ingestion | `CStoreIngestionServiceTests` | 17 | 通过 |
| Persistence | `CStorePersistenceTests`、`TransferJobStoreTests`、`RouteRuleStoreTests` | 21 | 通过 |
| Delivery | `TransferDeliveryProcessorTests` | 26 | 通过 |
| Dicom | `DicomMetadataExtractorTests`、`GatewayCStoreScpTests`、`DicomStoreScuTests` 及既有 Dicom 测试 | 140 | 通过 |
| Infrastructure | `GatewayHostConfigurationTests`、`EnvironmentConfigurationTests` | 53 | 通过 |

---

## 5. 结论

- DCMTK `storescu` → Gateway → DCMTK `storescp` 最小闭环打通。
- 对象 UID、Transfer Syntax、数据集内容在源、Gateway 落盘、目标三处一致；Gateway 落盘文件大小与 SHA-256 与数据库记录一致。
- 失败路径（持久化失败、异常、无路由）均返回 C-STORE Failure，不产生虚假成功，必要时隔离对象。
- 整文件 SHA-256 差异仅来自 File Meta（Group 0002）重写，已在报告中记录。
