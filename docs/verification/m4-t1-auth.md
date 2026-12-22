# M4-T1 认证、角色权限与审计验证记录

- 日期：2026-12-22
- 范围：`docs/M4里程碑开发任务计划.md` 4.1 / 技术方案 SEC-001~003
- 结论：已完成；未认证拒绝、角色越权拒绝与审计、日志/响应不含秘密均通过自动化验证；覆盖率门禁中 `Auth` 模块通过（行 98.7%、分支 93.5%），历史模块缺口未扩大。

## 1. 实现摘要

- 配置与契约：`Core/Configuration/AuthOptions.cs`、`AuthOptionsValidator.cs`（会话有效期、Cookie 名、DataProtection 密钥环相对路径、锁定策略、引导管理员成对配置校验）、`Core/Contracts/AuthContracts.cs`。
- `Auth` 模块：PBKDF2-SHA256 密码哈希（默认 210000 次，允许 10000–1000000）、角色常量与授权策略（`Admin`/`Operator`/`Reader`/`Auditor`）、Cookie 会话认证、`X-Api-Key` 令牌认证处理器、用户服务（登录失败锁定、启用/禁用、角色与密码重置、首次引导管理员）、令牌服务（`ifg_<prefix8>_<secret64hex>`，仅保存盐 + SHA-256 摘要，支持过期与幂等吊销）、审计写入（登录/登出/引导/用户/令牌/越权拒绝）。
- `Persistence`：`app_user`、`api_token` 实体与配置、`AuthStore`、迁移 `AddAuthPersistence`。
- `ApiHost`：Cookie + API Key 双认证方案、`Gateway` 默认策略转发、全部管理端点授权（读为 Reader、写/操作为 Operator、用户与令牌管理为 Admin）、登录/登出页面、`/api/v1/auth/*` 端点；403 由 `AuditAuthorizationMiddlewareResultHandler` 写入 `auth.authorization.denied` 审计（`Outcome=Denied`）。
- 文档同步：`docs/logging-and-error-codes.md`（认证 API 错误码、角色策略、审计动作）、`docs/ci.md`（`Auth` 纳入覆盖率门禁）。

## 2. SEC 验收映射

| 用例 | 验证方式与结果 |
|---|---|
| SEC-001 未认证拒绝 | 集成测试 `AuthenticationSessionAndRbac_AreEnforcedAndAudited`：未认证访问 `/api/v1/nodes`、`/api/v1/routes`、`/api/v1/auth/users`、`/api/v1/auth/me` 均返回 401；`/login` 匿名可访问（200）；错误密码 401 且写 `auth.login` Failure；登出后会话失效 `/auth/me` 401；集成测试 `ApiTokens_AuthenticateAndEnforceRoleExpiryAndRevocation`：非法/过期/已吊销令牌返回 401（`WWW-Authenticate` 含 `ApiKey`）。通过 |
| SEC-002 只读拒绝并审计 | 集成测试中 `readonly` 会话访问写路由返回 403，审计存在 `auth.authorization.denied`（actor=用户名、resource=`{Method} {Path}`、outcome=Denied）；`readonly`/`auditor` 写端点 403，`operator` 访问 Admin 端点 403；`readonly` 令牌写路由 403；角色变更后重新登录权限即时生效。通过 |
| SEC-003 日志/界面/API 不含秘密 | 用户列表不返回密码哈希；令牌列表不返回原始令牌、`tokenHash`、`salt`；原始令牌仅在创建响应返回一次；审计记录不含密码或原始令牌；ApiHost 进程 stdout/stderr 断言不含各测试密码与原始令牌；`/login` 页面与错误提示不反射凭据。通过 |

## 3. 测试验证

| 项目 | 结果 |
|---|---|
| Release 构建 | `dotnet build ImagingFlowGateway.sln -c Release --nologo`：0 警告 |
| 格式检查 | `dotnet format ImagingFlowGateway.sln --verify-no-changes --no-restore`：通过 |
| 单元测试 | 1439/1439 通过（M3 基线 1348，新增 91：Auth 模块 84、`AuthStore` 3、`BindAuthOptions` 4） |
| 集成测试 | 65/65 通过（原有 62 个 API/E2E/协议用例适配真实登录后全部通过；新增 `AuthApiIntegrationTests` 2 个、`AuthBootstrapIntegrationTests` 1 个） |
| 端到端回归 | `bash scripts/test/m3-e2e.sh`：26/26 通过（Docker 29.10.2、DCMTK 3.6.6） |
| 覆盖率 | 总体行 92.1%（6949/7546）、分支 88.5%（2362/2668）；`ImagingFlow.Gateway.Auth` 行 98.7%（605/613）、分支 93.5%（215/230），核心门禁 PASS |

集成测试关键断言：

- 会话：真实表单登录 302 `/`，`Set-Cookie` 含 `imagingflow.session=`、`httponly`、`samesite=strict`；`/auth/me` 返回 `admin`/`Cookies`/`mustChangePassword=true`。
- 用户与锁定：重复用户名 409 `AUTH_USER_EXISTS`、非法角色/弱密码 400 `AUTH_VALIDATION_FAILED`；连续 5 次失败后正确密码仍 401，数据库 `LockedUntil` 已设置且 `FailedLoginAttempts=0`，管理员重置密码后可登录并要求改密。
- 令牌：`POST /api/v1/auth/tokens` 返回 `^ifg_[A-Z2-9]{8}_[0-9a-f]{64}$` 原始令牌，数据库仅存摘要与盐；列表不泄露秘密；`X-Api-Key` 访问 `/auth/me` 返回角色/ApiKey/tokenId 并更新 `LastUsedAt`；过期 401；吊销 204 且幂等、未知 ID 404 `AUTH_TOKEN_NOT_FOUND`。
- 引导管理员：首次启动仅创建 `admin` 且 `mustChangePassword=true`，写单条 `auth.bootstrap`（actor=`system`、resource=`user:admin`、outcome=Success）；同库更换引导账号再次启动不重复创建，原管理员仍可登录。

## 4. 覆盖率与历史缺口说明

- 新增 `Auth` 已纳入核心安全门禁并通过（行/分支均 ≥90%）。
- 新增 `AuthStore` 单测将 `Persistence` 行覆盖率由 M3 的 80.2% 提升至 82.1%；新增 `BindAuthOptions` 单测将 `Infrastructure` 提升至 90.2%/93.3% 并通过核心门禁。
- 仓库既有历史缺口仍存在：`Persistence`（82.1%/78.0%）、`Storage`（88.8%/77.2%）、`Lifecycle`（分支 78.6%），均为 M2/M3 已记录的历史项，本次未扩大；总体行/分支 92.1%/88.5%。

## 5. 证据与文档

- 单元测试结果：`artifacts/coverage/unit-tests.trx`；覆盖率：`artifacts/coverage/*/coverage.cobertura.xml`。
- 验证摘要：`artifacts/verification/m4-t1-auth.json`。
- M3 端到端证据：`artifacts/verification/m3-e2e-results.json`。
- 文档同步：`docs/M4里程碑开发任务计划.md`、`docs/ImagingFlowGatway工作台账与进度.md`、`docs/logging-and-error-codes.md`、`docs/ci.md`。
