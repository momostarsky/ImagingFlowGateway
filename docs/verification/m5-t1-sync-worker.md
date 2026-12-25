# M5-T1：归档配置、同步窗口与 WorkerHost 调度

- 日期：2026-12-25
- 目标版本：V1.1（M5）
- 状态：已完成
- 证据：`artifacts/verification/m5-t1-sync-worker.json`

## 1. 任务目标

落地默认关闭的 `Storage:Archive` 配置与校验、本地时区同步窗口（含跨日）、WorkerHost 后台调度、优雅关停与窗口结束中断。

## 2. 实现交付

- `src/ImagingFlow.Gateway.Modules/Core/Configuration/StorageArchiveOptions.cs`
- `src/ImagingFlow.Gateway.Modules/Core/Configuration/StorageOptions.cs`
- `src/ImagingFlow.Gateway.Modules/Core/Configuration/StorageOptionsValidator.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Sync/SyncWindow.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Sync/StorageSyncWorker.cs`
- `src/ImagingFlow.Gateway.WorkerHost/Program.cs`
- `src/ImagingFlow.Gateway.WorkerHost/appsettings.json`
- `src/ImagingFlow.Gateway.ApiHost/appsettings.json`
- `.env.example`

## 3. 测试与验证

- 测试文件：`tests/UnitTests/Lifecycle/M5StorageSyncWorkerTests.cs`
- 测试文件：`tests/UnitTests/Lifecycle/M5StorageLifecycleTests.cs`

- 单测覆盖配置校验、窗口内/外/跨日/无效配置/策略窗口覆盖、Disabled/Shutdown 取消、`ExecuteAsync` 异常隔离与重试延迟负值钳制。
- 集成 `WindowEnd_InterruptsCurrentObjectAfterChunkAndNextWindowResumes` 在真实 PostgreSQL 与真实目录适配器上验证窗口内启动、分块后窗口关闭中断（`Cancelled`/`ARCHIVE_WINDOW_ENDED`，`resume_offset=4`）及下一窗口续传完成。
- 配置样例写入 WorkerHost/ApiHost `appsettings.json` 与 `.env.example`，默认 `Enabled=false`。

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

- ApiHost 与 WorkerHost 均增加 `Storage:Archive` 配置段：WorkerHost 执行同步，ApiHost 为恢复读取远端根路径与路由模式。
- 完整配置说明见 `docs/remote-storage.md` 与 `docs/storage-lifecycle.md`。

## 6. 证据文件

- `scripts/test/m5-lifecycle.sh`（支持 `--compile-only`/`--help`）
- `docs/remote-storage.md`、`docs/storage-lifecycle.md`、`docs/operations.md`、`docs/api-changelog.md`、`docs/logging-and-error-codes.md`
- `artifacts/verification/m5-t1-sync-worker.json`
- `artifacts/verification/m5-lifecycle-results.json`、`m5-lifecycle-unit.trx`、`m5-lifecycle-integration.trx`、`m5-unit-final.trx`、`m5-integration.trx`、`m5-unit-coverage-summary.json`、`m5-coverage-gate.log`
