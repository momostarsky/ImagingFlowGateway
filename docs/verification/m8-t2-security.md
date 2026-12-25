# M8-T2 最终安全审查、脱敏证据与发布包验证记录

- **日期：** 2026-12-25
- **版本：** 1.0.0（Git SHA `96e35344f582`，镜像与原生包均注入该版本标记）
- **范围：** 认证/授权矩阵复核、日志脱敏、TLS、诊断包、License 边界、依赖漏洞与许可证、DEID/EXP 证据归档、合规边界终稿、发布镜像与自包含原生包可复现性。

## 1. 安全审查矩阵（复核结论）

| 领域 | 复核要点 | 证据/结论 |
|---|---|---|
| 认证 | Cookie 会话登录、`X-Api-Key`（`api_token` 存储哈希与前缀）、认证失败统一 401 | 现有 M4 认证测试与 `AuthIntegrationHelper` 回归通过；API Key 仅在创建响应返回一次明文，列表/审计不返回明文 |
| 授权 | 角色 `admin`/`operator`/`readonly`/`auditor`/`research_exporter`；映射与重标识仅 `Research:MappingAccessRoles` 白名单；越权 403 并写 `auth.authorization.denied` | 角色策略与 M6 科研导出 RBAC 测试；配置导出/备份/恢复/诊断包/告警仅 Admin 或 Reader 策略对应角色 |
| 日志脱敏 | 日志与错误响应不含 PHI、密码、连接串凭据、私钥、License 载荷；诊断/运维日志有脱敏与轮转约束 | 日志字段规范见 [logging-and-error-codes.md](../logging-and-error-codes.md)、[diagnostics.md](../diagnostics.md)；本记录所列 `m8-*.json` 证据文件敏感键扫描 0 命中 |
| TLS/HTTPS | 管理 API HTTPS 启动严格校验证书、密码仅经环境变量注入、HTTP→HTTPS 重定向可选、HSTS 默认开启；DICOM TLS/mTLS 与证书轮换由 `Security:Tls` 控制 | [security.md](../security.md)、[m4b-t1-tls.md](m4b-t1-tls.md)、[m4b-t2-https.md](m4b-t2-https.md)；无“跳过校验”开关 |
| 诊断包 | 生成前扫描并阻断未脱敏内容；输出不含密钥/私钥/映射明文；巡检报告可审计 | [diagnostics.md](../diagnostics.md)、[m4b-t4-diagnostics.md](m4b-t4-diagnostics.md) |
| License 边界 | Ed25519 验签、宽限期、到期降级仅关闭商业功能；核心接收/存储/容量保护/C-ECHO/C-STORE/清理判定不因 License 失效被阻断；FAIL-CLOSED 校验器独立 | [licensing.md](../licensing.md)、[m4b-t3-license.md](m4b-t3-license.md)；License 失效不门控临床核心能力 |
| 备份恢复边界 | `manifest.json` 固定格式与排除项；恢复前置校验迁移版本、目标非空与 `--force`；不静默删除 `extraFiles` | [operations.md](../operations.md)、[deployment.md](../deployment.md)；T3 演练已验证 |
| 依赖安全 | NuGet 漏洞（含传递依赖）0 命中、弃用包 1 项已登记豁免（`xunit 2.9.3`，仅测试依赖，期限 2027-06-30） | `bash scripts/ci/check-vulnerabilities.sh` 通过：`projects=29 vulnerabilityFindings=0 deprecatedPackages=1 waived=1 violations=0`，报告在 `artifacts/security/` |
| 许可证合规 | 102 个 NuGet 包许可证清单与 `docs/dependency-licenses.md` 一致，无禁用/未知许可证 | `bash scripts/ci/generate-licenses.sh --check` 通过；`generate-sbom.sh` 比对 `licenseListMatches=true` |

## 2. 合规边界终稿与措辞扫描

- [compliance-boundary.md](../compliance-boundary.md) 冻结为 `V1.0 终稿`（M8-T2，唯一来源），新增第 11 节说明 Profile v1、两个规则表哈希、措辞约束、变更控制与证据文件清单。
- `bash scripts/test/m8-compliance.sh` 扫描 `README.md` 与 `docs/**/*.md`（排除声明文件本身，因其列出禁止示例）：绝对宣称命中 0；合规边界终稿标记、脱敏证据、敏感键扫描全部通过。
- 输出证据：`artifacts/verification/m8-t2-compliance-summary.json`（含全部 `m8-*.json` 的 SHA-256 摘要与敏感键检查）、`artifacts/verification/m8-deidentification-evidence.json`。
- 叙述约束：产品与材料不得使用认证式或绝对保证式表述宣称合规；只陈述已实现的技术控制、验证方法、适用范围与使用方责任。

## 3. 脱敏与科研导出证据归档

- 归档文件：`artifacts/verification/m8-deidentification-evidence.json`。
- Profile：`default-strict-safe-harbor` v1，模式 `StrictSafeHarbor`，基础规则集 `ps315-annex-e.v1`，Safe Harbor 18 补充表 `hipaa-safe-harbor-18.v1`，重标识默认禁用，Profile 版本只追加不改写。
- 规则表快照哈希（规范化 JSON，113 条规则/表）：
  - `ps315-annex-e.v1`：`70b2f4be57f3257c87753ba832fb804a0cc1febff432831eb0539112aac9cc0a`
  - `hipaa-safe-harbor-18.v1`：`eeaef448ab5028a712bdb8234bb62d1f89591df0b2aba508f44bbbe095cf57f4`
- 独立校验器：`DeidentificationValidator` 不依赖/不修改导出处理器，回读磁盘输出执行 6 类检查（声明、残留、Canary、UID、烧录风险阻断、完整性），License 失效时保持 Fail-Closed；报告见 [m6-t6-validator.md](m6-t6-validator.md) 与 [m6-t9-report.md](m6-t9-report.md)。
- DEID-001~011（11 项）与 EXP-001~006（6 项）需求逐条映射到真实测试文件与方法；脚本校验每个引用文件存在且方法名在文件中出现，无缺失引用。
- 数据分类：全部为合成测试数据与合成验证元数据，不含真实患者数据或凭据。

## 4. 发布包与可复现性

### 4.1 Docker 镜像

- 构建命令：`DOTNET_SDK_IMAGE=mcr.m.daocloud.io/dotnet/sdk:10.0 DOTNET_ASPNET_IMAGE=mcr.m.daocloud.io/dotnet/aspnet:10.0 bash scripts/ops/build-release-images.sh --version 1.0.0`。
- 产物：`imagingflow-gateway-api:1.0.0`、`imagingflow-gateway-worker:1.0.0`；非 root 用户（`1654`，镜像 `APP_UID`）；入口 `dotnet ImagingFlow.Gateway.ApiHost.dll` / `dotnet ImagingFlow.Gateway.WorkerHost.dll`；注入 OCI 版本/修订标签与 `IMAGINGFLOW_VERSION=1.0.0`、`IMAGINGFLOW_GIT_SHA=96e35344f582`；`/app` 健康检查配置存在。
- 发布构建参数加入 `Deterministic=true`、`ContinuousIntegrationBuild=true`、`DeterministicSourcePaths=true`、`DebugType=None`、`DebugSymbols=false`，去除调试符号与时间/路径噪声。

### 4.2 自包含原生包与 SBOM

- 构建命令：`bash scripts/ops/package-native-release.sh --version 1.0.0`。
- 产物：`artifacts/release/imagingflow-gateway-1.0.0-linux-x64.tar.gz`（105,711,888 字节，自包含 `api/ImagingFlow.Gateway.ApiHost` 与 `worker/ImagingFlow.Gateway.WorkerHost` apphost、systemd 单元、`install.sh`、运维脚本、文档、`manifest.json`、SBOM）与 `.sha256`。
- SHA-256：`eb0f55ac0ba951adfac5a9bc9ed6ef1dad7c94596cd6726cc7c017d01b5c7d05`；`manifest.json` 记录每个条目大小与 SHA-256（格式 `imagingflow.release-package.v1`，`selfContained=true`）。
- SBOM：`artifacts/release/sbom-1.0.0.json`（CycloneDX 1.5，102 组件，SHA-256 `86d0880cf8faf7b33073a3ac09b748e1894b2431976c889111270660a385766f`），与许可证清单 102 包逐一核对一致。
- 构建证据：`artifacts/verification/m8-t2-images.json`、`artifacts/verification/m8-t2-native-package.json`、`artifacts/verification/m8-sbom-check.json`。

### 4.3 可复现性比对

- 命令：`bash scripts/test/m8-t2-release.sh --version 1.0.0`，结果见 `artifacts/verification/m8-t2-reproducibility.json`（`passed=true`）。
- 镜像：同源同 tag 无缓存二次构建；每个镜像 9 层中 7 层摘要一致（基础层完全一致）；镜像配置指纹（User/Entrypoint/Cmd/WorkingDir/`IMAGINGFLOW_*`/OCI 标签/Healthcheck）完全一致；`/app` 文件数 API 56 个、Worker 36 个。API 仅 `ImagingFlow.Gateway.ApiHost.staticwebassets.endpoints.json` 中压缩资源的 `Last-Modified` 时间元数据存在差异，归一化该时间字段后内容哈希完全一致；Worker 全部文件原始哈希一致。层 tar 摘要差异来自构建时间戳与该生成元数据，属于可解释差异。
- 原生包：独立临时目录二次打包并比对 tar.gz SHA-256 完全一致（确定性 tar：排序、固定 mtime `2020-01-01`、`gzip -n -9`）。
- 结论：发布产物可复现；差异已定位为时间元数据，不涉及二进制与静态资源内容。

## 5. 遗留风险与结论

- 遗留风险与补偿措施见 [security-risks.md](../security-risks.md) 第 4 节；无未处置高危/严重漏洞，无新增未登记风险项。
- 结论：M8-T2 安全审查、合规边界终稿、脱敏证据归档、SBOM 与发布包可复现性验证通过；本记录仅覆盖本地合成环境验证，不替代客户现场安全评估与组织合规评估。
