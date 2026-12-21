# 贡献指南（CONTRIBUTING）

本文档定义 ImagingFlow Gateway 的分支策略、提交规范、Pull Request 要求、代码风格、测试要求与模块边界规则。对应技术方案第 13 节与工作台账 M0-T7。

## 1. 分支策略

| 分支 | 用途 |
|---|---|
| `main` | 始终保持可构建、可测试；禁止直接推送 |
| `feature/<name>` | 新功能开发，短生命周期 |
| `fix/<name>` | 缺陷修复，短生命周期 |
| `release/vX.Y.Z` | 发布准备 |

- 每个里程碑使用 Git tag 标记，例如 `v0.1.0-connectivity-mvp`。
- 合并前必须与 `main` 保持最新并解决所有评审对话。

## 2. 提交规范

- 提交信息使用祈使句，说明“做了什么/为什么”，例如 `feat(dicom): add C-ECHO SCP handler`、`fix(storage): reject path traversal in spool layout`。
- 一个提交聚焦一个逻辑变更；不要混入无关格式化或重构。
- 禁止提交：`.env`、真实密钥/令牌/证书/私钥、真实患者数据或 PHI、客户配置、数据库文件、日志、备份、真实环境配置。
- 合成 DICOM 测试样本必须由 `SyntheticDicomFixtureGenerator` 生成，规则见 `tests/Fixtures/README.md`。

## 3. Pull Request 要求

每个 PR 必须满足：

1. 自动化测试通过（含相关协议与存储保护测试）。
2. `dotnet build ImagingFlowGateway.sln --configuration Release --warnaserror` 无警告；分析器与 `dotnet format --verify-no-changes` 通过。
3. 新功能有正常路径与失败路径测试；核心安全模块覆盖失败/拒绝/中断路径。
4. DICOM 行为变化更新支持矩阵文档；配置变化更新示例文档（`.env.example`、`appsettings.json`、README）。
5. 不包含患者数据、密钥、证书或真实环境配置。
6. 对持久化、路由、重试、权限、存储保护与清理逻辑的变化，在 PR 描述中说明失败场景与处理方式。
7. 覆盖率门禁通过（总体行/分支 ≥ 80%；核心包行/分支 ≥ 90%；其他业务模块行 ≥ 80%），详见 `docs/ci.md`。

## 4. 本地检查命令

```bash
./scripts/dev/build.sh
dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore
./scripts/dev/test.sh
# 无 Docker 组权限时：
sg docker -c './scripts/dev/test.sh'

# 覆盖率门禁
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj \
  --configuration Release --no-restore \
  --collect:"XPlat Code Coverage" \
  --results-directory artifacts/coverage
./scripts/ci/check-coverage.sh

# Host 启动与 Docker 开发环境验证
./scripts/dev/verify-hosts.sh
./scripts/dev/verify-docker.sh
```

## 5. 代码风格

- 遵循 `.editorconfig` 与 `Directory.Build.props`：文件范围命名空间、4 空格缩进、LF 换行、UTF-8 无 BOM、文件头版权声明。
- 启用 `Nullable`、`TreatWarningsAsErrors`、`EnforceCodeStyleInBuild`、`AnalysisLevel=latest-recommended`。
- 异步方法以 `Async` 结尾；接口以 `I` 开头；使用 `ArgumentNullException.ThrowIfNull` 校验参数。
- 日志使用 `[LoggerMessage]` 源生成（禁止在热路径直接拼接日志字符串）；日志字段与错误码遵循 `docs/logging-and-error-codes.md`。
- 禁止在日志中记录患者姓名、患者 ID、完整 DICOM Dataset、Pixel Data、认证令牌或私钥。

## 6. 模块边界规则

- 领域模块（`src/ImagingFlow.Gateway.Modules/<Module>`）只允许引用 `Core`；不得引用其他领域模块或宿主。
- 跨模块协作通过 `Core/Contracts` 中预定义的接口与 DTO 完成；实现由宿主（`ApiHost` / `WorkerHost`）在依赖注入中组合。
- `Infrastructure` 只引用 `Core`；`ApiHost` / `WorkerHost` 引用 `Core`、`Infrastructure` 与全部领域模块。
- 架构测试（`tests/UnitTests/Architecture`）强制校验以上规则；新增模块需同步更新模块目录与测试。
- 新增依赖必须通过 `Directory.Packages.props` 集中管理版本；fo-dicom 与 fo-dicom.Codecs 版本锁定在 `DicomPackageVersionLock` 中，升级需同步更新版本锁与测试。

## 7. 测试要求

- 所有生产代码必须有对应单元测试；禁止用无断言或空洞测试刷覆盖率。
- 单元测试不依赖 DCMTK 与数据库（使用 Fake、临时目录、fo-dicom 合成样本）。
- 集成测试使用 Testcontainers PostgreSQL 16 与 DCMTK（`storescu`、`storescp`、`echoscu`）。
- 失败路径必须验证“不虚假成功”：失败时返回明确错误码/状态码，不产生持久化记录或错误成功响应。
- 测试不得依赖真实患者数据。

## 8. 文档更新

- 行为、配置、错误码、日志字段或部署方式变化时，同步更新 `README.md`、`docs/` 下对应文档与 `.env.example`。
- 验证证据归档到 `docs/verification/` 与 `artifacts/verification/`，并在 `docs/ImagingFlowGatway工作台账与进度.md` 追加进度记录。
