# M2-T2 验证记录：元数据校验与存储实体持久化

- **日期：** 2026-12-22
- **任务：** [M2-T2](../M2里程碑开发任务计划.md)（统一接入校验、存储保护事件与存储实体/迁移、启动扫描缺失标记）
- **版本：** 0.2（进行中）

## 实现摘要

| 项 | 内容 |
|---|---|
| 统一校验器 | `Dicom/DicomIngestionValidator.cs`（`IIngestionValidator` 契约在 `Core/Contracts/IngestionContracts.cs`）：文件存在/非空/大小上限、DICOM 可解析、SOP Class / Transfer Syntax 支持、UID 语法、`MediaStorageSOPInstanceUID` 一致性、单次流式 SHA-256、许可式传输语法标记 |
| SCP 接入 | `GatewayCStoreScp` / `GatewayCStoreScpServer` 改为调用统一校验器；错误码→DICOM 状态映射（`MAX_OBJECT_SIZE_EXCEEDED`→`A700`）；保留原有许可式解析审计与失败清理 |
| 入库服务 | `CStoreIngestionService` 注入 `IIngestionValidator` 做请求级校验；默认回退 `RequestOnlyIngestionValidator` 以保持核心模块仅依赖 Core |
| 存储配置 | `StorageOptions` + `StorageOptionsValidator` + `GatewayHostConfiguration.BindStorageOptions`；WorkerHost / ApiHost 注册并加入 `appsettings.json` 默认 `Storage` 配置段 |
| 存储实体 | 新增 `storage_protection_event`；`storage_volume` 增列 `spool_used_bytes`/`reserved_bytes`/`state_changed_at`；`cleanup_job` 增列 `mode`（唯一模式字段，默认 `DryRun`）/`candidate_count`/`candidate_bytes` |
| 迁移 | `20261222004705_AddStorageProtectionSchema`：只向前兼容（新增表/列、无破坏性操作） |
| 存储服务 | `StorageVolumeStore`（按 path upsert、快照更新）、`StorageProtectionEventWriter`（字段截断）、`CleanupJobStore`、`SpoolObjectIndex` 实现 `ISpoolConsistencyStore.MarkMissingAsync`（`Missing` + `StartupConsistency` 事件） |
| 启动扫描 | `SpoolStartupScanner` 将缺失对象交 `ISpoolConsistencyStore` 写库/事件；隔离残留/孤儿时通过 `IStorageProtectionEventWriter` 写 `StartupConsistency` 事件（文件级一致性唯一归属 M2，M3-T4 仅任务级） |

## 测试证据

### 单元测试（已执行）

命令：

```bash
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release
```

结果：`Passed: 807, Failed: 0`，新增覆盖：

- `Ingestion/DicomIngestionValidatorTests`：合法/缺失/空文件/非 DICOM/超限/不支持 SOP Class/MediaStorage UID 不一致；请求级路径/大小/SHA/UID 校验。
- `Configuration/StorageOptionsValidatorTests`：默认值、百分比边界、`Warning > Critical`、滞回边界、非正周期/预留/步长、负字节配置、`IsHighRiskCleanupEnabled`。
- `Storage/SpoolStartupScannerConsistencyTests`：缺失对象调用一致性存储（时间戳一致）、孤儿隔离写入 `StartupConsistency` 事件、无一致性存储时保持既有行为。
- `Persistence/GatewayDbContextModelTests`：`storage_protection_event` 表、20 个实体、`cleanup_job.mode` / 事件列类型与枚举字符串转换。

### 集成测试（已编写，本环境未执行）

新增/调整：

- `Persistence/GatewayMigrationTests`：干净库执行全部迁移并创建 `storage_protection_event`；迁移幂等（2 个迁移）；全部迁移无破坏性操作。
- `Persistence/StorageProtectionPersistenceTests`：卷 upsert 幂等与快照更新；事件字段与截断；`cleanup_job` dry-run 字段；`SpoolObjectIndex.MarkMissingAsync` 更新 `Missing` 并写事件。
- `EndToEnd/SpoolStartupRecoveryTests`：WorkerHost 启动后验证缺失对象 `local_storage_status=Missing`，`StartupConsistency` 事件包含 `MISSING_OBJECT_FILE` 与 `ORPHAN_OBJECT_FILE`。

未执行原因：当前执行环境无法访问 Docker 守护进程（`/var/run/docker.sock` 权限拒绝，`sg docker` 不可用），Testcontainers 无法启动 PostgreSQL；需在具备 Docker 权限的 CI/开发机执行 `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj --configuration Release` 并补充结果。

## 偏差与说明

- 校验器实现位于 `Dicom/DicomIngestionValidator.cs`（计划原路径 `Ingestion/DicomIngestionValidator.cs`）：仓库架构测试要求各领域模块仅引用 Core，`Ingestion` 项目不能引用 `Dicom`，因此实现置于 `Dicom` 项目并保留 `ImagingFlow.Gateway.Ingestion` 命名空间；契约仍在 Core，SCP 与 Host DI 直接使用该实现，`Ingestion` 仅保留请求级回退校验器。
- `storage_protection_event.volume_id` 允许为空：启动一致性事件发生在卷快照初始化之前；T3 起容量事件写入具体卷 ID。
- 事件写入/缺失标记均在同一 `DbContext` 事务内完成；`GatewayDbContext` 迁移只新增对象，不修改既有表行为。
