# M5-T6：归档恢复与传输任务重建

- 日期：2026-12-25
- 目标版本：V1.1（M5）
- 状态：已完成
- 证据：`artifacts/verification/m5-t6-restore.json`

## 1. 任务目标

按 Study/Series 选择 Verified 副本，下载至临时目录校验后原子移动回 Spool，事务提交恢复状态并按 `None/CurrentRules/OriginalDestinations` 重建传输任务；支持幂等与逐对象失败隔离。

## 2. 实现交付

- `src/ImagingFlow.Gateway.Modules/Lifecycle/Restore/ArchiveRestoreService.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Restore/RestorePlanner.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Restore/RestorePathResolver.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Restore/RestoreIntegrityVerifier.cs`
- `src/ImagingFlow.Gateway.Modules/Persistence/RestoreCandidateSource.cs`
- `src/ImagingFlow.Gateway.Modules/Persistence/RestoreCommitStore.cs`
- `src/ImagingFlow.Gateway.Modules/Core/Contracts/RestoreContracts.cs`

## 3. 测试与验证

- 测试文件：`tests/UnitTests/Lifecycle/M5StorageLifecycleTests.cs`
- 测试文件：`tests/UnitTests/Persistence/M5PersistenceStoreTests.cs`

- 单测覆盖请求校验、远端探测、无候选、对象元数据缺失/不一致、路径穿越、下载异常、移动失败、提交失败、失败清理临时区、取消，以及恢复完整性校验失败模式。
- `RestoreCommitStore` 测试覆盖 `None`、`CurrentRules`、`OriginalDestinations` 路由、缺失状态与显式错误、幂等已恢复对象、活动任务不重复创建以及审计/告警写入。
- 集成基础链路验证按 Study/Series 恢复后状态为 `Persisted`/`Restored`、生成目标传输任务并记录 `ARCHIVE_RESTORED`；篡改集成测试验证校验失败时 `success=false`、逐项 `ARCHIVE_RESTORE_CHECKSUM_MISMATCH`、本地文件未被覆盖且状态保持 `Archived`，并写 `ARCHIVE_RESTORE_FAILED` 审计与 `archive_restore_failed` 告警。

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

- 下载临时区位于 `spool/restore/<restoreJobId>/`，失败/取消时清理临时文件。
- 恢复后任务重建依赖当前路由规则或历史目标；`None` 模式只恢复对象。

## 6. 证据文件

- `scripts/test/m5-lifecycle.sh`（支持 `--compile-only`/`--help`）
- `docs/remote-storage.md`、`docs/storage-lifecycle.md`、`docs/operations.md`、`docs/api-changelog.md`、`docs/logging-and-error-codes.md`
- `artifacts/verification/m5-t6-restore.json`
- `artifacts/verification/m5-lifecycle-results.json`、`m5-lifecycle-unit.trx`、`m5-lifecycle-integration.trx`、`m5-unit-final.trx`、`m5-integration.trx`、`m5-unit-coverage-summary.json`、`m5-coverage-gate.log`
