# M6-T7：像素烧录显式放行与审计

- 日期：2026-12-25
- 目标版本：0.5（M6）
- 状态：已完成

## 实现与验证

- `BurnedInAnnotationOverrideService`：需授权角色与 `confirm=true`，仅对存在 `BurnedInRisk` 且状态为 `Blocked` 或 `Failed(DEID_BURNED_IN_BLOCKED)` 的可操作项生效；否则返回 `EXPORT_BURNED_IN_OVERRIDE_NOT_NEEDED`。
- 放行写审计 `DEID_BURNED_IN_OVERRIDE`，报告记录 `burned_in_risk_items` 与 `burned_in_override`（actor/role）；放行仅对当前任务对象生效。
- 测试：集成验证 confirm=false 403、admin 放行 200 Completed、二次放行 409 NotNeeded；单测覆盖禁用选项、未授权与 Failed 分支。
