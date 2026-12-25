# M8-T1 契约冻结与发布文档验证记录

- **日期：** 2026-12-25
- **范围：** 缺陷冻结复核、契约快照基线、CI 契约比对、1.0.0 发布说明与迁移指南。

## 1. 缺陷清单冻结复核对齐

- [known-issues.md](../known-issues.md) 已替换为 M8-T1 冻结复核口径：P0=0、P1=0；P2 条目 `M7-OBS-001`~`M7-OBS-005` 以“现场环境条件不足、需在客户现场/预生产复核”为理由书面延期到 V1.1，责任人与复核入口保持可追踪。
- M7 已关闭的 `M7-DEF-001`（P1）修复与回归证据保留在 `tests/IntegrationTests/EndToEnd/M7StabilityIntegrationTests.cs`，并写入 [release-notes-1.0.md](../release-notes-1.0.md) 第 3 节。
- 复核结论：V1.0 发布范围内不存在未关闭的 P0/P1 本地缺陷；延期项均有书面理由、验证条件与目标版本，不阻塞本地合成环境发布候选。

## 2. 契约快照与哈希

由 `scripts/ci/contract_snapshot.py` 扫描源码提取并由 [api-contract-freeze.md](../api-contract-freeze.md) 冻结：

| 快照 | 条目 | SHA-256 |
|---|---:|---|
| `contracts/endpoints.snapshot.txt` | 68 | `61c4db6d0dc6dee4d8474271dc9f060b2d7f5954ccb9e3bf59340177ec768b36` |
| `contracts/error-codes.snapshot.txt` | 182 | `f59d15b9977e7f669a89a5a982568c619814f51b3116f515894ccea06e5cd24e` |
| `contracts/audit-actions.snapshot.txt` | 45 | `e9fe90a82fbf0e0bfdb9a04bfc69bbb2621ee3e21d03112d9e75bc298e3af6c5` |
| `contracts/config-keys.snapshot.txt` | 101 | `8fe50e2b93e60e54292f5fe6ff59763d412248ba300eaaaecb65d1b3aaf8131e` |
| `contracts/openapi-v1.snapshot.json` | OpenAPI 3.1.1 | `f963c02667f8b2df1e902181b37d41db08b27ddd7ade65adf75eb8eccf91f2aa` |

- 数据库迁移链冻结为 9 项，末项 `20261225053759_M6ResearchSchema`；V1.0 无新增迁移。
- 导出字段冻结见 [api-contract-freeze.md](../api-contract-freeze.md) 第 8 节（`manifest.csv` 10 列、`deidentification-report.json` 字段）。
- 默认 Profile `default-strict-safe-harbor` v1 与规则表快照哈希在 `RuleTableAndProfileTests` 中固化：
  - `ps315-annex-e.v1`：`70b2f4be57f3257c87753ba832fb804a0cc1febff432831eb0539112aac9cc0a`
  - `hipaa-safe-harbor-18.v1`：`eeaef448ab5028a712bdb8234bb62d1f89591df0b2aba508f44bbbe095cf57f4`

## 3. 自动比对与结果

| 门禁 | 命令 | 结果 |
|---|---|---|
| 静态快照比对 | `bash scripts/ci/check-contracts.sh` | 通过：`error-codes=182, audit-actions=45, endpoints=68, config-keys=101`；证据 `artifacts/verification/m8-contracts-check.json` |
| OpenAPI 快照比对 | `ApiContractSnapshotIntegrationTests`（`UPDATE_CONTRACT_SNAPSHOT=1` 仅用于声明更新；比对前将 `servers[].url` 的 loopback 动态端口规范化为 `http://127.0.0.1:5080`） | 通过 |
| CI 门禁 | `.github/workflows/ci.yml` 在构建/静态检查阶段执行 `check-contracts.sh` | 已接入 |

未声明修改导致任一快照不一致即失败；更新快照必须同步 [api-changelog.md](../api-changelog.md)、[api-contract-freeze.md](../api-contract-freeze.md)、[release-notes-1.0.md](../release-notes-1.0.md) 与 [migration-guide.md](../migration-guide.md)。

## 4. 发布说明与迁移指南

- [release-notes-1.0.md](../release-notes-1.0.md)：覆盖版本摘要、能力清单、修复/行为变更、交付物与可复现构建、安全合规状态、验证摘要、延期项与限制。
- [migration-guide.md](../migration-guide.md)：覆盖升级前检查、配置迁移与 101 键对照入口、9 项迁移链、备份回滚边界、Docker Compose/自包含原生包/systemd 三类迁移步骤与升级后验证清单。
- [api-changelog.md](../api-changelog.md) 已追加 `1.0.0（M8-T1，2026-12-25）` 契约冻结条目，明确无新增功能与无破坏性 API 变更。
