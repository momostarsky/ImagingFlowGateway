# M6-T5：导出任务、清单、报告与清理

- 日期：2026-12-25
- 目标版本：0.5（M6）
- 状态：已完成

## 实现与验证

- `ExportJobService` 状态机、同步创建运行、容量预留（Critical/Unavailable 暂停、容量不足暂停恢复）、断点续跑与幂等、PHI 扫描失败删除交付并重置项失败、重试恢复。
- `manifest.csv` 10 列标准头；`deidentification-report.json` 字段与包哈希（按路径排序累计 SHA-256）；可选确定性 ZIP。
- `ExportCleanupService` 默认关闭；保护活动/待下载/被引用导出，先写 `export_cleanup_record` 再删目录。
- 测试：`ExportJobServiceTests`、`ExportJobServiceBranchTests`、`ExportCapacityAndStateMachineTests`；集成验证 manifest/report/package 下载与内容、二次放行 NotNeeded、错误状态码。
