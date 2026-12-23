# 安全审查清单（发布前）

本文档用于 ImagingFlow Gateway 发布、部署升级与公网/跨网段暴露前的人工安全确认。自动化门禁见 [ci.md](./ci.md) 与 `scripts/ci/check-vulnerabilities.sh`，已接受风险和补偿措施见 [security-risks.md](./security-risks.md)，实现与运维边界见 [security.md](./security.md)、[deployment.md](./deployment.md)、[licensing.md](./licensing.md)、[diagnostics.md](./diagnostics.md)。

使用方式：逐项确认并记录结果（通过 / 不适用 / 整改项与责任人）。任何“否”项在发布前必须修复，或在 [security-risks.md](./security-risks.md) 登记处置记录与期限。

## 1. 认证与授权

- [ ] 已修改 `Auth:BootstrapAdminUser` / `Auth:BootstrapAdminPasswordHash` 引导管理员口令，首次登录后为运维人员按最小权限创建账号，未共享通用管理员。
- [ ] 生产账号口令与 API Key 仅通过环境变量/密钥管理注入（`__` 环境变量或 secret），未写入仓库、镜像、Compose 文件、日志或配置导出物；`.env` 未提交。
- [ ] 会话 Cookie 使用 `HttpOnly`、`SameSite=Strict`；跨 HTTPS 访问时确认浏览器/网关策略与 `Secure`/代理终止方式一致；未在明文公网链路上传输会话 Cookie 或 API Key。
- [ ] 管理 API 仅授予必要角色（`admin`/`operator`/`readonly`/`auditor`）；`/api/v1/license`、诊断包、备份恢复、节点/路由/用户管理端点按需开放。
- [ ] 已确认 API Key 创建时仅返回一次明文，离职/泄露 Key 已吊销并生成新 Key；默认账号与示例口令已移除。
- [ ] 未认证访问 `/api/v1/*` 返回 401，越权访问返回 403 且产生 `auth.authorization.denied` 审计；验证命令示例：`curl -fsS -o /dev/null -w '%{http_code}\n' http://127.0.0.1:5080/api/v1/nodes` 返回 `401`。

## 2. 最小权限与数据保护

- [ ] 数据库使用专用账号（非超级用户），仅授予目标数据库连接与迁移所需权限；连接串中不包含 DBA/超级用户口令。使用 Compose 演示数据库时确认已按生产要求替换为独立数据库与最小权限账号。
- [ ] 数据根目录（`<DataRoot>`，如 `/var/lib/imagingflow`）和备份根目录（`/var/backups/imagingflow`）属主为服务用户、权限不超过 `0750`；环境文件 `/etc/imagingflow/imagingflow.env` 权限 `0600`。
- [ ] API 与 Worker 使用独立服务用户/容器身份，不共享登录 shell；Worker 不授予备份目录写权限。
- [ ] 未在主机、容器或镜像中遗留测试 DICOM、含真实 PHI 的样本、开发证书或调试密钥；对象存储/Spool 介质按数据保留策略处置。
- [ ] `max_nodes`/`max_instances` 等 License 建模字段不被误当作安全边界；核心临床安全能力不依赖 License（SEC-005）。

## 3. 端口暴露与网络

- [ ] 默认回环策略已核对：未显式配置 `Api:ListenUrl` 时 API 仅监听 `http://127.0.0.1:5080/`，不绑定公网网卡；修改为 `0.0.0.0`/`+`/`*` 前已完成风险评估并在受控网络/反向代理后暴露。
- [ ] 生产监听地址为 HTTPS（`Api:ListenUrl=https://...`）或由受控反向代理终止 TLS；HTTPS 端口（默认 `443`/配置端口）与 `Security:Https:HttpRedirectPort`（默认 `5080`）无冲突，防火墙按需放行跳转端口。
- [ ] DICOM 入站/出站端口（默认 `11112`/`104` 等实际配置）仅允许受信影像设备/节点网段访问；启用 DICOM TLS 时客户端与对端证书受信，未使用明文跨不可信网络传输 PHI。
- [ ] 使用 Compose 时确认 `postgres` 与 `api` 端口发布未裸露公网：生产改为 `127.0.0.1:PORT:PORT`、关闭宿主发布或置于隔离网络并配置防火墙；`.env.example` 默认口令已替换。
- [ ] 验证命令：`ss -lntp | grep -E '5080|5432|11112'`（按实际端口）确认监听地址；外部扫描仅发现预期端口。

## 4. 日志、审计与脱敏

- [ ] 结构化日志与审计不包含明文口令、API Key、证书密码、会话令牌、私钥、完整连接串、患者姓名/ID 或完整 DICOM UID；抽查最近日志与审计导出确认无敏感值。
- [ ] 诊断包通过 `GET /api/v1/diagnostics/bundle` 由 `admin` 生成，包含白名单内容与 SHA-256 清单，导出前逐文件 PHI/秘密扫描命中即阻断（409）；下载包按内部敏感资料保管，不进入工单附件或公开渠道。详见 [diagnostics.md](./diagnostics.md)。
- [ ] 日志轮转/保留策略已配置，审计记录与业务日志分离；`<DataRoot>/logs/*.log` 仅服务用户可读，历史归档访问受控。
- [ ] 告警通道已接入（`alert_event` 与 `ALERT_TRIGGERED` 审计）：关注 `dead_letter_growth`、`database_unavailable`、`license_expired`、`license_invalid`；告警介质不含 PHI。
- [ ] 错误响应遵循统一 `{ code, message, details }` 且不包含堆栈、SQL、连接串或内部绝对路径；验证示例：`curl -sS http://127.0.0.1:5080/api/v1/nodes -H 'X-Api-Key: invalid'` 不泄露密钥详情。

## 5. TLS 与证书

- [ ] 管理 API HTTPS：`Security:Https:CertificatePath` 指向可用 PEM/PFX，私钥仅服务用户可读（建议 `0600`/`0440`），PFX 密码通过环境变量/密钥管理注入；证书未过期、SAN 覆盖实际访问域名/IP、由受信 CA 签发（自签名仅限本地验证）。
- [ ] 已确认不存在“跳过证书校验”配置（无 `SkipValidation`/不验签开关）；非法/缺失/密码错误/过期证书在启动时 fail-fast，不降级为明文。
- [ ] DICOM TLS：`Security:Tls:Enabled=true` 时仅允许 TLS 1.2/1.3；客户端与节点证书校验开启，`RequireClientCertificate`（mTLS）与受信 CA 配置符合对端要求；`AllowedThumbprints` 仅在受控环境使用并接受告警审计。
- [ ] 证书轮换前验证新证书有效期/SAN/私钥匹配，原子替换文件并确认 DICOM 热轮换成功；管理 API 证书轮换安排在重启窗口并验证新连接生效。
- [ ] 验证命令（HTTPS 示例）：`openssl s_client -connect 127.0.0.1:5443 -servername gateway.example -CAfile /etc/imagingflow/trusted-ca.pem -verify_return_error </dev/null`；确认协议为 TLSv1.2/TLSv1.3 且验证返回 `Verify return code: 0 (ok)`；HTTP 跳转与 HSTS 按 [m4b-t2-https.md](verification/m4b-t2-https.md) 验证。

## 6. 备份、恢复与密钥

- [ ] 备份根目录（`Backup:BackupRootPath`）与宿主/卷存储已加密（LUKS/云盘加密/加密卷），备份介质访问受控并纳入保留与销毁策略；备份不含 DataProtection 密钥环（`dataprotection`）与脱敏映射数据（`deident_mapping_data`），离线导出的备份文件按敏感数据管理。
- [ ] DataProtection 密钥环（`<DataRoot>/dataprotection`）已单独安全备份并限制权限；丢失密钥环将导致既有 Cookie/受保护数据失效，恢复前先验证密钥环可用。
- [ ] 数据库与备份加密密钥、License 私钥（仓库外保管）、TLS 私钥、API Key、`POSTGRES_PASSWORD` 统一纳入密钥管理/托管，有轮换与吊销记录，不随备份或诊断包导出。
- [ ] 恢复演练验证 `POST /api/v1/restore` 的恢复前备份、迁移兼容检查与失败回滚；确认恢复后备份/密钥权限与保留策略仍生效；详细步骤见 [operations.md](./operations.md) 与 [deployment.md](./deployment.md)。
- [ ] 离线 License 文件权限建议 `0400`/`0440`；到期前完成续期替换，不依赖重启；确认到期/无效不关闭核心临床安全能力。

## 7. 容器与主机加固

- [ ] 容器镜像使用非 root 用户运行：`deployment/docker/Dockerfile` 中 `USER $APP_UID`；验证命令：`docker compose exec api id` 返回非 `uid=0`。未使用 `--privileged`、未挂载宿主机根目录或 Docker socket。
- [ ] 容器根文件系统：Compose 模板默认未启用只读根文件系统；生产部署应配置 `read_only: true`，仅为 `/var/lib/imagingflow`、`/var/backups/imagingflow`（API）、`/tmp`（如需要，`tmpfs: /tmp:rw,noexec,nosuid,size=64m`）提供可写卷，并验证健康检查、迁移、备份恢复均可写。systemd 部署确认单元中的 `ProtectSystem=strict`、`ReadWritePaths`、`NoNewPrivileges`、`PrivateTmp` 生效。
- [ ] 容器/主机限制资源与文件描述符（CPU、内存、`pids_limit`、日志大小），镜像基础标签固定到受支持的 `aspnet:10.0` 并定期通过 Dependabot/漏洞扫描更新。
- [ ] 宿主机时间同步（UTC）正常，影响 License 到期、审计时间与 HTTPS/证书校验；未关闭系统安全更新与防火墙。
- [ ] 镜像/容器不以 root 执行、不包含编译工具链之外的调试敏感文件；`docker inspect` 确认未注入多余环境变量；日志驱动限制大小与保留。

## 8. 自动化门禁与发布步骤

- [ ] `CI success`（含 Build、Unit、Integration、Auxiliary、Security baseline 各必需 Job）在发布提交上通过；构建零警告、格式检查通过、单元/集成/辅助测试通过。
- [ ] 安全基线门禁通过：`bash scripts/ci/check-vulnerabilities.sh` 无未处置高危/严重漏洞或弃用包（或处置记录未到期）；`bash scripts/ci/generate-licenses.sh --check` 清单一致且无禁止/未知许可证。
- [ ] 验证记录与产物已归档到 `artifacts/verification/`（至少含本次发布对应里程碑验证记录与安全基线报告），发布镜像具备可追溯版本/提交信息。
- [ ] 回滚方案与最近一次升级前备份已验证可用；维护窗口、证书/密钥轮换与回滚联系人已确认。
