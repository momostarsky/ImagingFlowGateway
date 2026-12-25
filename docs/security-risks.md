# 安全风险登记与处置记录

本文档用于登记依赖漏洞、弃用包与已接受安全风险，并由 CI 安全基线门禁脚本 `scripts/ci/check-vulnerabilities.sh` 解析其中的处置表。扫描策略与执行方式见 [ci.md](./ci.md)，人工检查项见 [security-checklist.md](./security-checklist.md)。

## 1. 策略

| 项 | 门禁规则 |
|---|---|
| 高危/严重漏洞（`high`/`critical`） | `dotnet list package --vulnerable --include-transitive` 命中即失败，除非在下方处置表中登记有效且未到期的处置记录（含责任人与到期日） |
| 严重级别未知 | 按阻断处理（Fail-Closed） |
| `low`/`moderate` 漏洞 | 写入报告并告警，不阻断；由安全评审决定是否升级处置 |
| 弃用包（`deprecated`） | `dotnet list package --deprecated` 顶层命中即失败，除非登记有效且未到期的处置记录 |
| 到期处置 | 到期日早于扫描评估日（UTC，默认当天）自动失效并阻断构建，必须修复或重新评审登记 |
| Dependabot | `.github/dependabot.yml` 已启用 NuGet 与 GitHub Actions 每周检查；高危漏洞应优先通过依赖升级或版本覆盖修复 |

处置记录必须包含以下字段且不得留空：

- `Type`：`vulnerability` 或 `deprecated`
- `Package`：NuGet 包 ID，支持 `*` 通配（例如 `xunit*`），大小写不敏感
- `Advisory`：漏洞公告 URL/ID（如 `GHSA-xxxx-xxxx-xxxx`、完整 `advisoryUrl`）或 `*` 表示该包所有公告；弃用包可填 `*` 或弃用原因
- `Disposition`：处置/缓解说明与修复计划
- `Owner`：责任人/团队
- `Deadline`：`YYYY-MM-DD`（UTC），到期后自动阻断

## 2. 当前漏洞扫描状态

- 最近本地实跑（2026-12-25，M8-T2 最终安全审查，`bash scripts/ci/check-vulnerabilities.sh`）：漏洞命中 0（含传递依赖），高危/严重 0；弃用包 `xunit 2.9.3` 已按下表登记并豁免；门禁通过。
- 依赖许可证与 SBOM：同日复核 `bash scripts/ci/generate-licenses.sh --check` 与 `bash scripts/ci/generate-sbom.sh --version 1.0.0`，102 个包许可证一致、0 违规；证据见 `artifacts/verification/m8-sbom-check.json` 与 [m8-t2-security.md](verification/m8-t2-security.md)。
- 报告与证据：`artifacts/security/security-baseline-report.json`、`artifacts/security/vulnerability-report.json`、`artifacts/security/deprecation-report.json`、`artifacts/security/security-baseline-summary.md`，验证记录见 [m8-t2-security.md](verification/m8-t2-security.md) 与 [m4b-t5-security-baseline.md](verification/m4b-t5-security-baseline.md)。
- 无未处置的高危/严重漏洞。新发现漏洞由 CI `security_baseline` Job 阻断合并，修复或登记后再合并。

## 3. 处置记录表（脚本解析）

<!-- security-risks:dispositions:begin -->
| Type | Package | Advisory | Disposition | Owner | Deadline |
| --- | --- | --- | --- | --- | --- |
| deprecated | xunit | * | 测试项目顶层依赖 xunit 2.9.3 收到 Legacy 弃用提示；仅用于单元/集成测试，不进入发布镜像与运行时产物。跟踪 xunit v3 迁移评估并在期限内完成升级或续期评审 | platform-team | 2027-06-30 |
<!-- security-risks:dispositions:end -->

## 4. 已接受风险与补偿措施

| 风险 | 影响 | 补偿措施 | 责任/复核 |
|---|---|---|---|
| 管理 API 证书不支持无重启热轮换 | 计划内轮换需重启窗口 | 原子替换证书文件并安排维护窗口重启；启动时严格校验，失败 fail-fast 不降级 | 部署运维/每次轮换 |
| 离线 License 不联网吊销 | 无法实时吊销已签发 License | License 仅控制商业功能，不门控核心临床安全能力；到期/无效通过本地时间与告警处理 | 产品/发布评审 |
| 备份介质加密由部署方负责 | 备份文件若裸露存储可能泄露业务数据 | 备份根目录权限 `0750`、环境文件 `0600`；部署基线要求备份卷加密与密钥托管；见检查清单“备份与密钥” | 部署运维/发布前检查 |
| 日志摘要仅覆盖 `<DataRoot>/logs` 顶层 `*.log` | 轮转归档日志不进入诊断包摘要 | 诊断包仍执行逐文件扫描；归档日志通过独立受控日志系统保留与访问审计 | 运维/发布评审 |
| 本地容器 Compose 模板未强制只读根文件系统 | 容器逃逸可写文件面扩大 | 镜像非 root（`APP_UID`）；采用 systemd `ProtectSystem=strict` 或容器 `read_only` + 卷挂载加固，部署按清单验证 | 部署运维/发布前检查 |
| 容器 PostgreSQL 暴露端口到宿主 | 默认绑定所有接口存在网络暴露面 | 生产使用防火墙或 `127.0.0.1` 绑定/独立受管数据库，按检查清单验证监听地址 | 部署运维/发布前检查 |
