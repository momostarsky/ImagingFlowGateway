# M6-T9：文档、合规边界与全量验证

- 日期：2026-12-25
- 目标版本：0.5（M6）
- 状态：已完成

## 实现与验证

- 新增 `docs/anonymization-and-research-export.md`、`docs/compliance-boundary.md`；更新 `docs/operations.md`、`docs/logging-and-error-codes.md`、`docs/api-changelog.md`、`README.md`；`RepositoryDocumentationTests` 增加文档字段/链接与绝对合规措辞检查。
- 全量验证：Release 构建 0 warning / 0 error；`dotnet format --verify-no-changes --no-restore` 通过；全量单元 2055/2055；全量集成 100/100；安全基线 28 项目 0 漏洞；许可证 102 包一致。
- 覆盖率：Research 95.6%/90.6%（≥90/90）、Api 83.3%/92.8%（≥80 line）、Core 95.2%/90.7%、Persistence 93.0%/91.0%；Storage 88.8%/77.2% 为历史缺口未恶化，门禁脚本如实报告。
- 证据：`artifacts/verification/m6-unit-coverage-summary.json`、`artifacts/verification/m6-unit-final.trx`、`artifacts/verification/m6-integration.trx`、`artifacts/verification/m6-coverage-gate.log`、`artifacts/verification/m6-research-export-results.json`、`scripts/test/m6-research-export.sh`。
- DEID-001~011 与 EXP-001~006 均映射到上述单测与端到端集成用例；禁止绝对合规宣称，未打 tag（待发布流程统一处理）。
