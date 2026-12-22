# M2-T3 验证记录：StorageMonitorService 与状态查询

- **日期：** 2026-12-22
- **任务：** [M2-T3](../M2里程碑开发任务计划.md)（磁盘采样、滞回状态机、快照落库、只读状态 API）

## 实现摘要

| 项 | 内容 |
|---|---|
| 容量探针 | `Storage/FileSystemDiskCapacityProbe.cs`：`DriveInfo` 采集总容量/可用空间，递归统计 Spool 目录占用；空路径/IO/权限/非就绪返回 `CAPACITY_PROBE_FAILED` 不可用样本 |
| 状态机 | `Storage/StorageProtectionStateMachine.cs`：纯函数；百分比或绝对容量（`MinimumFreeSpaceBytes + EmergencyReserveBytes`）任一触发 Critical；Warning 阈值；`Critical → Recovery → Normal` 滞回（百分比 +5 与字节缓冲双条件）；恢复阈值再跌破回到 Critical |
| 快照状态 | `Core/Contracts/StorageContracts.cs` 的 `StorageCapacitySnapshot`、`ISpoolCapacityState`、`IDiskCapacityProbe`、`IStorageVolumeStore`；`Storage/SpoolCapacityState.cs` 线程安全发布；`StorageVolumeStore` 实现存储接口 |
| 监控服务 | `Storage/StorageMonitorService.cs`：`StartAsync` 初始化/复用本地卷并同步首采，之后按 `MonitorIntervalSeconds` 周期采样；每次采样更新内存快照、写 `storage_volume`（容量/空闲/占用/预留/状态/`last_checked_at`/`state_changed_at`）；仅状态变化时写一条 `storage_protection_event(StateChanged)`（`CAPACITY_THRESHOLD_TRANSITION` 或 `CAPACITY_PROBE_FAILED`），同状态重复采样不重复写事件 |
| 启动顺序 | WorkerHost：`SpoolStartupHostedService → StorageMonitorService → DicomScpHostedService`，首采先于 DICOM 监听 |
| 状态 API | `GET /api/v1/storage/status`（ApiHost 读数据库 `storage_volume` 快照，返回 `status`、`receptionAllowed`、`capacityBytes`、`freeBytes`、`freePercent`、`spoolUsedBytes`、`reservedBytes`、`lastCheckedAt`、`stateChangedAt` 与阈值；卷未初始化返回 404 `STORAGE_VOLUME_NOT_FOUND`） |
| 配置与文档 | WorkerHost/ApiHost `appsettings.json` 默认 `Storage` 段；`.env.example`、`docker-compose.yml` 注入；`README.md`、`docs/logging-and-error-codes.md` 同步阈值/校验/事件说明 |

## 测试证据

### 单元测试（已执行）

命令：`dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release`

结果：`Passed: 839, Failed: 0`，T3 新增覆盖：

- `Storage/StorageProtectionStateMachineTests`：Normal/Warning/Critical/Recovery 迁移、百分比与绝对容量任一触发、边界（等于阈值）、`Critical → Recovery → Normal`、百分比滞回与字节缓冲、恢复期间再跌破回 Critical、Warning 回 Normal 边界、阈值计算。
- `Storage/StorageMonitorServiceTests`：`StartAsync` 同步首采并更新 `storage_volume`；状态变化时每次仅写一条事件、同状态重复采样不写事件、阈值字段正确；探针不可用发布 `Offline` 且写 `CAPACITY_PROBE_FAILED` 事件；无变化不写事件。
- `Storage/FileSystemDiskCapacityProbeTests`：DriveInfo 可用采样与 Spool 递归字节统计（含嵌套目录）、目录不存在返回 0、空路径不可用。
- `Api/StorageApiMapperTests`：字段与阈值映射、`receptionAllowed` 仅 Normal/Warning 且要求已采样、零容量与未采样处理。

### 集成测试（编写中/待 CI）

REC-004 / STO-002 的 API 可查与 `last_checked_at` 推进依赖 WorkerHost + PostgreSQL + ApiHost 多进程环境；本执行环境无法访问 Docker（Testcontainers 不可用），相关验证需在具备 Docker 的 CI/开发机执行，并补充 `storage_volume` 快照与 `/api/v1/storage/status` 响应证据。

## 偏差与说明

- ApiHost 仅读取数据库快照（延迟 ≤ 一个监控周期），响应包含 `lastCheckedAt`/`stateChangedAt`；实时判定在 WorkerHost 内执行。
- `StorageMonitorService` 采样持久化失败仅记录告警日志，不终止监控循环；首采在 `StartAsync` 内同步执行，若卷初始化失败则启动失败（fail-fast）。
- 状态机不负责暂停/恢复接收的 I/O 拦截，准入控制在 M2-T4 使用 `StorageCapacitySnapshot.Status` 与 `ReceptionAllowed`。
