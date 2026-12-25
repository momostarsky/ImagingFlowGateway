# M5-T5：受保护清理：先记录后删除与 License 门控

- 日期：2026-12-25
- 目标版本：V1.1（M5）
- 状态：已完成
- 证据：`artifacts/verification/m5-t5-protected-cleanup.json`

## 1. 任务目标

实现 `cleanup_job`/`cleanup_record` 持久化、删除前 Verified 副本与大小/哈希、保留期、路径、卷锁、Admission Control、策略与 License 门控，删除失败留痕并告警。

## 2. 实现交付

- `src/ImagingFlow.Gateway.Modules/Lifecycle/Cleanup/ProtectedCleanupService.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Cleanup/CleanupWorker.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Cleanup/CleanupCandidateCalculator.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Cleanup/FileSystemCleanupFileDeleter.cs`
- `src/ImagingFlow.Gateway.Modules/Persistence/CleanupExecutionStore.cs`
- `src/ImagingFlow.Gateway.Modules/Persistence/CleanupJobStore.cs`
- `src/ImagingFlow.Gateway.Modules/Persistence/Entities/CleanupRecord.cs`
- `src/ImagingFlow.Gateway.Modules/Core/Contracts/CleanupExecutionContracts.cs`

## 3. 测试与验证

- 测试文件：`tests/UnitTests/Lifecycle/M5StorageLifecycleTests.cs`
- 测试文件：`tests/UnitTests/Persistence/M5PersistenceStoreTests.cs`

- 单测覆盖先持久化记录后删除、批量上限、取消、删除失败分类（权限/IO/缺失/通用）、路径非法拒绝、额外清理记录幂等与告警/审计。
- `ProtectedCleanup_RecordsEveryVerificationMismatchReason` 逐一验证 `COPY_NOT_VERIFIED`（状态/时间/字段缺失）、`ARCHIVE_NOT_VERIFIED`、`ARCHIVE_SIZE_MISMATCH`（副本/验证副本/存储大小）、`ARCHIVE_CHECKSUM_MISMATCH`（副本/存储校验和）等跳过原因。
- 单测覆盖高风险无归档清理门控：策略不允许返回保留、`AllowCleanupWithoutArchive=true` 时需 License `Valid`，否则 `LICENSE_RESTRICTED`；验证通过副本不受 License 限制。
- 集成基础链路验证同步 `Verified` 后受保护清理记录落库、本地删除与副本保留。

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

- 默认 `CleanupEnabled=false`、`AllowCleanupWithoutArchive=false`。
- 旧 `cleanup_job` 数据与查询保持兼容，新增 `cleanup_record` 采用新表。

## 6. 证据文件

- `scripts/test/m5-lifecycle.sh`（支持 `--compile-only`/`--help`）
- `docs/remote-storage.md`、`docs/storage-lifecycle.md`、`docs/operations.md`、`docs/api-changelog.md`、`docs/logging-and-error-codes.md`
- `artifacts/verification/m5-t5-protected-cleanup.json`
- `artifacts/verification/m5-lifecycle-results.json`、`m5-lifecycle-unit.trx`、`m5-lifecycle-integration.trx`、`m5-unit-final.trx`、`m5-integration.trx`、`m5-unit-coverage-summary.json`、`m5-coverage-gate.log`
