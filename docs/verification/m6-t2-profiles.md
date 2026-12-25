# M6-T2：版本化 Profile 与规则表

- 日期：2026-12-25
- 目标版本：0.5（M6）
- 状态：已完成

## 实现与验证

- 规则表 `ps315-annex-e.v1.json`、`hipaa-safe-harbor-18.v1.json`；动作解析与未知标签默认 REMOVE、安全 UID 前缀保留。
- Profile 类型 `StrictSafeHarbor`/`LongitudinalShift`/`Custom`；严格模式禁止日期偏移、纵向偏移 1–36500、名称长度校验、快照哈希与递增版本持久化。
- 测试：`tests/UnitTests/Research/RuleTableAndProfileTests.cs`、`EncryptionAndMappingStoreTests.cs`、`M6PersistenceStoreTests.DeidentificationProfileStore_*`、`M6DocumentationTests/ResearchDocumentation`；集成 Profile 列表/非法 strict+dateShift 400/创建纵向 Profile 201。
- 证据：定向单测/集成 TRX 与 `artifacts/verification/m6-research-export-results.json`。
