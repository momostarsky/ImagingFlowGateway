# M1-T6 结构化日志、错误码规范、DCMTK + fo-dicom 协议集成验证报告

**日期：** 2026-12-21  
**任务：** M1-T6 结构化日志、错误码规范落地、镜像更新与 M1 协议集成测试报告  
**验证环境：** Linux（Ubuntu 24.04.5 LTS）、.NET SDK 10.0.405、DCMTK 3.6.6、PostgreSQL 16（Testcontainers `postgres:16-alpine`）、fo-dicom 5.2.6、fo-dicom.Codecs 6.1.3（Efferent Health）、Docker Compose v5.8.1

---

## 1. 验证目标

1. 结构化日志落地：统一 `CorrelationId`、PHI 脱敏、错误码/失败分类、拒绝关联日志含 Calling AE/CorrelationId。
2. 错误码规范与状态码映射落地，异常路径无虚假成功。
3. DICOM 支持矩阵文档（中英文）与协议集成测试报告归档。
4. DCMTK + fo-dicom 双向集成验证通过。
5. Docker 镜像更新并验证容器内 API/Worker 健康与 DICOM SCP 启动。

---

## 2. 自动化测试

### 2.1 单元测试

**新增/修改测试类：** `tests/UnitTests/Dicom/DicomStructuredLoggingTests.cs`、`tests/UnitTests/Dicom/DicomStoreScuTests.cs`、`tests/UnitTests/Dicom/DicomEchoScuTests.cs`、`tests/UnitTests/Dicom/DicomStatusMapperTests.cs`、`tests/UnitTests/Docs/RepositoryDocumentationTests.cs`

| 覆盖点 | 测试示例 |
|---|---|
| SCP 关联 ID 与 PHI 脱敏 | `Scp_LogsCorrelationIdAcrossEchoAndStore_AndRedactsPhi`（同一连接 C-ECHO 与 C-STORE 共享 `CorrelationId`；日志消息与结构化字段均不含 PatientName/PatientID/AccessionNumber） |
| 失败日志字段 | `Scp_LogsErrorCodeAndFailureKind_WhenIngestionFails`（包含 `FailureKind`、`ErrorCode`） |
| 拒绝关联日志 | `Scp_LogsCorrelationIdAndCallingAe_WhenAssociationRejected` |
| SCU 关联 ID 日志 | `DicomStoreScuTests` / `DicomEchoScuTests` 覆盖状态失败、Association 拒绝、超时、异常路径日志模板含 `CorrelationId` |
| 错误码与状态码映射 | `DicomStatusMapperTests`、`DicomObjectValidatorTests`、`DicomStoreScuTests`（`C_STORE_{StatusCode:X4}` / `C_ECHO_{StatusCode:X4}`、可重试判定） |
| 文档一致性 | `RepositoryDocumentationTests`（支持矩阵中英文文档、日志字段、错误码与源码/文档一致性检查） |

**执行命令：**

```bash
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release --nologo
```

**结果：** 756/756 通过。

### 2.2 集成测试

**测试类：** `tests/IntegrationTests/EndToEnd/` 下全部用例（30 个），其中与 M1-T6 直接相关：

| 测试方法 | 场景 | 断言 |
|---|---|---|
| `FoDicomScu_ToGatewayScp_StoresSupportedObject` | fo-dicom `DicomClient` SCU → Gateway C-STORE SCP | 入库 1 次 |
| `GatewayScu_ToDcmtkStorescp_DeliversSupportedObject` | Gateway（fo-dicom SCU）→ DCMTK `storescp` | 目标落盘且 SOP Instance UID 一致 |
| `DcmtkStorescu_ToGateway_ToDcmtkStorescp_DeliversObjectAndPreservesDataset` | DCMTK `storescu` → Gateway → DCMTK `storescp` 全链路 | 投递成功且数据集保持 |
| `DcmtkEchoscu_ToGateway_ReturnsSuccess` / `NodeEchoApi_GatewayAsScu_AgainstDcmtkStorescp_ReportsSuccessRejectionAndTimeout` | C-ECHO 双向与错误路径 | 成功/拒绝/超时结果正确 |
| `Storescu_ReceivesFailure_WhenIngestionFails`、`Storescu_ReceivesFailure_WhenIngestionThrows`、`Storescu_ReceivesFailure_WhenNoRoute_AndQuarantinesObject` | 异常路径无虚假成功 | `storescu` 返回失败状态；对象隔离 |
| `Dicom001`~`Dicom005`、`ConcurrentStoreLimit_*`、`Compat001_*` | M1 协议验收与兼容模式 | 结果与状态码符合文档 |

**执行命令：**

```bash
sg docker -c 'dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj --configuration Release --nologo'
```

**结果：** 30/30 通过。

### 2.3 宿主与 Docker 验证

- `./scripts/dev/verify-hosts.sh`：API `/health/live` 返回 `{"status":"ok",...}`；Worker 启动日志包含 `Worker host started` 与 `DICOM SCP listening`。
- `sg docker -c 'DOTNET_SDK_IMAGE=mcr.m.daocloud.io/dotnet/sdk:10.0 DOTNET_ASPNET_IMAGE=mcr.m.daocloud.io/dotnet/aspnet:10.0 ./scripts/dev/verify-docker.sh'`：本次环境直接访问 `mcr.microsoft.com` 发生连接重置，使用本机已缓存镜像的镜像地址覆盖 `DOTNET_SDK_IMAGE`/`DOTNET_ASPNET_IMAGE` 完成构建；`api`/`worker`/`postgres` 容器均 `healthy`，`/health/live` 与 `/health/ready` 返回正常，验证脚本通过。

---

## 3. 端到端验证结果

**报告文件：** `artifacts/verification/m1-t6-protocol-report.json`

### 3.1 结构化日志

- 所有 `GatewayCStoreScp` 日志模板均含 `CorrelationId`；同一 DICOM 连接的 C-ECHO 与 C-STORE 日志共享同一 ID。
- `DicomStoreScu` / `DicomEchoScu` 每次 `SendAsync` 生成 `CorrelationId`，警告日志模板包含该字段。
- PHI（PatientName / PatientID / AccessionNumber）不会出现在日志消息或结构化字段中；失败日志含 `FailureKind` 与 `ErrorCode`。
- Association 拒绝日志包含 `CorrelationId` 与 `CallingAE`，Called AE 不匹配时包含 `ExpectedAE`。

### 3.2 错误码与状态码

- 接收侧：`Capacity`/`Storage` → `A700`；`Validation` → `C000`；其他 → `0110`；成功 → `0000`。
- 接收对象校验：`UNSUPPORTED_SOP_CLASS` → `0122`；`UNSUPPORTED_TRANSFER_SYNTAX` → `C000`；`INVALID_DICOM_FILE`/其他 → `0110`。
- 发送侧：`C_STORE_{StatusCode:X4}` / `C_ECHO_{StatusCode:X4}`；`A700`/`0110`/`0213` 可重试；Error Comment 截断 64 字符。
- 规范文档：`docs/logging-and-error-codes.md`；支持矩阵：`docs/dicom-support-matrix.md` / `docs/dicom-support-matrix.en.md`。

### 3.3 Docker 镜像

- 镜像由 `deployment/docker/Dockerfile` 多阶段构建（Release publish，非 root 用户，内建健康检查）。
- API 与 Worker 容器健康；PostgreSQL 容器健康；`/health/live`、`/health/ready` 正常。

---

## 4. 单元测试覆盖

覆盖率门禁（排除 `Persistence/Migrations/`、`Persistence/Entities/`、`/obj/`）：

- 总体：行 2668/2731（97.7%）、分支 976/1044（93.5%）— PASS
- `ImagingFlow.Gateway.Dicom`：行 803/808（99.4%）、分支 317/326（97.2%）— PASS
- `ImagingFlow.Gateway.Core`：行 318/323（98.5%）、分支 191/196（97.4%）— PASS
- `ImagingFlow.Gateway.Api`：行 120/120（100.0%）、分支 42/44（95.5%）— PASS
- `ImagingFlow.Gateway.Nodes`：行 83/83（100.0%）、分支 45/46（97.8%）— PASS
- `ImagingFlow.Gateway.Persistence`：行 554/574（96.5%）、分支 70/74（94.6%）— PASS

---

## 5. 结论

M1-T6 验收项全部满足：

- 结构化日志、关联 ID、PHI 脱敏与错误码/状态码映射已实现并有单元测试与阶段验证覆盖。
- DCMTK + fo-dicom 双向集成测试通过，异常路径无虚假成功。
- 支持矩阵文档（中英文）与验证报告/JSON 归档完成。
- Docker 镜像构建与容器健康验证通过（使用本机镜像地址覆盖外部镜像仓库网络故障）。
- `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 756/756；覆盖率门禁通过；集成测试 30/30；`verify-hosts.sh` 通过；`verify-docker.sh` 通过。
