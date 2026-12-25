# M6-T8：科研 API、UI 与权限

- 日期：2026-12-25
- 目标版本：0.5（M6）
- 状态：已完成

## 实现与验证

- 新增 12 条科研/匿名化端点（query、profiles、exports、cancel/retry、manifest/report/package、burned-in override、mappings、reidentify）；DTO 枚举对外为字符串。
- `/Research` Razor 页面及导航（`research_exporter`/`admin` 可见），三语资源 zh-CN/en/es；`research_exporter` 可筛选/导出/下载但不可建 Profile、放行或访问映射；只读角色 403。
- OpenAPI、错误码与审计动作已更新；集成测试覆盖匿名 401、权限矩阵、UI 标记 `id="research-ae"`、CSRF POST Preview 200、下载审计。
- 证据：`M6ResearchExportIntegrationTests`、`ResearchApiModelsTests`、全量集成 100/100。
