# M2-T1 Spool 布局、原子写入与启动扫描验证记录

**日期：** 2026-12-22  
**任务：** M2-T1 Spool 目录布局与原子写入；临时文件、隔离区、启动扫描与孤儿文件恢复；路径安全  
**验证环境：** Linux、.NET SDK 10.0.405、PostgreSQL 16（Testcontainers `postgres:16-alpine`）、DCMTK 3.6.6

---

## 1. 实现摘要

- `SpoolLayout`：`spool/{incoming,objects,quarantine,temp,restore}` 目录布局；对象路径按 ObjectId 前 4 位十六进制分片；`ResolvePath` 拒绝根路径、`.`、`..` 与越界路径。
- `SpoolStorage`：写入流程为临时文件（`FileOptions.WriteThrough`）→ `Flush(flushToDisk: true)` → SHA-256 → `File.Move(overwrite: true)` 原子重命名 → 目录 fsync（`SpoolFileSystem.SyncDirectory`）；失败时清理临时文件。
- `SpoolVolumeLock`：启动时以 `FileShare.None` 独占打开 `<spool>/.volume.lock`，写入 PID 与时间戳并落盘；冲突抛出 `SpoolVolumeLockException`。
- `SpoolStartupScanner`：启动扫描 `temp/`、`incoming/` 残留文件并隔离（`STARTUP_TEMP_RESIDUE`、`STARTUP_INCOMING_RESIDUE`）；对照 `storage_object` 索引隔离孤儿对象文件（`ORPHAN_OBJECT_FILE`）；报告缺失对象文件与非法索引路径；跳过符号链接；不静默删除任何文件。
- `SpoolObjectIndex`：从 `storage_object` 读取未删除对象的本地路径。
- `SpoolStartupHostedService`：WorkerHost 启动时先获取卷锁，再执行启动扫描并记录扫描报告；卷锁冲突时启动失败。

## 2. 单元测试

**新增测试类：** `tests/UnitTests/Storage/SpoolStartupScannerTests.cs`、`SpoolVolumeLockTests.cs`、`SpoolFileSystemTests.cs`、`tests/UnitTests/Persistence/SpoolObjectIndexTests.cs`

| 覆盖点 | 测试示例 |
|---|---|
| 扫描分类与隔离原因 | `ScanAsync_QuarantinesTempAndIncomingResidue`、`ScanAsync_QuarantinesOrphanObjectFiles_AndKeepsIndexedFiles` |
| 缺失对象与非法索引路径 | `ScanAsync_ReportsMissingIndexedFiles_AndInvalidIndexedPaths` |
| 无索引时全部对象视为孤儿 | `ScanAsync_WithoutObjectIndex_QuarantinesAllObjectFiles` |
| 符号链接跳过 | `ScanAsync_SkipsSymbolicLinks` |
| 卷锁独占与释放 | `Acquire_ThrowsConflict_WhenAlreadyLocked`、`Dispose_ReleasesLock_SoAnotherInstanceCanAcquire` |
| 目录 fsync 容错 | `SyncDirectory_DoesNotThrow_ForExistingDirectory`、`SyncDirectory_DoesNotThrow_ForMissingDirectory` |
| 对象索引过滤已删除对象 | `GetKnownObjectPathsAsync_ReturnsNonDeletedPaths` |

**执行命令：**

```bash
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj --configuration Release --nologo
```

**结果：** 772/772 通过；覆盖率门槛通过（Overall 行 97.2% / 分支 93.4%，Storage 行 93.1% / 分支 93.5%，Persistence 行 96.6% / 分支 94.9%）。

## 3. 集成测试

**测试类：** `tests/IntegrationTests/EndToEnd/SpoolStartupRecoveryTests.cs`

| 测试方法 | 场景 | 断言 |
|---|---|---|
| `WorkerHost_StartupScan_QuarantinesResidueAndOrphans_AndReportsMissingObjects` | 预置 temp/incoming 残留、孤儿对象文件、已索引对象与缺失对象后启动 WorkerHost | 残留与孤儿文件被隔离且原因正确；已索引对象保留；日志报告 `TempResidue=1`、`IncomingResidue=1`、`OrphanObjects=1`、`MissingObjects=1` |
| `WorkerHost_SecondInstanceOnSameSpool_FailsStartup_AndFirstKeepsServing` | 同一 Spool 启动第二个 WorkerHost 实例 | 第二实例启动失败并提示卷已锁定；第一实例继续响应 C-ECHO |

**执行命令：**

```bash
sg docker -c 'dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj --configuration Release --nologo --filter "FullyQualifiedName~SpoolStartupRecoveryTests"'
```

**结果：** 2/2 通过。

## 4. 结论

M2-T1 验收点满足：写入采用 temp → fsync → 原子 rename；进程中断残留与孤儿文件在启动时可恢复/隔离并生成扫描报告；路径穿越被拒绝；卷级排他锁阻止多实例同时占用同一 Spool。
