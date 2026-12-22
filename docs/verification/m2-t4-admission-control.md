# M2-T4 验证记录：Admission Control 与预留

- **日期：** 2026-12-22
- **任务：** [M2-T4](../M2里程碑开发任务计划.md)（容量准入、原子预留、增量核销、接收期容量保护流）

## 实现摘要

| 项 | 内容 |
|---|---|
| 卷无关抽象 | `Core/Contracts/StorageContracts.cs`：`IVolumeCapacityProvider`（`VolumeKey`/`Current`）、`ISpoolCapacityState` 增加 `ReservedBytes`/`SetReservedBytes`；`Storage/SpoolVolumeCapacityProvider` 适配 Spool；后续 M5/M6 卷可直接实现 provider |
| 准入控制 | `Storage/StorageReservationManager.cs` 实现 `IStorageAdmissionControl`：仅在 `SpoolVolumeLockState.IsHeld` 时启用；有效可用 = 快照 `freeBytes` − 未完成预留 − `EmergencyReserveBytes`；`Critical/Recovery/Offline`、探针不可用、空间不足均返回结构化 `StorageAdmissionRejection`，并写 `storage_protection_event(CapacityRejected)` + 结构化日志 |
| 预留租约 | `Storage/StorageReservationLease.cs`：请求开始预留 `InitialReservationBytes`；`EnsureCapacityAsync` 按 `ReservationIncrementBytes` 向上取整追加；`Commit(actualBytes)` 与 `Release()` 均幂等并一次性释放全部剩余预留；预留总量同步到 `ISpoolCapacityState.ReservedBytes` 并随监控快照落库 |
| Spool 增量回调 | `ISpoolStorage.WriteAsync` 新增带 `IStorageReservationLease?` 的重载（接口默认实现向后兼容）；`SpoolStorage` 分块写入时逐块调用 `EnsureCapacityAsync`，拒绝时抛出 `StorageCapacityException` 并清理临时文件；`CStoreIngestionRequest` 增加可选 `ReservationLease` |
| 接收期保护流 | `Storage/IReceiveCapacityGuard.cs`、`ReceiveCapacityGuard.cs`：用 `IDiskCapacityProbe` 实时复采样，校验不击穿 `MinimumFreeSpaceBytes + EmergencyReserveBytes`（探针失败同样拒绝），写 `ReceiveAborted` 事件；`Storage/CapacityGuardNetworkStream.cs` 包装 `INetworkStream`，累计读取达到 `ReceiveGuardChunkBytes` 即复检，失败抛 `IOException` 中止关联读取 |
| SCP 接入 | `Dicom/GatewayCStoreScp.cs`：请求开始时调用 `IStorageAdmissionControl.TryBeginAsync`，Critical/不足时删除临时文件并返回 `0xA700`；成功 `Commit`、失败/异常 `finally Release`；`GatewayCStoreScpServer`/`DicomScpHostedService` 注入准入控制与网络流包装器；`SpoolStartupHostedService` 获取卷锁后置位共享锁状态 |
| 组合根 | WorkerHost 注册 `SpoolVolumeLockState`、`IVolumeCapacityProvider`、`IStorageAdmissionControl`、`IReceiveCapacityGuard` 及流包装工厂；Storage 项目增加 fo-dicom 包引用以包装 `INetworkStream` |

## 测试证据

命令：`dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release`

结果：`Passed: 863, Failed: 0`，T4 新增覆盖：

- `Storage/StorageReservationManagerTests`：未持卷锁拒绝、Critical 拒绝、快照不可用拒绝、初始预留授予并发布预留、有效可用不足拒绝、20 并发请求仅 5 个成功且预留不超限、增量追加（向上取整）、可用不足追加失败保留原预留并写 `CAPACITY_EXHAUSTED` 事件、已终态租约返回 false、Commit/Release 幂等且不重复扣减、释放后预留归零。
- `Storage/ReceiveCapacityGuardTests`：高于阈值放行、等于预留阈值拒绝、探针不可用拒绝、`ReportAbortAsync` 写 `ReceiveAborted` 事件；容量保护流正常透传、超块检测失败抛 `IOException` 并记录中止原因与事件、同步读同样校验。
- `Storage/SpoolStorageTests`：带租约写入上报累计字节、租约拒绝时抛出 `StorageCapacityException` 且临时目录与目标均无残留。
- `Ingestion/CStoreIngestionServiceTests`：租约耗尽时返回 `Capacity` 失败并删除临时文件、不隔离。
- `Dicom/GatewayCStoreScpTests`：准入拒绝返回 `0xA700` 且删除临时文件、不调用摄取；成功提交租约字节；摄取失败释放租约。

## 偏差与说明

- 请求级准入在 `OnCStoreRequestAsync` 开始时执行，`SopInstanceUid` 此时传入 null（事件中的 `sop_instance_uid` 可为空）；后续 T5 可结合 DICOM 字段补充。
- 接收期保护通过 `GatewayCStoreScpServer` 的网络流包装工厂接入；Dicom 模块不引用 Storage，组合根完成装配。
- `CapacityGuardNetworkStream` 类型名保留计划预期名称，按 CA1711 添加了局部抑制说明。
- 真实磁盘集成：`tests/IntegrationTests/EndToEnd/StorageRealDiskBudgetTests.cs`（真实 `FileSystemDiskCapacityProbe` + `SpoolStorage`）已在本机执行 2/2 通过：并发预留受预算约束且不超限、写中途预留耗尽抛 `CAPACITY_EXHAUSTED`、临时文件清理并释放预留。
- 多进程集成：`tests/IntegrationTests/EndToEnd/StorageProtocolIntegrationTests.cs`（WorkerHost Warning 正常接收、Critical `0xA700` 拒绝）已编写并编译通过，受当前环境 Docker/PostgreSQL 不可用限制待 CI/开发机执行。
