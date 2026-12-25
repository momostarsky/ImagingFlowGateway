# M6-T3：匿名化流水线

- 日期：2026-12-25
- 目标版本：0.5（M6）
- 状态：已完成

## 实现与验证

- `DeidentificationPipeline`：动作矩阵（REMOVE/DUMMY/DATE_ZERO/DATE_SHIFT/AGE_GENERALIZE/CLEAN_TEXT/UID_REMAP/KEEP）、嵌套序列递归、私有标签/Private Creator、File Meta 更新、Group Length 清理、年龄 ≥90 泛化 `090Y`、严格清零与纵向 HMAC 偏移、全量 UID 重映射。
- 源文件只读；输出前复核源 SHA-256，临时文件 + fsync + rename 原子写入。
- 测试：`tests/UnitTests/Research/DeidentificationPipelineTests.cs`、`DeidentificationPipelineBranchTests.cs`（每种动作、嵌套、Group Length、年龄/日期/UID 与异常分支）；集成导出包回读验证 StudyDate=20240214、无 PatientName、PatientIdentityRemoved=YES、SOP 2.25、无明文姓名/MRN。
