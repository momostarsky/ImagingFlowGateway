# M1-T2 C-ECHO SCP/SCU 验证报告

**日期：** 2026-12-20  
**任务：** M1-T2 实现 C-ECHO SCP/SCU  
**验证环境：** Linux（Ubuntu 24.04.5 LTS）、.NET SDK 10.0.405、DCMTK 3.6.6、PostgreSQL 16（Testcontainers `postgres:16-alpine`）、fo-dicom 5.2.6、fo-dicom.Codecs 6.1.3（Efferent Health）

---

## 1. 验证目标

1. Gateway 作为 C-ECHO SCP：DCMTK `echoscu` 使用正确 Called AE 返回成功；错误 Called AE 被明确拒绝（无虚假成功）。
2. Gateway 作为 C-ECHO SCU：通过 `POST /api/v1/nodes/{id}/echo` 对远端节点执行 C-ECHO；DCMTK `storescp`（替代 `echoscp`，可响应 C-ECHO）返回成功。
3. 超时/拒绝路径明确：`storescp --refuse` 返回 `ASSOCIATION_REJECTED`；挂起对端返回 `ECHO_TIMEOUT`；本地节点返回 `VALIDATION_FAILED`；未知节点返回 `NODE_NOT_FOUND`。
4. 状态码映射、超时配置、Association 参数构造均有单元测试覆盖。

---

## 2. 自动化测试

### 2.1 单元测试

**测试类：** `tests/UnitTests/Dicom/DicomEchoScuTests.cs`（20 个）、`tests/UnitTests/Api/NodeApiMapperTests.cs`（新增 7 个）

| 覆盖点 | 测试示例 |
|---|---|
| 状态码映射 | `SendAsync_Succeeds_WhenScpRespondsWithSuccess`、`SendAsync_Succeeds_WhenScpRespondsWithWarning`、`SendAsync_ReturnsNonRetryableFailure_WhenScpRespondsWithFailureStatus`（`C_ECHO_0110`） |
| 超时配置 | `SendAsync_ReturnsRetryableTimeout_WhenRequestTimesOut`、`SendAsync_ReturnsRetryableTimeout_WhenAssociationRequestTimesOut` |
| 无响应 | `SendAsync_ReturnsRetryableNoResponse_WhenNoResponseReceived` |
| Association 参数构造 | `SendAsync_ConfiguresClientTimeoutsFromOptions`、`SendAsync_UsesRequestHostPortAndAeTitles` |
| 拒绝/异常 | `SendAsync_ReturnsNonRetryableFailure_WhenAssociationRejected`、`SendAsync_ReturnsRetryableError_WhenClientThrows` |
| 请求校验 | `SendAsync_ReturnsInvalidRequest_WhenFieldsMissing`、`SendAsync_ReturnsInvalidRequest_WhenPortOutOfRange` |
| 取消 | `SendAsync_Rethrows_WhenCallerCancels` |
| API 映射 | `TryCreateEchoRequest_*`（本地节点/禁用节点/缺少 Host/非法端口/空 CallingAe/成功）、`ToEchoResponse_*` |

**执行命令：**

```bash
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release --nologo
```

**结果：** 605/605 通过。

### 2.2 集成测试

**测试类：** `tests/IntegrationTests/EndToEnd/CEchoIntegrationTests.cs`（2 个）

| 测试方法 | 场景 | 断言 |
|---|---|---|
| `DcmtkEchoscu_ToGateway_ReturnsSuccess` | DCMTK `echoscu` → Gateway C-ECHO SCP | 正确 Called AE 退出码 0；错误 Called AE 退出码非 0 |
| `NodeEchoApi_GatewayAsScu_AgainstDcmtkStorescp_ReportsSuccessRejectionAndTimeout` | Gateway C-ECHO SCU → DCMTK `storescp` / `storescp --refuse` / 挂起 TCP 对端 | 可达节点 200 且 `StatusCode=0x0000`；拒绝节点 502 `ASSOCIATION_REJECTED`；挂起节点 502 `ECHO_TIMEOUT`；本地节点 400 `VALIDATION_FAILED`；未知节点 404 `NODE_NOT_FOUND` |

**执行命令：**

```bash
sg docker -c 'dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj --configuration Release --nologo'
```

**结果：** 14/14 通过（含 M0-T6 与 M1-T1 既有集成测试）。

---

## 3. 端到端验证结果

**报告文件：** `artifacts/verification/m1-t2-cecho.json`

### 3.1 Gateway 作为 C-ECHO SCP

- `echoscu -aet TEST_SCU -aec IMAGINGFLOW 127.0.0.1 <gatewayPort>` 退出码 0。
- `echoscu -aet TEST_SCU -aec WRONG_AE 127.0.0.1 <gatewayPort>` 退出码非 0（Association 被拒绝）。

### 3.2 Gateway 作为 C-ECHO SCU

- 可达节点（DCMTK `storescp`）：`POST /api/v1/nodes/{id}/echo` 返回 200，`success=true`，`statusCode=0`。
- 拒绝节点（DCMTK `storescp --refuse`）：返回 502，`errorCode=ASSOCIATION_REJECTED`。
- 挂起对端（接受 TCP 但不响应 Association）：返回 502，`errorCode=ECHO_TIMEOUT`。
- 本地节点：返回 400，`errorCode=VALIDATION_FAILED`。
- 未知节点：返回 404，`errorCode=NODE_NOT_FOUND`。

### 3.3 超时配置

C-ECHO 复用 `Dicom:DeliveryRequestTimeoutSeconds`（连接、Association 请求/释放与请求超时统一使用该值），集成测试中配置为 2 秒以验证超时路径。

---

## 4. 单元测试覆盖

覆盖率门禁（排除 `Persistence/Migrations/`、`Persistence/Entities/`、`/obj/`）：

- 总体：行 2286/2344（97.5%）、分支 838/902（92.9%）— PASS
- `ImagingFlow.Gateway.Dicom`：行 468/468（100.0%）、分支 203/210（96.7%）— PASS
- `ImagingFlow.Gateway.Api`：行 120/120（100.0%）、分支 42/44（95.5%）— PASS
- `ImagingFlow.Gateway.Core`：行 287/292（98.3%）、分支 171/174（98.3%）— PASS

---

## 5. 结论

M1-T2 验收项全部满足：

- DCMTK `echoscu` 验证 Gateway 作为 C-ECHO SCP 成功，错误 Called AE 被拒绝。
- DCMTK `storescp` 验证 Gateway 作为 C-ECHO SCU 成功；拒绝、超时、本地节点、未知节点路径均返回明确错误码，无虚假成功。
- 状态码映射、超时配置、Association 参数构造单元测试通过。
- `dotnet build` 零警告；`dotnet format --verify-no-changes` 通过；单元测试 605/605；集成测试 14/14；`verify-hosts.sh` 通过。
