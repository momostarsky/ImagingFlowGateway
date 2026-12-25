# M5-T3：远端存储挂载适配器与错误分类

- 日期：2026-12-25
- 目标版本：V1.1（M5）
- 状态：已完成
- 证据：`artifacts/verification/m5-t3-remote-storage.json`

## 1. 任务目标

实现基于已挂载文件系统的远端适配器（分块写入/读取/删除/探测）、路径穿越防护、超时与统一错误码映射，不引入第三方远端 SDK 或云凭据。

## 2. 实现交付

- `src/ImagingFlow.Gateway.Modules/Core/Contracts/RemoteStorageContracts.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Sync/MountedFileSystemRemoteAdapter.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Sync/RemotePathBuilder.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/Sync/RemoteStorageErrorClassifier.cs`
- `src/ImagingFlow.Gateway.Modules/Lifecycle/ImagingFlow.Gateway.Lifecycle.csproj`

## 3. 测试与验证

- 测试文件：`tests/UnitTests/Lifecycle/M5StorageLifecycleTests.cs`
- 测试文件：`tests/IntegrationTests/Api/M5RemoteStorageAdapterIntegrationTests.cs`

- 单测覆盖探针失败/容量不足/权限分类、空/相对/越界/绝对路径拒绝、负偏移与偏移校验、超时令牌、缺失文件与读写 IO 错误分类。
- 新增真实目录集成测试 `MountedAdapter_RealDirectory_ProbesWritesReadsDeletesAndRejectsInvalidPaths`：验证真实目录探测与容量/可用空间、偏移覆盖写（`abXY`/读取尾部 `bXY`）、删除、`../` 与绝对路径拒绝、缺失根目录 `REMOTE_STORAGE_UNREACHABLE`、Linux 只读根目录 `REMOTE_PERMISSION_DENIED` 与超大请求 `REMOTE_CAPACITY_INSUFFICIENT`。
- 篡改写入集成测试通过包装适配器真实写入后破坏首个字节，触发校验失败。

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

- 运行用户非 root 时真实只读目录断言生效；root 环境会跳过只读目录断言但保留其余校验。
- `Microsoft.Extensions.Hosting` 为已有传递依赖，安全扫描仍为 28 项目/102 包、0 漏洞。

## 6. 证据文件

- `scripts/test/m5-lifecycle.sh`（支持 `--compile-only`/`--help`）
- `docs/remote-storage.md`、`docs/storage-lifecycle.md`、`docs/operations.md`、`docs/api-changelog.md`、`docs/logging-and-error-codes.md`
- `artifacts/verification/m5-t3-remote-storage.json`
- `artifacts/verification/m5-lifecycle-results.json`、`m5-lifecycle-unit.trx`、`m5-lifecycle-integration.trx`、`m5-unit-final.trx`、`m5-integration.trx`、`m5-unit-coverage-summary.json`、`m5-coverage-gate.log`
