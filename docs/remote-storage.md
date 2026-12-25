# 远端存储配置与运维指南（M5-T3）

本文档说明 ImagingFlow Gateway 归档远端存储适配器的契约、挂载要求、配置示例、权限与容量要求以及故障排查。存储生命周期与清理/恢复流程见 [storage-lifecycle.md](./storage-lifecycle.md)。

## 1. 适配器与安全边界

- 当前实现：`MountedFileSystemRemoteAdapter`（已挂载的 SMB/NFS 共享目录），不引入额外第三方依赖。
- 远端根路径由 `Storage:Archive:RemoteRootPath` 配置；启用归档同步时必须为**绝对路径**，且 WorkerHost 进程必须可读写。
- 归档对象相对路径统一由服务端生成：
  `<yyyy>/<MM>/<shard>/<object-id>.dcm`（按对象创建 UTC 时间分年/月，`shard` 为对象 GUID 前 2 位）。
- 所有读写/删除前经 `RemotePathBuilder.TryResolveUnderRoot` 校验：拒绝空路径、绝对路径、`.`/`..` 段、空段、NUL 字符以及解析后逃逸到根目录之外的路径。
- 凭据只来自操作系统挂载（SMB/NFS 凭据、Kubernetes Secret、systemd credential 等），不会写入 `appsettings.json`、数据库、日志或 API 响应。
- 适配器操作受 `Storage:Archive:OperationTimeoutSeconds` 超时约束，超时映射为 `REMOTE_TIMEOUT`。

## 2. 配置

`Storage:Archive` 配置段（ApiHost 与 WorkerHost 均可配置；WorkerHost 执行同步，ApiHost 执行恢复与查询）：

| 配置键 | 默认值 | 校验规则 | 说明 |
|---|---|---|---|
| `Enabled` | `false` | 布尔 | 是否启用归档同步；默认关闭 |
| `RemoteRootPath` | 空字符串 | 启用时必须为非空绝对路径 | 已挂载远端根目录 |
| `WindowStart` | `03:00` | `HH:mm`/`H:mm`，与 `WindowEnd` 不相等 | 同步窗口开始（Gateway 本地时区，左闭） |
| `WindowEnd` | `06:00` | `HH:mm`/`H:mm`，与 `WindowStart` 不相等 | 同步窗口结束（本地时区，右开） |
| `ChunkSizeBytes` | `8388608` | > 0 | 分块写入大小（8 MiB） |
| `OperationTimeoutSeconds` | `30` | > 0 | 单次远端操作超时（秒） |
| `MaxAttemptsPerObject` | `3` | ≥ 1 | 单对象最大尝试次数 |
| `RetryBaseDelaySeconds` | `30` | ≥ 0 | 指数退避基准延迟（秒） |
| `RetryMaxDelaySeconds` | `3600` | ≥ 0 且 ≥ 基准延迟 | 退避上限（秒） |
| `PollIntervalSeconds` | `5` | > 0 | `StorageSyncWorker` 轮询间隔（秒） |
| `MinObjectAgeDays` | `0` | ≥ 0 | 候选对象最小年龄（天） |
| `MaxObjectsPerBatch` | `1000` | > 0 | 单任务最大对象数 |
| `MaxBytesPerBatch` | `10737418240` | > 0 | 单任务最大字节数（10 GiB） |
| `RestoreJobRoutingMode` | `CurrentRules` | `None`/`CurrentRules`/`OriginalDestinations` | 恢复后重建传输任务的路由模式 |

### 2.1 WorkerHost `appsettings.json` 示例

```json
{
  "Storage": {
    "CleanupEnabled": false,
    "AllowCleanupWithoutArchive": false,
    "Archive": {
      "Enabled": true,
      "RemoteRootPath": "/mnt/imagingflow-archive",
      "WindowStart": "03:00",
      "WindowEnd": "06:00",
      "ChunkSizeBytes": 8388608,
      "OperationTimeoutSeconds": 30,
      "MaxAttemptsPerObject": 3,
      "RetryBaseDelaySeconds": 30,
      "RetryMaxDelaySeconds": 3600,
      "PollIntervalSeconds": 5,
      "MinObjectAgeDays": 0,
      "MaxObjectsPerBatch": 1000,
      "MaxBytesPerBatch": 10737418240,
      "RestoreJobRoutingMode": "CurrentRules"
    }
  }
}
```

环境变量覆盖示例：

```bash
Storage__Archive__Enabled=true
Storage__Archive__RemoteRootPath=/mnt/imagingflow-archive
Storage__Archive__WindowStart=03:00
Storage__Archive__WindowEnd=06:00
Storage__Archive__RestoreJobRoutingMode=CurrentRules
```

> 使用仓库 `docker-compose.yml` 时需在 worker/api 服务的 `environment` 中显式映射，并将远端共享目录以同一路径挂载到容器内（`/mnt/imagingflow-archive`）；Compose 默认未挂载归档卷。

## 3. SMB/NFS 挂载要求

- 推荐由宿主机或 Kubernetes CSI 完成 SMB/NFS 挂载，再将挂载点映射进容器；Gateway 不直接处理 CIFS/NFS 协议。
- 挂载目录必须支持 `O_CREAT`、随机偏移写（`Seek` + 覆盖写）、`Flush` 与原子 `File.Move` 语义；禁止只读挂载或压缩/加密层导致偏移写语义改变。
- ApiHost 与 WorkerHost 必须看到**相同的远端根路径与内容**（恢复与同步可能由不同宿主执行）。
- 失败自动重挂载（如 `systemd.automount` 或挂载健康检查）由运维层配置；远端不可达时同步/恢复会失败并记录告警，不会删除本地唯一副本。

## 4. 权限与容量要求

- 运行用户（默认容器内非 root 用户或 systemd 服务用户）需对远端根目录具备读、写、创建目录、删除文件权限。
- 根目录必须存在；不存在返回 `REMOTE_STORAGE_UNREACHABLE`，只读或无权限返回 `REMOTE_PERMISSION_DENIED`。
- `ProbeAsync` 会在根目录创建并删除 `.imagingflow-probe-<guid>` 探针文件，随后检查挂载卷总容量/可用空间；当 `requiredBytes > freeBytes` 时返回 `REMOTE_CAPACITY_INSUFFICIENT`。
- 同步启动前及恢复前均会执行探测；探测失败不会启动传输或改写对象状态。
- 空间规划应同时考虑远端保留周期与批量峰值（`MaxBytesPerBatch`）。

## 5. 错误码

| 错误码 | 触发 | 运维处理 |
|---|---|---|
| `REMOTE_PATH_INVALID` | 根路径未配置/非绝对路径，或相对路径含穿越/空段/绝对路径 | 检查 `RemoteRootPath` 与任务记录中的远端路径 |
| `REMOTE_STORAGE_UNREACHABLE` | 根目录不存在、挂载丢失 | 检查挂载状态与容器卷映射 |
| `REMOTE_PERMISSION_DENIED` | 探针/读写/删除无权限 | 修正 UID/GID、目录权限或挂载选项 |
| `REMOTE_CAPACITY_INSUFFICIENT` | 可用空间小于所需字节 | 扩容或清理远端历史副本 |
| `REMOTE_TIMEOUT` | 操作超过 `OperationTimeoutSeconds` | 检查共享存储延迟/网络；避免过长分块或调大超时 |
| `REMOTE_IO_ERROR` | 其他 IO 异常或偏移超过远端文件大小 | 检查共享存储健康、文件损坏或并发写入 |
| `REMOTE_FILE_NOT_FOUND` | 远端文件不存在 | 核对任务状态；需要时重新同步或恢复 |

`RemoteStorageErrorClassifier` 会把适配器异常统一映射为上述错误码，并写入归档尝试记录与告警；不会向日志写入挂载凭据。

## 6. 故障排查

```bash
# 1. 确认挂载可见且可写
mount | grep imagingflow-archive
findmnt /mnt/imagingflow-archive
sudo -u <gateway-user> sh -c 'touch /mnt/imagingflow-archive/.probe && rm /mnt/imagingflow-archive/.probe'

# 2. 查看当前归档任务与失败尝试
curl -s -H "X-Api-Key: <reader-key>" \
  "http://127.0.0.1:5080/api/v1/archive/jobs?page=1&pageSize=20&sort=startedAt:desc"

# 3. 查看最近告警
curl -s -H "X-Api-Key: <reader-key>" \
  "http://127.0.0.1:5080/api/v1/alerts?page=1&pageSize=20&sort=triggeredAt:desc"
```

- 任务窗口外不启动新任务；`ARCHIVE_OUTSIDE_WINDOW` 属于预期行为，可通过存储策略或配置调整窗口。
- 远端校验失败或传输中断时，本地文件会保留，`archive_copy` 记录失败，等待后续窗口/重试；不会进入可清理集合。
- 若出现大量 `REMOTE_TIMEOUT`/`REMOTE_IO_ERROR`，优先排查共享存储抖动与单文件大小，再评估调整 `OperationTimeoutSeconds`、`ChunkSizeBytes`。
