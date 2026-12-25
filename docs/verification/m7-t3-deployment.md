# M7-T3：部署体验验证与候选部署包记录

- **日期：** 2026-12-25
- **任务：** M7-T3 干净主机部署体验验证（Docker Compose / systemd / 备份恢复与回滚说明 / 候选部署包）
- **验证脚本：** `scripts/test/m7-deployment.sh`、`scripts/ops/package-release.sh`
- **验证环境：** Linux（Ubuntu 24.04.5 LTS）、Docker 29.10.2、.NET SDK 10.0.16、PostgreSQL 16（容器 `postgres:16-alpine`）
- **文档更新：** [deployment.md](../deployment.md) §11、[operations.md](../operations.md) §11、[troubleshooting.md](../troubleshooting.md) §6

---

## 1. 执行命令

```bash
DOTNET_SDK_IMAGE=mcr.m.daocloud.io/dotnet/sdk:10.0 \
DOTNET_ASPNET_IMAGE=mcr.m.daocloud.io/dotnet/aspnet:10.0 \
bash scripts/test/m7-deployment.sh
```

> 镜像地址说明：当前验证环境直连 `mcr.microsoft.com` 出现连接重置/长时间拉取阻塞（与 [m1-t6-protocol-report.md](m1-t6-protocol-report.md) 记录的既有环境限制一致），因此通过 `DOTNET_SDK_IMAGE`/`DOTNET_ASPNET_IMAGE` 指向本机已缓存的 `mcr.m.daocloud.io/dotnet/*:10.0` 同名同版本镜像完成构建；这是环境镜像源适配，不改变部署流程与产物内容。该处理已写入 [deployment.md](../deployment.md) §11.3 与 [troubleshooting.md](../troubleshooting.md) §6.1。

---

## 2. 验证结果

### 2.1 构建与静态检查

- Release 解决方案构建：**0 警告 / 0 错误**（含新增 `tools/ImagingFlow.Gateway.InteropPeer`）。
- 所有 `scripts/ops/*.sh`、`scripts/dev/*.sh`、`scripts/test/m7-deployment.sh`：`bash -n` 通过。
- systemd 单元静态检查（`deployment/systemd/imagingflow-api.service`、`imagingflow-worker.service`）：
  - API/Worker 均包含 `ProtectSystem=strict`、`NoNewPrivileges=true`、`PrivateTmp=true`、`Restart=on-failure`、`TimeoutStopSec=30`、`EnvironmentFile=/etc/imagingflow/imagingflow.env`；
  - API `ReadWritePaths=/var/lib/imagingflow /var/backups/imagingflow`；Worker `ReadWritePaths=/var/lib/imagingflow`（**不包含**备份目录写权限）；
  - 检查结果全部通过。
- `systemd-analyze verify`（本机存在该命令）：未发现单元语法错误；输出包含两条与验证环境相关的告警：
  - `Command /usr/bin/dotnet is not executable: No such file or directory`——本机 dotnet 位于用户目录，未安装到 `/usr/bin/dotnet`（目标主机按 [deployment.md](../deployment.md) §1 要求安装 Runtime 或调整 unit 路径）；
  - 宿主无关 unit（`netplan-ovs-cleanup.service` 权限、`snapd.service` 未知键）告警，与本项目 unit 无关。
  - 上述输出已原样记录在 `artifacts/verification/m7-t3-deployment-results.json` 的 `systemd.systemdAnalyzeOutput`，未据此伪造“无告警”。

### 2.2 Docker Compose 干净卷部署演练（通过）

- 使用独立 Compose 项目名 `ifgw-m7-deploy`，先 `docker compose down -v --remove-orphans` 清理同名项目旧容器/卷，再全新构建并启动，确保不是复用历史数据卷。
- 容器/服务：
  - `postgres`：`postgres:16-alpine`，`healthy`；
  - `migrate`：一次性迁移容器，`docker inspect` 退出码 **0**；
  - `api`：`healthy`，`/health/live` 返回 `{"status":"ok","service":"ImagingFlow Gateway API"}`；`/health/ready` 返回 `{"status":"ready","service":"ImagingFlow Gateway API","checks":{"database":"healthy","spool":"healthy","dicom_listener":"healthy"}}`；
  - `worker`：`healthy`，DICOM 监听与投递进程启动正常。
- 卷挂载核对：API 挂载 `/var/lib/imagingflow` 与 `/var/backups/imagingflow`；Worker 仅挂载 `/var/lib/imagingflow`，与文档及 systemd 权限边界一致。
- 结束后 `docker compose down -v --remove-orphans` 清理演练项目容器与卷。
- 日志：`artifacts/verification/m7-t3-docker-deploy.log`（`Docker development environment verification passed.`）。

### 2.3 候选部署包

- 生成命令：`bash scripts/ops/package-release.sh --version 0.9.0-m7-candidate`
- 包路径：`artifacts/deployment/imagingflow-gateway-0.9.0-m7-candidate-linux-x64.tar.gz`
- 大小：`17,244,424` 字节（约 16.4 MiB）
- SHA-256：`56cfe0d1ce019ba7ad0b8d636c38327df5456b1c88873ddab014cc80934ac597`
- 校验：`sha256sum -c` 通过；包内存在 `api/ImagingFlow.Gateway.ApiHost.dll`、`worker/ImagingFlow.Gateway.WorkerHost.dll`、`manifest.json`、`deployment/systemd/imagingflow-api.service`、`scripts/ops/upgrade.sh` 等必需条目；`manifest.json` 记录全部条目 SHA-256。
- 证据：`artifacts/verification/m7-t3-candidate-package.json`。
- **包边界：** 候选包面向 Linux systemd/原生主机（框架依赖，目标主机需 .NET 10 ASP.NET Runtime 与 PostgreSQL 客户端工具）；Docker Compose 从源码仓库构建镜像，离线 Docker 主机需 `docker save`/`load` 镜像；包不包含 `.env`、证书、License、密钥或任何真实客户数据。

### 2.4 备份/恢复与升级文档走查

- 复核 [deployment.md](../deployment.md) §4–§8、[operations.md](../operations.md) §8：备份排除项（`data_protection_key_ring`、`deident_mapping_data`、`research_mapping_key`）、恢复核对项（`missingFiles`、`extraFiles`、`checksumMismatches`）、升级前备份与回滚步骤与脚本/测试一致。
- 新增候选包解包、`manifest.json` 校验、systemd 升级/回滚与离线镜像说明（`deployment.md` §11）。
- 文档中不包含真实部署密码/密钥；`.env.example` 为本地开发占位值，生产必须替换。
- 现场目标主机上的实际干净部署、备份恢复演练与 Windows/Docker Desktop 路径仍需按 [known-issues.md](../known-issues.md) `M7-REQ-003`/`M7-OBS-003` 在客户环境执行并记录；本轮不伪造现场结果。

---

## 3. 发现与修复/改进项

| ID | 发现 | 处理 |
|---|---|---|
| T3-F1 | 原部署文档缺少候选包生成、校验（`manifest.json`/SHA-256）与从包部署/回滚的明确步骤 | 新增 `scripts/ops/package-release.sh` 与 [deployment.md](../deployment.md) §11 |
| T3-F2 | 原 `m7-deployment.sh` 验证逻辑存在脚本比较缺陷（数值状态以字符串比较导致结果误报 false、`tar` 校验管道触发 `pipefail` 信号） | 已修正并通过完整重跑；Compose 检查结果以实际 `docker inspect`/HTTP 检查为准 |
| T3-F3 | 环境直连 `mcr.microsoft.com` 拉取失败，易被误判为部署失败 | 记录镜像源覆盖方式到部署文档与排障文档；验证脚本支持 `DOTNET_SDK_IMAGE`/`DOTNET_ASPNET_IMAGE` 环境变量 |
| T3-F4 | 原排障文档缺少容器拉取、吞吐异常、候选包校验与 systemd dotnet 路径条目 | 新增 [troubleshooting.md](../troubleshooting.md) §6 与 [operations.md](../operations.md) §11 |

---

## 4. 证据文件

| 文件 | 内容 |
|---|---|
| `artifacts/verification/m7-t3-deployment-results.json` | systemd 检查、Docker 干净卷部署检查、候选包结果与总通过标记 |
| `artifacts/verification/m7-t3-docker-deploy.log` | `verify-docker.sh` 构建/启动/健康检查日志 |
| `artifacts/verification/m7-t3-candidate-package.json` | 候选包路径、大小、SHA-256、内容清单 |
| `artifacts/verification/m7-t3-package.log` | 发布与打包日志 |
| `artifacts/deployment/imagingflow-gateway-0.9.0-m7-candidate-linux-x64.tar.gz` 及 `.sha256` | 候选部署包与校验和（`artifacts/` 为本地生成产物，不提交版本库） |

---

## 5. 结论

- Docker Compose 在干净卷与独立项目名下完成部署，迁移退出码 0、API/Worker/PostgreSQL 健康、健康检查通过、卷权限/挂载符合文档，验证通过。
- systemd 单元关键加固与权限边界静态检查通过；`systemd-analyze` 环境告警已如实记录。
- 候选部署包已生成并完成条目与 SHA-256 校验，包边界和离线/Windows 限制已记录。
- 部署/运维/排障文档完成 M7 修订；现场目标主机部署与备份恢复演练留待现场按 `M7-REQ-003` 执行。
