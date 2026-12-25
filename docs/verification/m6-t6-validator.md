# M6-T6：Fail-Closed 校验器与烧录规则

- 日期：2026-12-25
- 目标版本：0.5（M6）
- 状态：已完成

## 实现与验证

- `DeidentificationValidator` 独立回读磁盘文件执行 6 项检查：声明、残留标签、Canary、UID 合法性与拓扑、烧录、文件完整性，错误码 `DEID_MISSING_DECLARATION`/`DEID_RESIDUAL_TAG`/`DEID_CANARY_HIT`/`DEID_INVALID_UID`/`DEID_BURNED_IN_BLOCKED`/`DEID_FILE_INVALID`。
- 烧录策略默认阻断 `BurnedInAnnotation=YES` 与 US/SC/ES 高风险模态；失败项绝不进入 manifest/报告/包。
- License 过期/无效回归：`Validator_RemainsFailClosed_WhenLicenseIsExpiredOrInvalid` 保持校验与阻断（SEC-005 追加）。
- 测试：`tests/UnitTests/Research/DeidentificationValidatorTests.cs`、`ExportJobServiceTests`（失败项隔离）。
