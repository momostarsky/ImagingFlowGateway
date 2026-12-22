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
| `build_and_static_checks` | Build and static checks | `dotnet restore`、`dotnet build --configuration Release --warnaserror`、`dotnet format --verify-no-changes` |
| `unit_tests` | Unit tests and coverage gate | 运行 `tests/UnitTests` 并收集 XPlat Code Coverage；执行覆盖率门禁；上传测试与覆盖率产物 |
| `integration_tests` | Integration tests (PostgreSQL Testcontainers) | 安装 DCMTK 并记录版本；运行 `tests/IntegrationTests`（Testcontainers PostgreSQL 16）；上传测试产物 |
| `auxiliary_tests` | Auxiliary test projects | 运行 `tests/E2ETests`、`tests/ReliabilityTests`、`tests/ResearchTests`、`tests/SecurityTests`（当前为空项目，后续里程碑填充） |
| `ci_success` | CI success | 汇总以上任务结果；任一任务失败则失败，作为分支保护的单一必需检查 |

## 2. 质量门禁

每个 PR 必须满足：

1. `dotnet build ImagingFlowGateway.sln --configuration Release --warnaserror` 零警告通过（`Directory.Build.props` 已启用 `TreatWarningsAsErrors`、`EnforceCodeStyleInBuild`、`AnalysisLevel=latest-recommended`）。
2. `dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore` 通过（`.editorconfig` 的格式、命名、文件头与编码规则）。
3. 单元测试全部通过，且覆盖率门禁通过。
4. 集成测试全部通过（Testcontainers PostgreSQL 16）；集成测试包含管理 API 契约（分页/排序/统一错误体）、认证/RBAC 矩阵与 `/openapi/v1.json` 文档生成校验。
5. 其余测试项目（E2E/Reliability/Research/Security）可执行且通过。
6. 不提交 `.env`、密钥、证书、真实患者数据或真实环境配置。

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

## 5. 分支保护配置（GitHub 仓库设置）

在 GitHub 仓库 `Settings → Branches` 为 `main` 添加分支保护规则：

- 要求通过 Pull Request 合并（Require a pull request before merging）。
- 要求至少 1 个审批（Require approvals: 1）；新提交使旧审批失效（Dismiss stale pull request approvals when new commits are pushed）。
- 要求状态检查通过（Require status checks to pass before merging）：
  - 必需检查：`CI success`（`ci_success` 汇总任务）。
  - 建议同时勾选：`Build and static checks`、`Unit tests and coverage gate`、`Integration tests (PostgreSQL Testcontainers)`、`Auxiliary test projects`。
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
- 本地 Docker 开发环境验证：`./scripts/dev/verify-docker.sh`
- 本地 Host 启动验证：`./scripts/dev/verify-hosts.sh`

CI 使用 `ubuntu-latest` 与 .NET SDK `10.0.x`；DCMTK 在集成测试 Job 中通过 `apt-get install dcmtk` 安装并输出版本，供后续 M0-T6 互操作测试使用。
