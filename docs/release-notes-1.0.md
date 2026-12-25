# ImagingFlow Gateway 1.0.0 发布说明

- **发布版本：** 1.0.0（语义化版本）
- **发布日期：** 2026-12-25（本地发布候选验证完成）
- **版本标记：** 语义化版本 `1.0.0`（发布流程约定 tag `v1.0.0`）；候选 `v1.0.0-rc.N`；镜像标签 `imagingflow-gateway-api:1.0.0`、`imagingflow-gateway-worker:1.0.0`（构建注入 `Version`、`SourceRevisionId` 与 OCI 标签）。
- **升级向导：** [migration-guide.md](migration-guide.md)
- **契约基线：** [api-contract-freeze.md](api-contract-freeze.md) 与 `contracts/` 快照
- **合规边界（唯一来源）：** [compliance-boundary.md](compliance-boundary.md)（V1.0 终稿）
- **已知问题与延期项：** [known-issues.md](known-issues.md)
- **发布准入门禁：** [m8-t3-release-rehearsal.md](verification/m8-t3-release-rehearsal.md)、[m8-t2-security.md](verification/m8-t2-security.md)

---

## 1. 版本概述

V1.0 提供 DICOM 边缘网关核心能力：可靠接收与容量保护、持久化队列与路由转发、管理运维与可观测性、安全增强（TLS/mTLS、License 边界、脱敏诊断包、安全基线）、存储生命周期与远程归档（M5 基线）、匿名化与科研数据筛选导出。本版本由 M0–M8 全部里程碑收敛，M8 仅完成缺陷修复复核、契约冻结、最终安全审查、发布包构建与干净环境演练，未引入新功能。

> 合规声明：本产品为技术方案与验证记录支持的 DICOM 网关软件，不作出任何认证式或绝对保证的合规宣称；使用方仍需自行完成组织政策、风险评估与现场验证。详见 [compliance-boundary.md](compliance-boundary.md)。

---

## 2. 主要能力

| 能力 | 说明 | 入口文档 |
|---|---|---|
| C-ECHO/C-STORE 与传输语法兼容 | 传输语法矩阵、宽容解析（仅限允许列表语法）、拒绝状态码 | [compatibility-matrix.md](compatibility-matrix.md) |
| 可靠接收与容量保护 | 百分比/绝对阈值、滞回、卷无关预留、Spool 原子写入、隔离区 | [deployment.md](deployment.md) |
| 持久化任务队列与路由转发 | 规则优先级、多目标、退避上限、UNKNOWN/Dead Letter、重启恢复 | [routing-operations.md](routing-operations.md) |
| 管理 API 与 Web 管理台 | `/api/v1`、Razor Pages + HTMX + Alpine.js、zh-CN/en/es i18n、统一错误响应 | [api-contract-freeze.md](api-contract-freeze.md)、[api-changelog.md](api-changelog.md) |
| 可观测性与告警 | `/health/live`、`/health/ready`、指标、告警事件与审计 | [operations.md](operations.md)、[logging-and-error-codes.md](logging-and-error-codes.md) |
| 安全增强 | TLS/mTLS、证书轮换、Ed25519 License 验签、脱敏诊断包、备份加密边界 | [security.md](security.md)、[licensing.md](licensing.md) |
| 存储生命周期与远程归档 | 保留策略、清理保护、远端归档与恢复 | [storage-lifecycle.md](storage-lifecycle.md)、[remote-storage.md](remote-storage.md)、[storage-capacity-planning.md](storage-capacity-planning.md) |
| 匿名化与科研导出 | 脱敏 Profile 版本、规则表快照哈希、Fail-Closed 校验器、导出清单与报告 | [anonymization-and-research-export.md](anonymization-and-research-export.md) |
| 备份恢复与升级运维 | 备份清单/恢复校验、systemd 单元、Docker Compose、自包含 Linux 发布包 | [deployment.md](deployment.md)、[operations.md](operations.md) |

---

## 3. 本版本修复与行为变更

| 类型 | 项 | 说明 | 回归证据 |
|---|---|---|---|
| 缺陷修复 | `M7-DEF-001`（P1） | 修复 Worker 在目标慢响应/故障场景下心跳更新与租约续期时序问题，避免任务被误判过期并重复投递；保持“不虚假成功”语义 | `tests/IntegrationTests/EndToEnd/M7StabilityIntegrationTests.cs`（持续/故障负载 191/191 通过） |
| 缺陷复核 | P0/P1 未解决缺陷清零 | M8-T1 复核 P0=0、P1=0；P2 现场/长时验证项按书面理由延期至 V1.1 现场/预生产跟踪 | [known-issues.md](known-issues.md)、[m8-t1-contract-freeze.md](verification/m8-t1-contract-freeze.md) |
| 契约冻结 | `/api/v1`、配置、错误码、审计动作、迁移与导出字段 | 新增 `contracts/` 快照基线与 CI 比对，未声明变更即失败 | [api-contract-freeze.md](api-contract-freeze.md)、[api-changelog.md](api-changelog.md) |
| 行为变更 | 无新增功能/无破坏性 API 变更 | M8 不改变既有管理 API 与 DICOM 运行时行为；打包/部署层变更：镜像发布参数启用确定性/CI 构建标志、systemd `ExecStart` 改为包内自包含 apphost、镜像注入版本标签与环境变量、新增 `install.sh` | [migration-guide.md](migration-guide.md)、[deployment.md](deployment.md) |

---

## 4. 交付物与可复现构建

| 交付物 | 产物 | 生成命令 |
|---|---|---|
| Docker 镜像（api/worker） | `imagingflow-gateway-api:1.0.0`、`imagingflow-gateway-worker:1.0.0`（非 root，多阶段） | `bash scripts/ops/build-release-images.sh` |
| Linux 原生自包含包 | `artifacts/release/imagingflow-gateway-1.0.0-linux-x64.tar.gz`（自包含发布目录 + systemd 单元 + `install.sh` + 升级脚本） | `bash scripts/ops/package-native-release.sh --version 1.0.0` |
| 发布包校验 | `imagingflow-gateway-1.0.0-linux-x64.tar.gz.sha256`（包体 SHA-256）与包内 `manifest.json`（逐条目大小/SHA-256） | 随打包生成 |
| SBOM | `artifacts/release/sbom-1.0.0.json`（CycloneDX 1.5，102 组件，与 `dotnet list package --include-transitive` 及许可证清单核对一致） | `bash scripts/ci/generate-sbom.sh --version 1.0.0` |
| 契约基线 | `contracts/*.snapshot.*` + `contracts/openapi-v1.snapshot.json` | `bash scripts/ci/check-contracts.sh --update` |
| 验证与证据 | `docs/verification/m8-*.md`、`artifacts/verification/m8-*.json` | 各 M8 脚本与门禁 |

- **可复现构建原则：** 固定 SDK/基础镜像标签（默认 `mcr.microsoft.com/dotnet/sdk:10.0` / `aspnet:10.0`，受网络限制时用 `DOTNET_SDK_IMAGE`/`DOTNET_ASPNET_IMAGE` 指向同主版本内部镜像）；镜像构建注入 `VERSION=1.0.0` 与 `GIT_SHA` 标签/环境变量；`dotnet publish` 启用 `Deterministic`、`ContinuousIntegrationBuild`、`DeterministicSourcePaths` 并禁用调试符号；原生包使用确定性 tar/gzip。
- **双次构建比对：** M8-T2 执行同源同 tag 无缓存二次镜像构建与独立目录二次原生包打包：原生包 tar.gz SHA-256 完全一致；镜像配置指纹与 `/app` 二进制/静态资源内容一致，差异仅限构建时间戳与压缩静态资源 `Last-Modified` 元数据（归一化后哈希一致，层摘要/时间戳差异已解释），见 [m8-t2-security.md](verification/m8-t2-security.md) §4 与 `artifacts/verification/m8-t2-reproducibility.json`。
- **契约快照说明：** `contracts/openapi-v1.snapshot.json` 中 `servers[].url` 固定规范化为 `http://127.0.0.1:5080`（实际运行监听地址不影响契约比对，避免动态空闲端口造成非确定性）。

---

## 5. 安全与合规状态（截至 M8-T2）

- **安全审查与扫描：** 最终审查覆盖认证/授权矩阵、日志脱敏、TLS、诊断包、License 边界、依赖漏洞与许可证；高危漏洞为 0 或附处置记录，见 [security-risks.md](security-risks.md) 与 [m8-t2-security.md](verification/m8-t2-security.md)。
- **脱敏证据归档：** DEID-001~011 与 EXP-001~006 自动化测试证据、独立校验器报告（含 Profile 版本与规则表快照哈希）归档为 `artifacts/verification/m8-deidentification-evidence.json`，说明见 [m8-t2-security.md](verification/m8-t2-security.md)。
- **合规措辞：** 全仓库扫描绝对合规宣称并阻断；禁用示例与边界定义统一见 [compliance-boundary.md](compliance-boundary.md)。

---

## 6. 验证摘要

M8 最终门禁（详见 [m8-t3-release-rehearsal.md](verification/m8-t3-release-rehearsal.md)）：

| 门禁 | 结果 |
|---|---|
| Release 构建 | 0 警告 / 0 错误（`dotnet build ImagingFlowGateway.sln --configuration Release --no-restore --warnaserror`） |
| 格式检查 | 通过（`dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore`） |
| 单元测试 | 2076/2076 通过（含契约快照脚本、文档断言与 M8 文档测试） |
| 集成测试 | 105/105 通过（含契约 OpenAPI 快照比对、发布演练相关用例） |
| 覆盖率 | 总体行 93.1% / 分支 89.4%；核心模块：Auth 98.7%/93.5%、Core 95.2%/90.7%、Dicom 96.5%/93.8%、Lifecycle 93.3%/93.5%、Persistence 93.0%/91.0%、Research 95.6%/90.6%、Routing 97.4%/95.4%、Security 98.1%/91.9%；`Storage` 88.8%/77.2% 为既有历史缺口（M6/M7 同值，未恶化），覆盖率门禁据此返回非零，已在 `docs/verification/m8-t3-release-rehearsal.md` 如实记录 |
| 安全基线 | 依赖漏洞 0 命中；弃用包 1 项（`xunit 2.9.3`，仅测试依赖，已登记豁免至 2027-06-30）；许可证扫描 0 违规且 102 包与清单一致 |
| 契约比对 | 通过（错误码 182 / 审计动作 45 / 端点 68 / 配置键 101 / OpenAPI 快照） |
| 发布演练 | 干净环境安装、升级、回滚、备份恢复与容量规划验证通过（本地合成环境） |

> 说明：以上为本地可复现环境结果，不含客户现场数据；现场实测与客户签认按 [known-issues.md](known-issues.md) 与 [v1.1-planning-baseline.md](v1.1-planning-baseline.md) 在试用现场归档，未在本文中伪造。

---

## 7. 已知限制与延期项

- 客户实际 PACS/设备现场实测、24h/72h 持续长稳、Windows 原生部署、压缩 Transfer Syntax 现场联调、真实断电演练按 `M7-OBS-001~005`（P2）在有条件时执行并归档；不影响本地合成环境 V1.0 发布候选，但上线前须按现场检查清单逐项确认。
- 远程归档完整功能按路线图归属 V1.1（本版本交付其基线实现与保留策略基础）。
- 拆机/高危变更请遵循 [migration-guide.md](migration-guide.md) 与 [deployment.md](deployment.md) 的备份先行原则。
- 完整限制与使用方责任见 [compliance-boundary.md](compliance-boundary.md) 与 [known-issues.md](known-issues.md)。
