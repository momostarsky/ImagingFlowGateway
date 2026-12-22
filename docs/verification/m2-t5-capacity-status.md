# M2-T5 验证记录：容量拒绝状态码与阶段行为

- **日期：** 2026-12-22
- **任务：** [M2-T5](../M2里程碑开发任务计划.md)（分阶段状态码、`0xA700`、清理/释放/事件顺序、DCMTK 拒绝验证）

## 实现摘要

| 项 | 内容 |
|---|---|
| 状态码映射 | `Dicom/DicomStatusMapper.cs`：新增 `MapRejectionReason`（容量/保护/上限/中止原因 → `0xA700`；落盘/DB 失败 → `0x0110`）与 `RequiresAssociationAbort`；`MapFailureKind(CStoreFailureKind.Storage)` 按 3.4 表由 `0xA700` 调整为 `0x0110`（`Capacity` 仍为 `0xA700`） |
| SCP 阶段行为 | `Dicom/GatewayCStoreScp.cs`：请求开始准入拒绝返回 `0xA700` 并删除临时文件；超过 `MaxObjectSizeBytes` 删除临时文件、写 `CapacityRejected(MAX_OBJECT_SIZE_EXCEEDED)` 事件并释放预留；写入中途容量失败由摄取层删除临时文件、SCP 写事件并释放预留；落盘/DB 失败写 `CapacityRejected(SPOOL_WRITE_FAILED/PERSISTENCE_FAILED)` 事件并释放预留；所有失败路径不产生成功记录 |
| 事件装配 | `GatewayCStoreScpServer`、`DicomScpHostedService` 传递 `IStorageProtectionEventWriter`，WorkerHost DI 注入既有写入器 |
| 文档 | `docs/logging-and-error-codes.md` 新增 2.2.0 分阶段拒绝矩阵与错误码；`docs/dicom-support-matrix.md` 新增 4.1 容量拒绝状态码与发送端行为 |
| DCMTK 脚本 | `scripts/test/m2-capacity-rejection.sh`：生成合成 DICOM、以极大 `MinimumFreeSpaceBytes` 启动 WorkerHost 强制 Critical、执行 `storescu -v`、校验退出码非 0 / 输出 `0xA700` / 无成功状态 / Worker 日志含 `STORAGE_PROTECTION_CRITICAL`，输出 `artifacts/verification/m2-capacity-rejection.json` |

## 测试证据

命令：`dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release`

结果：`Passed: 877, Failed: 0`，T5 新增/更新覆盖：

- `Dicom/DicomStatusMapperTests`：`STORAGE_PROTECTION_CRITICAL`/`CAPACITY_RESERVATION_FAILED`/`CAPACITY_EXHAUSTED`/`MAX_OBJECT_SIZE_EXCEEDED`/`RECEIVE_GUARD_ABORTED` → `0xA700`；`SPOOL_WRITE_FAILED`/`PERSISTENCE_FAILED`/未知原因 → `0x0110`；`MapFailureKind(Storage)` → `0x0110`；`RequiresAssociationAbort` 仅对 `RECEIVE_GUARD_ABORTED` 为真。
- `Dicom/GatewayCStoreScpTests`：准入拒绝返回 `0xA700`、临时文件删除且不调用摄取；`MaxObjectSizeBytes` 拒绝写 `MAX_OBJECT_SIZE_EXCEEDED` 事件、删除临时文件、释放预留；`Persistence`/`Storage` 失败分别返回 `0x0110`、写事件、释放预留；容量失败删除临时文件并释放预留；成功提交租约。

### 集成 / DCMTK（待具备环境执行）

- `scripts/test/m2-capacity-rejection.sh` 语法检查通过（`bash -n`），并已补充 Spool `temp`/`incoming` 残留计数校验（写入结果 JSON）；本机 DCMTK `storescu v3.6.6` 可用；当前执行环境 Docker 不可访问且无可用 PostgreSQL，无法启动 WorkerHost 完成真实 `storescu` 拒绝闭环（STO-001/STO-002）。
- 等价多进程用例已加入 `tests/IntegrationTests/EndToEnd/StorageProtocolIntegrationTests.cs`（`WorkerHost_CriticalStatus_RejectsCStoreWithA700_AndRecordsRejection`、`WorkerHost_WarningStatus_AcceptsStoreAndPersistsObject`），编译通过待具备 Docker/PostgreSQL/DCMTK 环境执行。
- 需在具备 PostgreSQL 的 CI/开发机执行：构建 Release → 运行脚本 → 保存 `artifacts/verification/m2-capacity-rejection.json` 与 `docs/verification/` 证据；并补充 DB 无对象/存储/任务记录、Spool 无临时文件、Warning 正常接收、超 `MaxObjectSizeBytes` 与关联中止发送端行为验证。
- `docs/verification/m1-t3-cstore.md` 中“容量/存储 → 0xA700”的旧描述由本任务按 M2 3.4 表细化：容量/保护/上限保持 `0xA700`，落盘/DB 失败改为 `0x0110`。
