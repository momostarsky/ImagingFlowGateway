# M5-T2：归档任务持久化、状态机、续传与重试

- 日期：2026-12-25
- 目标版本：V1.1（M5）
- 状态：已完成
- 证据：`artifacts/verification/m5-t2-archive-jobs.json`

## 1. 任务目标

新增 `archive_job`/`archive_copy`/`archive_attempt`（扩展现有实体与表）与 `remote_storage_volume`，实现任务创建、条件状态迁移、对象候选选择、分块续传、指数退避和尝试留痕。

## 2. 实现交付

- `src/ImagingFlow.Gateway.Modules/Core/Domain/DomainEnums.cs`
- `src/ImagingFlow.Gateway.Modules/Core/Domain/ArchiveJobTransitions.cs`
- `src/ImagingFlow.Gateway.Modules/Core/Contracts/ArchiveContracts.cs`
- `src/ImagingFlow.Gateway.Modules/Persistence/ArchiveJobStore.cs`
- `src/ImagingFlow.Gateway.Modules/Persistence/ArchiveCandidateSource.cs`
- `src/ImagingFlow.Gateway.Modules/Persistence/RemoteStorageVolumeStore.cs`
- `src/ImagingFlow.Gateway.Modules/Persistence/Migrations/20261225025451_AddStorageLifecycleSchema.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Sync/ArchiveJobService.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Sync/ArchiveCandidateSelector.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Sync/ArchiveRetryPolicy.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Sync/ChunkedTransfer.cs`

## 3. 测试与验证

- 测试文件：`tests/UnitTests/Persistence/M5PersistenceStoreTests.cs`
- 测试文件：`tests/UnitTests/Lifecycle/M5StorageSyncWorkerTests.cs`
- 测试文件：`tests/IntegrationTests/Persistence/GatewayMigrationTests.cs`

- `M5PersistenceStoreTests` 使用 SQLite 内存库覆盖任务创建、条件转换冲突、进度、续传偏移、尝试/失败记录、提交、查询/分页、候选与远端卷存储。
- `GatewayMigrationTests` 验证迁移总数 8、新增表与迁移历史，并保证迁移不含 `DropIndex/DropTable` 等破坏性操作。
- 单测覆盖同窗口冲突、续传偏移不匹配、已有副本跳过、重试退避与候选过滤；集成测试验证中断后第二次尝试从 `resume_offset=4` 续传并到达 `Verified`。

## 4. 门禁结果

| 门禁 | 结果 | 证据 |
|---|---|---|
| Release 构建 | 成功，0 warning / 0 error | `artifacts/verification/` 构建日志（脚本输出） |
| 格式检查 | `dotnet format --verify-no-changes --no-restore` 通过 | `/tmp/m5-format.log`（执行时输出） |
| M5 定向脚本 | 单测 73/73、集成 4/4 通过 | `artifacts/verification/m5-lifecycle-results.json` |
| 全量单元测试 | 1990/1990 通过 | `artifacts/verification/m5-unit-final.trx` |
| 全量集成测试 | 99/99 通过 | `artifacts/verification/m5-integration.trx` |
| 覆盖率 | Lifecycle 93.3%/93.5%、Persistence 92.2%/90.3%、Api 80.2%/93.0%、总体 92.3%/89.0% | `artifacts/verification/m5-unit-coverage-summary.json` |
| 安全/许可证 | 28 项目 0 漏洞、1 已豁免弃用、102 包许可证一致 | `artifacts/verification/m5-t7-lifecycle-report.json` |

覆盖率历史缺口说明：`ImagingFlow.Gateway.Storage` 为 M4B 遗留未达标模块（88.8% line / 77.2% branch），本轮未恶化；覆盖率脚本日志见 `artifacts/verification/m5-coverage-gate.log`。

## 5. 说明与偏差

- `archive_attempt`/`archive_copy` 在既有 M2 表上扩展列，`archive_job`、`remote_storage_volume` 为新增表；未删除任何既有列/索引。
- `GetResumeStateAsync` 仅当远端大小与有效偏移一致时续传。

## 6. 证据文件

- `scripts/test/m5-lifecycle.sh`（支持 `--compile-only`/`--help`）
- `docs/remote-storage.md`、`docs/storage-lifecycle.md`、`docs/operations.md`、`docs/api-changelog.md`、`docs/logging-and-error-codes.md`
- `artifacts/verification/m5-t2-archive-jobs.json`
- `artifacts/verification/m5-lifecycle-results.json`、`m5-lifecycle-unit.trx`、`m5-lifecycle-integration.trx`、`m5-unit-final.trx`、`m5-integration.trx`、`m5-unit-coverage-summary.json`、`m5-coverage-gate.log`
