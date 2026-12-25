# M6-T4：映射表保护与重标识边界

- 日期：2026-12-25
- 目标版本：0.5（M6）
- 状态：已完成

## 实现与验证

- `MappingEncryption`：32 字节密钥、权限 0400、AES-GCM `v1:` 密文、AAD 绑定任务/实体/字段、HMAC 索引；`MappingStore` 密文存储 `SourceKey/TargetValue` 与 `source_key_hash` 回填。
- 访问控制 `MappingAccessService`（默认 `admin`）、重标识默认禁用（403 `REIDENTIFY_DISABLED`）、映射访问审计；导出包/清单/报告不含映射与患者直接标识。
- 备份排除：`BackupLayout.ExcludedItems` 含 `data_protection_key_ring`、`deident_mapping_data`、`research_mapping_key`；`RestoreService` 校验三项必含；配置导出不输出密钥路径值。
- 测试：`EncryptionAndMappingStoreTests`、`ResearchBranchCoverageTests`、Backup/Configuration 测试；集成验证 DB 无明文映射并将 `SourceKey/TargetValue` 写为 `v1:` 密文、映射接口 RBAC。
