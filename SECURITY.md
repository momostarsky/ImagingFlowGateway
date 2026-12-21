# 安全策略（SECURITY）

ImagingFlow Gateway 处理可能包含 PHI/PII 的 DICOM 数据。本文档说明漏洞报告流程、支持版本、仓库与数据安全要求。对应技术方案第 8 节与工作台账 M0-T7。

## 1. 报告安全漏洞

- 请勿在公开 Issue、PR 或讨论中披露漏洞细节、利用代码或任何患者数据。
- 通过仓库维护者提供的私密渠道报告（例如 GitHub Security Advisory 的私密漏洞报告，或项目安全联系人邮箱）。
- 报告内容建议包含：受影响版本/提交、复现步骤、影响范围、可能的缓解措施。
- 维护者将在确认后评估严重性并安排修复；修复发布前请保持信息保密。

## 2. 支持版本

| 版本 | 状态 |
|---|---|
| 0.1.x（M0 开发基线） | 开发中，接受安全报告 |
| 更早版本 | 不再维护 |

## 3. 仓库与数据安全要求

- 禁止在仓库、Issue、PR、日志或测试中提交真实患者数据、PHI、客户配置、证书、私钥、数据库、日志或备份。
- 测试只使用 `SyntheticDicomFixtureGenerator` 生成的合成 DICOM 样本（见 `tests/Fixtures/README.md`）。
- `.env.example` 只包含本地开发占位值，不得包含真实密钥；`.env` 已被 `.gitignore` 忽略。
- 敏感配置（密码、私钥、共享密钥）通过环境变量、操作系统 Secret Store 或受限权限文件注入，不写入普通配置表或日志。
- 日志不得记录患者姓名、患者 ID、完整 DICOM Dataset、Pixel Data、认证令牌或私钥；字段规范见 `docs/logging-and-error-codes.md`。
- 管理 API 必须认证；默认仅监听 localhost 或受控管理网卡；DICOM Listener 暴露范围由部署者明确配置。
- 对 Association 数、对象大小、并发、超时与磁盘使用设置上限；防止路径穿越、任意文件读取、注入与拒绝服务。
- 诊断包默认脱敏，导出前执行 PHI/秘密扫描。
- License/授权校验不得限制或关闭核心临床安全能力（容量保护、持久化与成功响应关系、Verified-before-Cleanup、Fail-Closed 脱敏校验、审计与安全修复）。

## 4. GitHub 仓库安全设置

在 GitHub 仓库 `Settings → Code security and analysis` 启用：

- Secret Scanning 与 Push protection（阻止提交密钥/令牌）。
- Dependabot alerts 与 Dependabot security updates。
- Dependabot version updates（`.github/dependabot.yml`，覆盖 NuGet、GitHub Actions、Docker，每周检查）。
- 可选：Code scanning（CodeQL）。

分支保护（`Settings → Branches`，`main`）：

- 要求 Pull Request 合并与至少 1 个审批。
- 要求状态检查 `CI success`（`ci_success`）通过。
- 要求分支与 `main` 保持最新、解决所有评审对话、禁止直接推送。

详细配置见 `docs/ci.md`。

## 5. 合规措辞

产品与文档只陈述已实现的技术控制、Profile 与测试证据，不宣称“HIPAA Compliant/Certified”。客户采购时提供 Profile 边界说明与测试报告。
