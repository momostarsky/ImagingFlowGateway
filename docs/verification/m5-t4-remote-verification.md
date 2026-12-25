# M5-T4：远端完整性校验与完成提交

- 日期：2026-12-25
- 目标版本：V1.1（M5）
- 状态：已完成
- 证据：`artifacts/verification/m5-t4-remote-verification.json`

## 1. 任务目标

归档副本校验通过（大小与 SHA-256 一致）后才原子提交 `archive_copy=Verified` 与 `storage_object.ArchiveStatus=Archived`，失败保留本地唯一副本并记录尝试、审计与告警。

## 2. 实现交付

- `src/ImagingFlow.Gateway.Modules/Lifecycle/Sync/RemoteIntegrityVerifier.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Sync/ArchiveCompletionService.cs`
- `src/ImagingFlow.Gateway.Modules/Persistence/ArchiveJobStore.cs`
- `src/ImagingFlow.Gateway.Modules/Core/Contracts/ArchiveContracts.cs`

## 3. 测试与验证

- 测试文件：`tests/UnitTests/Lifecycle/M5StorageLifecycleTests.cs`
- 测试文件：`tests/UnitTests/Lifecycle/M5StorageSyncWorkerTests.cs`

- 单测覆盖远端读取异常、文件不存在、大小不一致、SHA-256 不一致（含空白/空期望值）、提交冲突、尝试记录与告警失败路径。
- 集成 `TamperedRemote_FailsArchiveVerificationAndRestoreWithoutLosingLocalCopy` 验证真实数据库下校验失败后：`storage_object.ArchiveStatus=Failed` 且无 `ArchiveVerifiedAt`、`archive_copy=Failed`、尝试错误 `ARCHIVE_CHECKSUM_MISMATCH`、本地文件仍存在、写入 `archive_sync_failed` 告警。
- 完整性校验通过的成功链路在基础端到端测试中验证为 `Verified`/`Archived`。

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

- 验证失败不删除本地 Spool 文件，不进入可清理集合；后续窗口从有效偏移重试。

## 6. 证据文件

- `scripts/test/m5-lifecycle.sh`（支持 `--compile-only`/`--help`）
- `docs/remote-storage.md`、`docs/storage-lifecycle.md`、`docs/operations.md`、`docs/api-changelog.md`、`docs/logging-and-error-codes.md`
- `artifacts/verification/m5-t4-remote-verification.json`
- `artifacts/verification/m5-lifecycle-results.json`、`m5-lifecycle-unit.trx`、`m5-lifecycle-integration.trx`、`m5-unit-final.trx`、`m5-integration.trx`、`m5-unit-coverage-summary.json`、`m5-coverage-gate.log`
