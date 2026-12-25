# M5-T7：API、管理界面、文档、脚本与全量验证

- 日期：2026-12-25
- 目标版本：V1.1（M5）
- 状态：已完成
- 证据：`artifacts/verification/m5-t7-lifecycle-report.json`

## 1. 任务目标

提供归档/清理/恢复 API 与 `/Archive` 管理界面、RBAC、三语文案、OpenAPI 与文档，通过完整构建/格式/单元/集成/覆盖率/安全验证并沉淀证据。

## 2. 实现交付

- `src/ImagingFlow.Gateway.Modules/Api/ArchiveApiModels.cs`
- `src/ImagingFlow.Gateway.Modules/Api/ArchiveApiMapper.cs`
- `src/ImagingFlow.Gateway.Modules/Api/CleanupApiModels.cs`
- `src/ImagingFlow.Gateway.Modules/Api/CleanupApiMapper.cs`
- `src/ImagingFlow.Gateway.ApiHost/Program.cs`
- `src/ImagingFlow.Gateway.ApiHost/Pages/Archive/Index.cshtml`
- `src/ImagingFlow.Gateway.ApiHost/Pages/Archive/Index.cshtml.cs`
- `src/ImagingFlow.Gateway.ApiHost/Resources/SharedResources.resx`
- `src/ImagingFlow.Gateway.ApiHost/Resources/SharedResources.zh-CN.resx`
- `src/ImagingFlow.Gateway.ApiHost/Resources/SharedResources.en.resx`
- `src/ImagingFlow.Gateway.ApiHost/Resources/SharedResources.es.resx`
- `docs/remote-storage.md`
- `docs/storage-lifecycle.md`
- `docs/operations.md`
- `docs/api-changelog.md`
- `docs/logging-and-error-codes.md`
- `docs/dependency-licenses.md`
- `README.md`
- `scripts/test/m5-lifecycle.sh`

## 3. 测试与验证

- 测试文件：`tests/IntegrationTests/Api/ApiContractIntegrationTests.cs`
- 测试文件：`tests/IntegrationTests/Ui/AdminUiIntegrationTests.cs`
- 测试文件：`tests/UnitTests/Lifecycle/M5StorageLifecycleTests.cs`
- 测试文件：`scripts/test/m5-lifecycle.sh`

- API 契约/OpenAPI 测试覆盖新增 6 条归档/恢复/清理记录路径、归档查询分页/状态/排序校验、未认证 401、只读 403 与操作员 404/400/503 错误映射。
- 管理界面集成测试将 `/Archive` 纳入全页面巡检，验证 `readonly` 可读但无恢复/重试表单、POST 返回 403；`operator` 可见恢复表单且非法 UID 返回 400；admin 可访问。
- 修复了 Razor Pages 中查询属性因默认路由键 `page` 污染导致 `/Archive` 返回 400 的问题：改为 `OnGetAsync` 的 `[FromQuery]` 参数显式绑定。
- Release 构建 0 warning/0 error，`dotnet format --verify-no-changes --no-restore` 通过；全量单测 1990/1990，全量集成 99/99；M5 定向脚本 73 单测 + 4 集成通过；安全/许可证门禁通过（0 漏洞、102 包许可证一致）。
- 覆盖率：Lifecycle 93.3%/93.5%、Persistence 92.2%/90.3%、Api 80.2%/93.0%、Core（见摘要）、总体 92.3%/89.0%，较 M4B 基线与本轮初值提升；`ImagingFlow.Gateway.Storage` 为历史未达标 88.8%/77.2%，本次无恶化。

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

- 计划文件路径写为 `Pages/Storage/Archive/*`，实际实现将归档、副本查询、清理任务/记录与恢复合并于 `Pages/Archive/Index`，页面路由 `/Archive`，更集中地呈现生命周期闭环；功能、权限与 i18n 均按计划验收。
- 覆盖率门禁脚本对历史不达标的 Storage 包仍报 FAIL（日志 `m5-coverage-gate.log`），不隐藏历史缺口；本轮目标模块 Lifecycle 已达标。

## 6. 证据文件

- `scripts/test/m5-lifecycle.sh`（支持 `--compile-only`/`--help`）
- `docs/remote-storage.md`、`docs/storage-lifecycle.md`、`docs/operations.md`、`docs/api-changelog.md`、`docs/logging-and-error-codes.md`
- `artifacts/verification/m5-t7-lifecycle-report.json`
- `artifacts/verification/m5-lifecycle-results.json`、`m5-lifecycle-unit.trx`、`m5-lifecycle-integration.trx`、`m5-unit-final.trx`、`m5-integration.trx`、`m5-unit-coverage-summary.json`、`m5-coverage-gate.log`
