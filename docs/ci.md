# 持续集成（CI）与分支保护说明

本文档描述 ImagingFlow Gateway 的 GitHub Actions 工作流、质量门禁、覆盖率门槛与分支保护配置。对应技术方案第 8.2 节（公共仓库规则）与第 13 节（工作流与代码质量门槛），以及工作台账 M0-T5。

## 1. 工作流概览

工作流文件：`.github/workflows/ci.yml`

触发条件：

- `push` 到 `main`
- 指向 `main` 的 `pull_request`
- 手动 `workflow_dispatch`

权限与并发：

- 工作流仅申请 `contents: read` 权限，不写入仓库内容。
- 同一分支/PR 的新提交会取消旧的运行（`concurrency.cancel-in-progress: true`）。

任务（Job）：

| Job ID | 名称 | 内容 |
|---|---|---|
| `build_and_static_checks` | Build and static checks | `dotnet restore`、`dotnet build --configuration Release --warnaserror`、`dotnet format --verify-no-changes`、`bash scripts/ci/check-contracts.sh --no-evidence`（静态契约快照比对）、`bash scripts/test/m8-compliance.sh`（合规措辞与脱敏证据自检） |
| `unit_tests` | Unit tests and coverage gate | 运行 `tests/UnitTests` 并收集 XPlat Code Coverage；执行覆盖率门禁；上传测试与覆盖率产物 |
| `integration_tests` | Integration tests (PostgreSQL Testcontainers) | 安装 DCMTK 并记录版本；运行 `tests/IntegrationTests`（Testcontainers PostgreSQL 16，含 `ApiContractSnapshotIntegrationTests` OpenAPI 快照比对）；上传测试产物 |
| `auxiliary_tests` | Auxiliary test projects | 运行 `tests/E2ETests`、`tests/ReliabilityTests`、`tests/ResearchTests`、`tests/SecurityTests`（当前为空项目，后续里程碑填充） |
| `security_baseline` | Security baseline and dependency scans | 运行 `scripts/ci/check-vulnerabilities.sh`（NuGet 漏洞含传递依赖、弃用包与风险处置策略）、`scripts/ci/generate-licenses.sh --check`（依赖许可证清单一致性/策略）与 `scripts/ci/generate-sbom.sh --version 1.0.0 --no-evidence`（CycloneDX SBOM 与包清单核对）；上传安全基线报告与 SBOM |
| `ci_success` | CI success | 汇总以上任务结果；任一任务失败则失败，作为分支保护的单一必需检查 |

## 2. 质量门禁

每个 PR 必须满足：

1. `dotnet build ImagingFlowGateway.sln --configuration Release --warnaserror` 零警告通过（`Directory.Build.props` 已启用 `TreatWarningsAsErrors`、`EnforceCodeStyleInBuild`、`AnalysisLevel=latest-recommended`）。
2. `dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore` 通过（`.editorconfig` 的格式、命名、文件头与编码规则）。
3. 单元测试全部通过，且覆盖率门禁通过。
4. 集成测试全部通过（Testcontainers PostgreSQL 16）；集成测试包含管理 API 契约（分页/排序/统一错误体）、认证/RBAC 矩阵与 `/openapi/v1.json` 文档生成校验。
5. 其余测试项目（E2E/Reliability/Research/Security）可执行且通过。
6. 安全基线 Job 通过：`dotnet list package --vulnerable --include-transitive`、`dotnet list package --deprecated` 与依赖许可证清单门禁通过；高危/严重漏洞或弃用包必须修复，或在 [security-risks.md](./security-risks.md) 登记未到期的处置记录（含处置说明、责任人与截止日期）。依赖许可证清单须与 `docs/dependency-licenses.md` 一致。
7. 不提交 `.env`、密钥、证书、真实患者数据或真实环境配置。
8. 契约快照门禁：`bash scripts/ci/check-contracts.sh --no-evidence` 比对 `contracts/endpoints.snapshot.txt`、`error-codes.snapshot.txt`、`audit-actions.snapshot.txt`、`config-keys.snapshot.txt`；集成测试 `ApiContractSnapshotIntegrationTests` 比对 `contracts/openapi-v1.snapshot.json` 与实时 `/openapi/v1.json`。未声明变更即失败，冻结与更新规则见 [api-contract-freeze.md](api-contract-freeze.md)。
9. 合规措辞与脱敏证据门禁：`bash scripts/test/m8-compliance.sh` 扫描 `README.md` 与 `docs/**/*.md` 绝对合规宣称（禁止/否定语境中的历史引用不计），并校验合规边界终稿与 `m8-*.json` 敏感键、DEID/EXP 测试引用；M8-T2 最终安全审查与证据见 [verification/m8-t2-security.md](verification/m8-t2-security.md)。

## 3. 覆盖率门槛

覆盖率由 `tools/ImagingFlow.Gateway.CoverageGate` 解析 Cobertura XML 并执行门禁，脚本入口为 `scripts/ci/check-coverage.sh`。

默认门槛（与工作台账 2.2 节一致）：

| 范围 | 行覆盖率 | 分支覆盖率 |
|---|---:|---:|
| 总体（排除生成代码后） | ≥ 80% | ≥ 80% |
| 核心/安全相关包（`Core`、`Infrastructure`、`Dicom`、`Storage`、`Research`、`Routing`、`Jobs`、`Security`、`Licensing`、`Lifecycle`、`Auth`、`Persistence`） | ≥ 90% | ≥ 90% |
| 其他业务模块包 | ≥ 80% | 不单独设门槛（计入总体） |

排除项（生成代码，不计入覆盖率）：

- `Persistence/Migrations/`（EF Core 迁移与模型快照）
- `Persistence/Entities/`（纯数据实体 POCO）
- `/obj/`（构建期源生成代码，如 `LoggerMessage` 生成器输出）
- `ImagingFlow.Gateway.ApiHost/`（Razor Pages 视图、PageModel 与 Minimal API 宿主；由集成/UI 测试覆盖，不纳入单元测试覆盖率门禁）

说明：

- 覆盖率是底线而非替代；禁止用无断言或空洞测试刷覆盖率。
- 核心安全模块（容量保护、脱敏、Fail-Closed 校验、路由、任务状态迁移、远端校验判定）必须覆盖失败/拒绝/中断路径。
- 新增核心包时，在 `CoverageGateOptions.DefaultCorePackages` 与本文档中同步登记。
- 门禁失败时，CI 输出未达标包与阈值，并阻断 `ci_success`。

本地复现：

```bash
./scripts/dev/build.sh
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj \
  --configuration Release --no-restore \
  --collect:"XPlat Code Coverage" \
  --results-directory artifacts/coverage
./scripts/ci/check-coverage.sh
```

可选参数：`--min-line`、`--min-branch`、`--core-min-line`、`--core-min-branch`、`--exclude`、`--core-package`、`--summary`。例如：

```bash
./scripts/ci/check-coverage.sh --min-line 85 --summary artifacts/coverage/coverage-summary.json
```

## 4. 测试与覆盖率产物

CI 上传以下产物（`actions/upload-artifact@v4`）：

- `unit-test-results`：`artifacts/coverage/`（TRX 测试结果、Cobertura XML、`coverage-summary.json`）
- `integration-test-results`：`artifacts/test-results/`（TRX 测试结果）
- `security-baseline-results`：`artifacts/security/`（漏洞/弃用扫描 JSON 报告与 `security-baseline-summary.md`）与 `artifacts/release/sbom-1.0.0.json`（CycloneDX 1.5 SBOM）

## 4.1 安全基线与依赖扫描

- 漏洞（含传递依赖）：`dotnet list package --vulnerable --include-transitive --format json`；`high`/`critical` 或未知级别命中即失败，`low`/`moderate` 仅告警写入报告。
- 弃用包：`dotnet list package --deprecated --format json`（顶层依赖）；命中即失败，除非已登记有效处置。当前 `xunit 2.9.3` 已登记（见 [security-risks.md](./security-risks.md)），到期自动阻断。
- 处置记录由 `scripts/ci/check-vulnerabilities.sh` 从 `docs/security-risks.md` 的 `security-risks:dispositions` 表格解析；缺少处置表、格式非法或处置过期均按失败处理。
- 依赖许可证清单：`scripts/ci/generate-licenses.sh` 基于 NuGet 依赖图与本地包元数据生成 [dependency-licenses.md](./dependency-licenses.md)；CI 使用 `--check` 校验清单一致。缺失、未知或未允许的许可证（强 Copyleft、未映射旧式 `licenseUrl` 等）失败；新增需评审的许可证须更新脚本映射/白名单。
- 人工发布前安全检查项见 [security-checklist.md](./security-checklist.md)；已接受风险与补偿措施见 [security-risks.md](./security-risks.md)。

本地复现：

```bash
bash scripts/ci/check-vulnerabilities.sh
bash scripts/ci/generate-licenses.sh --check
bash scripts/ci/generate-sbom.sh --version 1.0.0 --no-evidence
```

## 5. 分支保护配置（GitHub 仓库设置）

在 GitHub 仓库 `Settings → Branches` 为 `main` 添加分支保护规则：

- 要求通过 Pull Request 合并（Require a pull request before merging）。
- 要求至少 1 个审批（Require approvals: 1）；新提交使旧审批失效（Dismiss stale pull request approvals when new commits are pushed）。
- 要求状态检查通过（Require status checks to pass before merging）：
  - 必需检查：`CI success`（`ci_success` 汇总任务）。
  - 建议同时勾选：`Build and static checks`、`Unit tests and coverage gate`、`Integration tests (PostgreSQL Testcontainers)`、`Auxiliary test projects`、`Security baseline and dependency scans`。
- 要求分支与 `main` 保持最新（Require branches to be up to date before merging）。
- 要求解决所有评审对话（Require conversation resolution before merging）。
- 禁止直接推送到 `main`（Do not allow bypassing the above settings；管理员同样受约束）。
- 可选：要求线性历史（Require linear history）与签名提交（Require signed commits）。

分支策略（技术方案 13.1）：

- `main`：始终保持可构建、可测试。
- `feature/<name>`、`fix/<name>`：短生命周期分支。
- `release/vX.Y.Z`：发布准备。
- 每个里程碑使用 Git tag 标记，例如 `v0.1.0-connectivity-mvp`。

## 6. 仓库安全设置

在 GitHub 仓库 `Settings → Code security and analysis` 启用：

- Secret Scanning 与 Push protection（阻止提交密钥/令牌）。
- Dependabot alerts 与 Dependabot security updates。
- Dependabot version updates：由 `.github/dependabot.yml` 配置，覆盖 NuGet、GitHub Actions 与 Docker 镜像，每周检查。
- 可选：Code scanning（CodeQL）用于补充静态分析。

## 7. 本地与 CI 一致性

- 本地构建：`./scripts/dev/build.sh`
- 本地测试：`./scripts/dev/test.sh`（集成测试需要 Docker；无 Docker 权限时使用 `sg docker -c './scripts/dev/test.sh'`）
- 本地格式检查：`dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore`
- 本地覆盖率门禁：`./scripts/ci/check-coverage.sh`
- 本地安全基线与许可证门禁：`bash scripts/ci/check-vulnerabilities.sh && bash scripts/ci/generate-licenses.sh --check && bash scripts/ci/generate-sbom.sh --version 1.0.0 --no-evidence`
- 本地契约与合规门禁：`bash scripts/ci/check-contracts.sh --no-evidence`、`bash scripts/test/m8-compliance.sh`
- 本地发布演练（无 root/systemd 受限主机，需要 Docker + DCMTK）：`bash scripts/test/m8-release-rehearsal.sh`，步骤与结果见 [verification/m8-t3-release-rehearsal.md](verification/m8-t3-release-rehearsal.md)
- 本地 Docker 开发环境验证：`./scripts/dev/verify-docker.sh`
- 本地 Host 启动验证：`./scripts/dev/verify-hosts.sh`

CI 使用 `ubuntu-latest` 与 .NET SDK `10.0.x`；DCMTK 在集成测试 Job 中通过 `apt-get install dcmtk` 安装并输出版本，供后续 M0-T6 互操作测试使用。
