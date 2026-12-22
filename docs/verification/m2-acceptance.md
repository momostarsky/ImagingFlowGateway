# M2 里程碑验收汇总：可靠接收与存储容量保护

- **日期：** 2026-12-22
- **目标版本：** 0.2（计划 tag `v0.2-m2`）
- **任务范围：** M2-T1 ～ M2-T7
- **执行依据：** [M2里程碑开发任务计划.md](../M2里程碑开发任务计划.md)、[ImagingFlowGatway技术方案.md](../ImagingFlowGatway技术方案.md)

## 1. 任务完成情况

| 任务 | 状态 | 核心产出 | 验证记录 |
|---|---|---|---|
| M2-T1 | 已完成 | Spool 布局、原子写入、隔离区、启动扫描与孤儿恢复 | [m2-t1-spool-startup.md](./m2-t1-spool-startup.md) |
| M2-T2 | 已完成 | DICOM 元数据校验与 SHA-256、存储保护 schema 迁移、`cleanup_job.mode`、缺失对象标记与启动一致性事件 | [m2-t2-ingestion-persistence.md](./m2-t2-ingestion-persistence.md) |
| M2-T3 | 已完成 | 磁盘探针、带滞回状态机、`StorageMonitorService`、`storage_volume` 快照与 `GET /api/v1/storage/status` | [m2-t3-storage-monitor.md](./m2-t3-storage-monitor.md) |
| M2-T4 | 已完成 | 卷无关 `IVolumeCapacityProvider`、Admission Control 原子预留/增量/核销、接收期容量保护流、SCP 接入 | [m2-t4-admission-control.md](./m2-t4-admission-control.md) |
| M2-T5 | 已完成（单测）；DCMTK 闭环待环境 | 分阶段状态码矩阵（`0xA700`/`0x0110`）、拒绝清理/释放/事件、`scripts/test/m2-capacity-rejection.sh` | [m2-t5-capacity-status.md](./m2-t5-capacity-status.md) |
| M2-T6 | 已完成 | 事件查询与策略 API、`/storage/status` 拒绝原因与预留明细、Recovery 滞回与并发事件去重、策略审计 | [m2-t6-storage-apis.md](./m2-t6-storage-apis.md) |
| M2-T7 | 已完成 | `RetentionEvaluator` 唯一判定、候选计算、dry-run 服务与清理 API、容量规划文档 | [m2-t7-retention-dryrun.md](./m2-t7-retention-dryrun.md) |

## 2. 验收标准映射

| 用例 | 要求 | 实现与证据 | 状态 |
|---|---|---|---|
| STO-001 | 空间不足时明确 Failure 且无成功记录；DCMTK 识别拒绝 | Admission/SCP 返回 `0xA700`；`DicomStatusMapperTests`、`GatewayCStoreScpTests`；`scripts/test/m2-capacity-rejection.sh` 已就绪（需 PostgreSQL/WorkerHost 环境执行） | 单测通过；DCMTK 实测待环境 |
| STO-002 | 阈值触发与状态查询 API 正确；拒绝原因可查 | 状态机单测；`StorageMonitorServiceTests`；`StorageApiMapperTests`（`/storage/status` + `lastRejection`）；状态迁移写 `StateChanged` 事件 | 单测通过；多进程集成待环境 |
| STO-003 | 并发预留不超额 | `StorageReservationManagerTests`（20 并发仅 5 个按容量成功、预留不超限） | 通过 |
| STO-004 | 失败/取消释放预留、未知大小/大对象增量不超额 | 租约 `EnsureCapacityAsync` 向上取整、`Commit`/`Release` 幂等；`SpoolStorage` 分块回调；`GatewayCStoreScpTests` 失败释放 | 通过 |
| STO-005 | 滞回正确（含 Recovery） | `StorageProtectionStateMachineTests` 全部迁移与边界；`StorageMonitorServiceTests` 并发采样单事件 | 通过（进程级恢复集成待环境） |
| STO-006 | 卷锁约束、断开释放、重启重建 | `SpoolVolumeLockState` 未持锁拒绝；`TryBeginAsync_Rejects_WhenVolumeLockNotHeld`；预留内存态随释放归零；启动扫描/卷快照初始化 | 单测通过；进程重启集成待环境 |
| STO-007 | 策略变更审计、策略与事件可查 | `StoragePolicyAndEventStoreTests`（InMemory）：播种默认、校验、高风险二次确认、审计 `STORAGE_POLICY_CHANGED`、事件时间/类型/分页查询 | 查询逻辑通过；PostgreSQL 集成待环境 |
| REC-001 | 进程重启任务级恢复 | 按决策由 M3-T4 交付；M2 仅验接收侧一致性（启动扫描缺失/孤儿/残留事件） | 归属 M3-T4（已确认） |
| REC-002 | 对象落盘后记录 `Persisted`，哈希一致 | 现有多项单测与 T2 集成测试（已编写）；`CStoreIngestionService`/`SpoolStorage` | 单测通过；集成待环境 |
| REC-003 | DB 失败不返回成功 | `CStoreIngestionServiceTests` 持久化失败隔离并返回失败；无虚假成功 | 通过 |
| REC-004 | WorkerHost 启动后卷快照与 `last_checked_at`、Critical 状态 API 可见 | `StorageMonitorService` 首采先于 DICOM 监听；状态 API 映射 | 单测通过；多进程集成待环境 |
| LIFE-001 | 未达保留期不清理 | `RetentionEvaluatorTests` 边界（恰好 N 天 / N 天前 1 秒 / 未来时间） | 通过 |
| LIFE-002 | 转发任务未全部 Delivered 不清理 | `RetentionEvaluatorTests`（无任务、Pending/InProgress/RetryWait/Cancelled、任一 Failed） | 通过 |
| LIFE-005 | 无已验证副本默认不自动清理；高风险仅标记不删除 | `RetentionEvaluatorTests`（`NO_VERIFIED_ARCHIVE` / `HIGH_RISK_NO_ARCHIVE`）；`CleanupDryRunServiceTests`（`deleted_count=0`，文件未删除） | 通过 |

## 3. 构建、格式与测试证据

| 检查 | 命令 | 结果 |
|---|---|---|
| Release 构建 | `dotnet build ImagingFlowGateway.sln -c Release` | `Build succeeded.`（0 warning，TreatWarningsAsErrors 开启） |
| 代码格式 | `dotnet format ImagingFlowGateway.sln --no-restore` + `--verify-no-changes` | 通过 |
| 单元测试 | `dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release` | `Passed: 923, Failed: 0`（含架构依赖规则、文档一致性、T2–T7 新增测试） |
| 脚本语法 | `bash -n scripts/test/m2-capacity-rejection.sh` | 通过；脚本已补充 Spool `temp`/`incoming` 残留文件计数校验并写入结果 JSON；本机 DCMTK `storescu/echoscu/storescp v3.6.6` 可用 |
| 真实磁盘预留集成 | `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --filter FullyQualifiedName~StorageRealDiskBudgetTests` | `Passed: 2, Failed: 0`：真实 `DriveInfo` 预算下并发预留、写中途耗尽清理临时文件与释放预留；无需 Docker/PostgreSQL |
| 集成测试（PostgreSQL/Testcontainers/DCMTK） | `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --filter FullyQualifiedName!~StorageRealDiskBudgetTests` | **未执行（依赖 Docker/PostgreSQL）**：已编写 5 个 M2 新增多进程用例（API 状态/事件/策略/dry-run 3 个、WorkerHost Warning/Critical+DCMTK 2 个），编译通过；当前环境 `/var/run/docker.sock` 拒绝访问（进程缺少 `docker` 组且容器内无法 `sg`/`newgrp`）且无本地 PostgreSQL |
| DCMTK 拒绝闭环 | `scripts/test/m2-capacity-rejection.sh` | **未执行**：依赖 PostgreSQL 与 WorkerHost；需在具备环境执行并归档 `artifacts/verification/m2-capacity-rejection.json`；等价 WorkerHost+storescu 用例已加入 `StorageProtocolIntegrationTests` |

说明：全量单元测试运行中偶发 fo-dicom 并发初始化相关抖动（单测单独执行与复跑通过）；最终全量复跑 `923/923` 通过。建议 CI 串行或重试关键互操作用例。

## 4. 关键设计决策与偏差

1. **DICOM 校验器归属**：为满足“领域模块仅引用 Core”，`DicomIngestionValidator` 实现在 Dicom 项目（命名空间保留 `ImagingFlow.Gateway.Ingestion`），Ingestion 内部保留请求级回退校验器。
2. **接收期流量保护装配**：Dicom 模块不引用 Storage；`GatewayCStoreScpServer` 接受 `Func<INetworkStream, INetworkStream>` 包装工厂，由 WorkerHost 组合根注入 `CapacityGuardNetworkStream`。Storage 项目增加 fo-dicom 包引用以包装 `INetworkStream`；`CapacityGuardNetworkStream` 命名按 CA1711 局部抑制说明。
3. **`cleanup_job.mode`**：统一模式枚举 `DryRun`/`VerifiedCleanup`/`HighRiskNoArchive`，未引入 `is_dry_run`；M2 只有 `DryRun`，`deleted_count=0`，不注册删除型 Worker。
4. **保留/清理判定唯一归属**：`RetentionEvaluator`（Lifecycle）为唯一判定；判定结果 DTO 置于 Core（`CleanupContracts.cs`）以满足 API 等模块仅引用 Core 的架构约束；M5 执行器复用判定不重写门禁。
5. **状态码细化**：按 M2 3.4 表，落盘/DB 失败由 M1 的 `0xA700` 调整为 `0x0110`（`SPOOL_WRITE_FAILED`/`PERSISTENCE_FAILED`），容量/保护/上限仍为 `0xA700`；相关测试与文档已同步，M1 验证记录保留历史结果并在此说明。
6. **卷无关预留抽象**：提供 `IVolumeCapacityProvider`（`VolumeKey`/`Current`）与 `StorageReservationManager`，Spool 通过 `SpoolVolumeCapacityProvider` 适配，供 M5/M6 复用。
7. **事件去重**：状态迁移仅状态变化时写事件；`StorageMonitorService.SampleOnceAsync` 串行化避免并发重复事件；接收期/请求期/上限/落盘失败分别写对应 `storage_protection_event`（`CapacityRejected`/`ReceiveAborted`/`StateChanged`/`StartupConsistency`/`CleanupDryRun`）。
8. **API**：0.2 阶段管理 API 未认证（M4-T1 交付），仅绑定 `127.0.0.1`，禁止对外暴露。

## 5. 尚未完成的外部环境项与后续动作

1. 在具备 Docker/PostgreSQL/DCMTK 的 CI 或开发机执行：
   - `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release`（迁移幂等、持久化、启动恢复、节点/ECHO/C-STORE 等现有集成测试）；
   - `scripts/test/m2-capacity-rejection.sh` 保存拒绝 JSON 与日志；
   - 补充 M2-T3/T4/T6/T7 多进程集成验证（REC-004、STO-001/002/005/007、LIFE-001/002/005、策略/事件 API、dry-run 不改文件）。
2. 按已确认的版本控制约定提交 T3–T7 改动并打 tag `v0.2-m2`：M2-T3～T7 与 M3-T1 已随 commit `e269e4b` 提交；tag `v0.2-m2` 尚未创建（待明确要求）。
3. 完成后在 CI 门禁（`scripts/ci/check-coverage.sh`、文档检查）确认覆盖率与质量门禁，再进入 M3 后续任务。

## 6. 集成项复核补充（2026-12-22）

| 项 | 结果 |
|---|---|
| 环境检查 | `docker` CLI 存在，但当前用户进程会话未包含 `docker` 组（`/etc/group` 有 `docker:x:999:dhz`，容器内 `sg docker` 报无法设置组）；`/var/run/docker.sock` 为 `root:docker 660` 不可访问；无本地 PostgreSQL 二进制或 5432 监听；DCMTK `storescu/echoscu/storescp v3.6.6` 可用 |
| 新增集成用例 | `tests/IntegrationTests/Api/StorageApiIntegrationTests.cs`（状态/事件查询与最新拒绝摘要、策略默认/校验/审计、清理 dry-run 与高风险只标记不删除）；`tests/IntegrationTests/EndToEnd/StorageProtocolIntegrationTests.cs`（WorkerHost Warning 正常接收并落盘、Critical 强制 `0xA700` 拒绝+事件+无残留+`last_checked_at` 推进）；`tests/IntegrationTests/EndToEnd/StorageRealDiskBudgetTests.cs`（真实磁盘预算并发预留、写中途耗尽清理与释放） |
| 本地已执行 | `StorageRealDiskBudgetTests`：2/2 通过；全量单元测试 1000/1000 通过；Release 全量构建 0 warning/0 error；`dotnet format --verify-no-changes` 通过；`bash -n scripts/test/m2-capacity-rejection.sh` 通过 |
| 本地已执行（不依赖 Docker 集成测试） | `dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-build --filter "FullyQualifiedName~StorageRealDiskBudgetTests|FullyQualifiedName~NoFalseSuccessTests|FullyQualifiedName~CStoreProtocolIntegrationTests|FullyQualifiedName~DicomProtocolAcceptanceTests|FullyQualifiedName~DicomCompatibilityAndBidirectionalTests"` → `Passed: 21, Failed: 0, Skipped: 0, Total: 21`（738 ms）：真实磁盘预算 2 个、无虚假成功 3 个、C-STORE 协议 5 个、DICOM 协议验收 6 个、兼容性与双向 5 个，均在本机 DCMTK 3.6.6 下通过 |
| 待具备环境执行 | 5 个依赖 PostgreSQL/Testcontainers/DCMTK 的 M2 新增多进程用例（`StorageApiIntegrationTests` 3 个、`StorageProtocolIntegrationTests` 2 个）、其余 `PostgresContainerFixture` 集成测试类（`CEchoIntegrationTests`、`EndToEndCStoreLoopTests`、`NodeApiIntegrationTests`、`SpoolStartupRecoveryTests`、`GatewayMigrationTests`、`StorageProtectionPersistenceTests`、`TransferJobTransitionPersistenceTests`）与 `m2-capacity-rejection.sh` 实跑，证据归档到 `artifacts/verification/`；当前会话 `docker info` 报 `permission denied while trying to connect to the docker API at unix:///var/run/docker.sock`，本机无 `postgres`/`pg_ctl`/`initdb` 且无 5432 监听 |
