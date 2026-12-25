# M6-T1：科研筛选与冻结

- 日期：2026-12-25
- 目标版本：0.5（M6）
- 状态：已完成

## 实现与验证

- `ResearchFilter`、`ResearchFilterValidator`、`ResearchQueryService`、`ResearchObjectCatalog`、`ResearchQueryStore`。
- 支持 Study/Series/Object 计数、预估字节、隔离/缺失/非持久化/文件缺失排除摘要、数量与字节上限、空集拒绝、条件快照与匹配对象 ID 冻结。
- 测试：`tests/UnitTests/Research/ResearchQueryServiceTests.cs`（条件组合、每字段边界、JSON 错误、排除原因、空集/上限、快照复现）；`tests/IntegrationTests/Api/M6ResearchExportIntegrationTests.cs`（预览计数/排序/非法筛选 400）；`M6PersistenceStoreTests.ResearchQueryStore_*`（损坏 JSON 回退）。
- 证据：`artifacts/verification/m6-research-export-unit.trx`、`artifacts/verification/m6-research-export-integration.trx`、`artifacts/verification/m6-research-export-results.json`。
