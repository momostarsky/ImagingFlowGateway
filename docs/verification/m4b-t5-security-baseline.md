# M4B-T5 安全基线与依赖漏洞扫描验证记录

**任务：** M4B-T5 安全基线与依赖漏洞扫描
**日期：** 2026-12-23
**依据：** [M4B 里程碑开发任务计划.md](../M4B里程碑开发任务计划.md) §3.5/§4.5、[ci.md](../ci.md)、[security.md](../security.md)、[security-checklist.md](../security-checklist.md)、[security-risks.md](../security-risks.md)、[dependency-licenses.md](../dependency-licenses.md)
**结论：** 通过。CI 新增 `security_baseline` 必需 Job；漏洞/弃用/许可证门禁脚本可复现执行；当前 28 个项目、102 个唯一包（含传递依赖）无漏洞命中，唯一弃用包 `xunit 2.9.3` 已登记有效处置（截止 2027-06-30）；许可证清单与策略校验通过。

## 1. 实现清单

| 组件 | 说明 |
|---|---|
| `.github/workflows/ci.yml` | 新增 `security_baseline` Job：Restore → `check-vulnerabilities.sh` → `generate-licenses.sh --check`，`if: always()` 上传 `artifacts/security` 为 `security-baseline-results`；`ci_success` 增加 `needs.security_baseline` 与结果校验 |
| `scripts/ci/check-vulnerabilities.sh` | 执行 `dotnet list package --vulnerable --include-transitive --format json` 与 `--deprecated --format json`；解析 `docs/security-risks.md` 处置表；输出 `artifacts/security/security-baseline-report.json`、`vulnerability-report.json`、`deprecation-report.json`、`security-baseline-summary.md`；高危/严重/未知级别漏洞、未处置或过期弃用项、风险表格式非法均失败（Fail-Closed） |
| `scripts/ci/generate-licenses.sh` | 基于 `dotnet list package --include-transitive --format json` 与本地 NuGet `.nuspec` 元数据生成 [dependency-licenses.md](../dependency-licenses.md)，`--check` 校验清单一致；拒绝 GPL/AGPL/SSPL 等禁止标识符、未映射旧式 `licenseUrl`、`license type="file"` 未登记与缺失元数据 |
| `docs/security-checklist.md` | 发布前人工检查清单：认证与授权、最小权限与数据保护、端口暴露、日志审计与脱敏、TLS 与证书、备份恢复与密钥、容器非 root 与只读根文件系统、自动化门禁与发布步骤 |
| `docs/security-risks.md` | 策略说明、当前扫描状态、脚本解析的处置记录表（`security-risks:dispositions` 标记 + `xunit` 弃用处置）与已接受风险/补偿措施 |
| `docs/dependency-licenses.md` | 自动生成依赖许可证清单（102 个包：SPDX 表达式/受审 legacy `licenseUrl` 归一） |
| `docs/ci.md`、`docs/security.md` | 同步安全基线 Job、门禁规则、产物、本地复现命令与文档索引 |
| `tests/UnitTests/Ci/SecurityBaselineScriptTests.cs`、`CiConfigurationTests.cs`、`RepositoryDocumentationTests.cs` | 脚本解析/策略单测与 CI 配置、文档断言 |
| `tests/IntegrationTests/Security/SecurityBaselineIntegrationTests.cs` | 在真实解决方案上执行漏洞扫描和许可证清单校验 |

## 2. 自动化验证

### 2.1 构建与格式

- `dotnet build ImagingFlowGateway.sln -c Release --no-restore`：成功（0 warning / 0 error）。
- `dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore`：通过。

### 2.2 单元测试

- 命令：`dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release --no-build --collect:"XPlat Code Coverage"`
- 结果：**1917/1917 通过**（较 M4B-T4 基线 1893 新增 24），失败 0、跳过 0；TRX：`artifacts/coverage/m4b-t5-unit-tests.trx`。
- 覆盖场景：
  - 空扫描通过并写入三份 JSON 报告与摘要；解析输出使用相对项目标识。
  - `High`/`Critical`/未知严重级别及传递依赖高危漏洞在无处置时阻断（退出码 1、stderr 输出违规项与公告）；`Moderate` 仅告警不阻断。
  - 有效处置（包通配 + 公告 ID 匹配、未到期）豁免并写入 `waived`；到期处置自动失效并阻断；缺处置表/格式非法/畸形 JSON 输入按错误退出，不产生误导性通过。
  - 弃用包无处置阻断、登记有效处置（`deprecated | xunit | Legacy`）通过。
  - 许可证脚本：SPDX 表达式与已映射 legacy `licenseUrl` 归一、跨项目重复包去重、稳定排序、`--check` 一致通过/漂移与缺失输出失败；复合表达式 `MIT OR Apache-2.0` 与 `Apache-2.0 WITH LLVM-exception` 允许；`GPL-3.0-only`、`AGPL-3.0-or-later`、未映射 `licenseUrl`、`license type="file"` 拒绝且不写输出；缺失 NuGet 元数据给出可读错误。
  - CI 配置断言：`security_baseline` Job 存在、调用两个脚本、上传 `artifacts/security` 产物、`ci_success` 检查 `needs.security_baseline.result`；文档存在性与清单必需分类断言。

### 2.3 集成测试（真实仓库脚本执行）

- 命令：`dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-build --results-directory artifacts/verification --logger "trx;LogFileName=m4b-t5-integration.trx"`
- 结果：**95/95 通过**（较 M4B-T4 基线 93 新增 2）；TRX：`artifacts/verification/m4b-t5-integration.trx`。
- 新增用例：
  - `CheckVulnerabilitiesScript_OnRepository_ShouldPassAndProduceReports`：对当前 `ImagingFlowGateway.sln` 实际运行漏洞/弃用扫描，断言 `violations=0`、三份 JSON 与摘要生成、项目数 > 0、漏洞 0、弃用 `xunit` 已豁免。
  - `GenerateLicensesScript_OnRepository_ShouldMatchCommittedList`：`generate-licenses.sh --check` 对当前仓库通过（清单与依赖一致，102 包）。
- 完整集成套件在本环境首次运行出现 1 个既有 E2E 偶发失败（沙箱终止子进程），关闭沙箱后重跑 95/95 通过；新增用例不依赖 Docker/PostgreSQL。
- GitHub Actions 上的 `security_baseline` Job 使用等价命令在 `push`/`pull_request` 触发后实际运行并上传 `security-baseline-results`；本地通过脚本等价执行与集成测试验证，未在本地触发托管 Actions。

### 2.4 本地门禁实跑（生成证据）

```bash
bash scripts/ci/check-vulnerabilities.sh
# Security baseline: projects=28 vulnerabilityFindings=0 deprecatedPackages=1 waived=1 warnings=0 violations=0
# Reports written to artifacts/security

bash scripts/ci/generate-licenses.sh --check
# Dependency license list is up to date (102 packages).
```

`artifacts/security/security-baseline-summary.md` 摘要：

```text
- Evaluation date: 2026-12-23
- Projects scanned: 28
- Vulnerability findings: 0
- Deprecated packages: 1
- Waived findings: 1
- Warnings: 0
- Violations: 0
```

### 2.5 覆盖率

- 报告：`artifacts/coverage/5d9acffd-fe1a-46c6-acff-97e771c3380b/coverage.cobertura.xml`；汇总：`artifacts/coverage/coverage-summary.json`。
- 总体：行 10980/11935（92.0%）、分支 3840/4396（87.4%）；本任务未修改产品代码，覆盖率与 M4B-T4 一致。
- 历史缺口未扩大：`Lifecycle` 分支 81.3%、`Persistence` 行 85.1%/分支 83.2%、`Storage` 行 88.8%/分支 77.2%（门禁仍报告既有 FAIL，与 M4B-T4 记录一致）。

## 3. 策略与证据摘要

- **高危漏洞策略**：`High`/`Critical` 及未知级别在无有效处置时 CI 失败；无法立即修复须在 [security-risks.md](../security-risks.md) 处置表登记处置说明、责任人、UTC 截止日期；过期自动阻断。
- **当前状态**：漏洞 0（含传递依赖）；弃用包 `xunit 2.9.3` 已登记为测试项目 Legacy 弃用（不影响运行时镜像），责任 `platform-team`，截止 `2027-06-30`。
- **许可证策略**：102 个唯一包通过；清单由脚本生成并可重复；新增未映射/禁止/缺失元数据会阻断，需评审后扩展脚本白名单或替换依赖。
- **人工清单**：覆盖认证、最小权限、端口暴露、日志脱敏、TLS、备份密钥、容器非 root 与只读根文件系统检查项，并逐项给出验证命令/注意事项。

## 4. 证据文件

- [m4b-t5-security-baseline.json](../../artifacts/verification/m4b-t5-security-baseline.json)
- `artifacts/security/security-baseline-report.json`
- `artifacts/security/vulnerability-report.json`
- `artifacts/security/deprecation-report.json`
- `artifacts/security/security-baseline-summary.md`
- `artifacts/coverage/m4b-t5-unit-tests.trx`（1917/1917）
- `artifacts/verification/m4b-t5-integration.trx`（95/95）
- `artifacts/verification/m4b-t5-security-integration-targeted.trx`（定向 2/2）
