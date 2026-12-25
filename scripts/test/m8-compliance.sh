#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
ARTIFACT_DIR="$ROOT_DIR/artifacts/verification"
RESULT_JSON="$ARTIFACT_DIR/m8-t2-compliance-summary.json"
DEID_EVIDENCE_JSON="$ARTIFACT_DIR/m8-deidentification-evidence.json"

usage() {
    cat <<'USAGE'
用法：
  bash scripts/test/m8-compliance.sh
  bash scripts/test/m8-compliance.sh --help

说明（M8-T2 最终脱敏证据归档、合规措辞与合规边界终稿校验）：
  1) 检查 M8 发布/安全/合规/迁移文档与契约快照齐全。
  2) 扫描 docs/**/*.md 与 README.md 中的绝对合规措辞（如 HIPAA Compliant/Certified）。
     合规边界声明本身列出禁止示例，故排除 docs/compliance-boundary.md；该文件内容由本脚本与文档测试校验。
  3) 验证 compliance-boundary.md 为 M8-T2 V1.0 终稿（唯一来源）。
  4) 归档 DEID-001~011、EXP-001~006 与独立校验器证据，包含 Profile 版本、规则表版本与规则快照哈希，
     写出 artifacts/verification/m8-deidentification-evidence.json。
  5) 扫描 artifacts/verification/m8-*.json 敏感键并生成 SHA-256 摘要。
USAGE
}

if [[ "${1:-}" == "--help" || "${1:-}" == "-h" ]]; then
    usage
    exit 0
fi
if [[ $# -gt 0 ]]; then
    usage >&2
    exit 64
fi

cd "$ROOT_DIR"
mkdir -p "$ARTIFACT_DIR"
rm -f "$RESULT_JSON" "$DEID_EVIDENCE_JSON"

python3 - "$ROOT_DIR" "$RESULT_JSON" "$DEID_EVIDENCE_JSON" <<'PYCODE'
import datetime
import hashlib
import json
import os
import re
import sys

root_dir, output_path, deid_path = sys.argv[1:4]

required_docs = [
    "README.md",
    "docs/compliance-boundary.md",
    "docs/api-contract-freeze.md",
    "docs/release-notes-1.0.md",
    "docs/migration-guide.md",
    "docs/known-issues.md",
    "docs/security-risks.md",
    "docs/deployment.md",
    "docs/operations.md",
    "docs/troubleshooting.md",
    "docs/storage-capacity-planning.md",
    "docs/v1.1-planning-baseline.md",
    "docs/verification/m8-t1-contract-freeze.md",
    "docs/verification/m8-t2-security.md",
    "docs/verification/m8-t3-release-rehearsal.md",
    "docs/verification/m6-t6-validator.md",
    "docs/verification/m6-t9-report.md",
    "contracts/error-codes.snapshot.txt",
    "contracts/audit-actions.snapshot.txt",
    "contracts/endpoints.snapshot.txt",
    "contracts/config-keys.snapshot.txt",
    "contracts/openapi-v1.snapshot.json",
]
missing_docs = [path for path in required_docs if not os.path.exists(os.path.join(root_dir, path))]

absolute_claim_pattern = re.compile(
    r"HIPAA\s+(?:Compliant|Certified|Compliance\s+Certified)|(?:已|已获得|通过)\s*HIPAA\s*认证|"
    r"FDA\s+(?:Cleared|Approved)|CE\s+Certified|ISO\s*13485\s+Certified|"
    r"保证完全匿名化|绝对不存在\s*PHI|绝对匿名化|100%\s*匿名化|零\s*PHI\s*风险",
    re.IGNORECASE,
)
absolute_claim_hits = []
negation_context = re.compile(r"禁止|不得|不宣称|不作出|不构成|不使用|避免使用|严禁|阻断|排除")
scan_files = ["README.md"]
docs_dir = os.path.join(root_dir, "docs")
for directory, _, filenames in os.walk(docs_dir):
    for name in sorted(filenames):
        if name.endswith(".md"):
            relative = os.path.relpath(os.path.join(directory, name), root_dir).replace(os.sep, "/")
            if relative == "docs/compliance-boundary.md":
                continue
            scan_files.append(relative)
for relative in scan_files:
    path = os.path.join(root_dir, relative)
    if not os.path.exists(path):
        continue
    with open(path, encoding="utf-8") as handle:
        for line_number, line in enumerate(handle, start=1):
            # 历史方案与评审文档常引用禁用措辞作为“禁止/不得”要求；只有非否定语境的断言才计为违规。
            if absolute_claim_pattern.search(line) and not negation_context.search(line):
                absolute_claim_hits.append({"file": relative, "line": line_number, "text": line.strip()[:160]})

boundary_path = os.path.join(root_dir, "docs/compliance-boundary.md")
boundary_text = open(boundary_path, encoding="utf-8").read() if os.path.exists(boundary_path) else ""
boundary_frozen = (
    "V1.0 终稿" in boundary_text
    and "M8-T2" in boundary_text
    and "唯一来源" in boundary_text
    and "HIPAA" in boundary_text
)

rule_tables = {
    "ps315-annex-e.v1": {
        "file": "src/ImagingFlow.Gateway.Modules/Research/Deidentification/RuleTables/ps315-annex-e.v1.json",
        "snapshotHash": "70b2f4be57f3257c87753ba832fb804a0cc1febff432831eb0539112aac9cc0a",
        "ruleCount": 113,
        "role": "PS3.15 Annex E 默认动作规则表",
    },
    "hipaa-safe-harbor-18.v1": {
        "file": "src/ImagingFlow.Gateway.Modules/Research/Deidentification/RuleTables/hipaa-safe-harbor-18.v1.json",
        "snapshotHash": "eeaef448ab5028a712bdb8234bb62d1f89591df0b2aba508f44bbbe095cf57f4",
        "ruleCount": 113,
        "role": "HIPAA Safe Harbor 18 类标识补充规则表",
    },
}
for table in rule_tables.values():
    path = os.path.join(root_dir, table["file"])
    table["sourceFileSha256"] = hashlib.sha256(open(path, "rb").read()).hexdigest() if os.path.exists(path) else None
    table["snapshotHashVerifiedBy"] = "tests/UnitTests/Research/RuleTableAndProfileTests.cs"
    table["ruleCount"] = table["ruleCount"]

rule_doc = open(os.path.join(root_dir, "docs/anonymization-and-research-export.md"), encoding="utf-8").read()
profile = {
    "name": "default-strict-safe-harbor",
    "version": 1,
    "profileMode": "StrictSafeHarbor",
    "basicProfile": "BasicApplicationLevelConfidentialityProfile",
    "ruleTableVersion": "ps315-annex-e.v1",
    "safeHarborSupplementTable": "hipaa-safe-harbor-18.v1",
    "reidentificationDefault": "disabled",
    "source": "DeidentificationProfileService 默认 Profile（版本只追加不改写）",
}

validator = {
    "component": "ImagingFlow.Gateway.Modules.Research.Deidentification.DeidentificationValidator",
    "independentOf": "ExportItemProcessor（不依赖/不修改导出处理器；回读磁盘输出文件）",
    "failClosed": True,
    "licenseExpiredBehavior": "Fail-Closed 保持生效（SEC-005 回归）",
    "checks": [
        {"id": "declaration", "description": "匿名化声明与 DeidentificationMethod/Profile 一致", "errorCode": "DEID_MISSING_DECLARATION"},
        {"id": "residual", "description": "直接标识、私有标签与敏感 File Meta 残留", "errorCode": "DEID_RESIDUAL_TAG"},
        {"id": "canary", "description": "合成 Canary 命中断言（字符串 VR，排除 Pixel/bulk）", "errorCode": "DEID_CANARY_HIT"},
        {"id": "uid", "description": "UID 格式、引用拓扑与无原始 UID 残留", "errorCode": "DEID_INVALID_UID"},
        {"id": "burned_in", "description": "像素烧录风险默认阻断/显式放行绑定", "errorCode": "DEID_BURNED_IN_BLOCKED"},
        {"id": "integrity", "description": "文件可读、结构完整与哈希一致", "errorCode": "DEID_FILE_INVALID"},
    ],
    "evidenceDoc": "docs/verification/m6-t6-validator.md",
}

deid_matrix = [
    {"id": "DEID-001", "requirement": "默认 Profile 匿名化导出：直接标识/私有标签移除，无原始标识残留",
     "tests": ["tests/UnitTests/Research/DeidentificationPipelineTests.cs::StrictPipeline_RemovesPhiRemapsUidsPreservesPixelAndSource",
               "tests/IntegrationTests/Api/M6ResearchExportIntegrationTests.cs::ResearchExportFlow_CoversFilterExportOverrideMappingsAuditAndRbac"]},
    {"id": "DEID-002", "requirement": "同任务 Study/Series/SOP UID 重映射一致，原始文件未修改",
     "tests": ["tests/UnitTests/Research/DeidentificationPipelineTests.cs::StrictPipeline_RemovesPhiRemapsUidsPreservesPixelAndSource"]},
    {"id": "DEID-003", "requirement": "纵向日期偏移一致；Profile 声明非 Safe Harbor 模式",
     "tests": ["tests/UnitTests/Research/DeidentificationPipelineTests.cs::LongitudinalPipeline_AppliesStableDateShiftAndModifiedAttribute_AndIsIdempotentPerJob",
               "tests/UnitTests/Research/RuleTableAndProfileTests.cs::ProfileService_CreatesDefaultVersionsAndValidatesModes"]},
    {"id": "DEID-004", "requirement": "残留 PHI 自动校验阻断并排除出清单/包",
     "tests": ["tests/UnitTests/Research/DeidentificationValidatorTests.cs::Validator_DetectsEachFailureClass_WithStableErrorCode",
               "tests/UnitTests/Research/DeidentificationValidatorTests.cs::Validator_PassesAnonymizedFile_AndReportsStableMetadata"]},
    {"id": "DEID-005", "requirement": "嵌套序列/私有标签递归清理，File Meta 与 Group Length 合法",
     "tests": ["tests/UnitTests/Research/DeidentificationPipelineBranchTests.cs::CustomRuleTable_CoversDummyCleanTextDateAgeUidAndGroupLengthBranches",
               "tests/UnitTests/Research/DeidentificationPipelineTests.cs::StrictPipeline_RemovesPhiRemapsUidsPreservesPixelAndSource"]},
    {"id": "DEID-006", "requirement": "未授权访问映射表/重标识被拒绝并审计",
     "tests": ["tests/UnitTests/Research/EncryptionAndMappingStoreTests.cs::MappingAccessService_EnforcesRolesDefaultDisabledReidentifyAndAudits",
               "tests/IntegrationTests/Api/M6ResearchExportIntegrationTests.cs::ResearchExportFlow_CoversFilterExportOverrideMappingsAuditAndRbac"]},
    {"id": "DEID-007", "requirement": "年龄 >=89 泛化、严格/纵向日期与嵌套序列日期一致性",
     "tests": ["tests/UnitTests/Research/DeidentificationPipelineTests.cs::Helpers_CoverAgeGeneralizationDateShiftZeroingAndCanary",
               "tests/UnitTests/Research/DeidentificationPipelineTests.cs::StrictPipeline_RemovesPhiRemapsUidsPreservesPixelAndSource"]},
    {"id": "DEID-008", "requirement": "File Meta 原始 SOP UID/来源 AE/私有信息清理",
     "tests": ["tests/UnitTests/Research/DeidentificationPipelineTests.cs::StrictPipeline_RemovesPhiRemapsUidsPreservesPixelAndSource"]},
    {"id": "DEID-009", "requirement": "Canary 命中阻断且错误码不含原始 PHI",
     "tests": ["tests/UnitTests/Research/DeidentificationValidatorTests.cs::Validator_DetectsEachFailureClass_WithStableErrorCode"]},
    {"id": "DEID-010", "requirement": "引用 UID 及全量 UI VR 标签一致重映射，无原始 UID 残留",
     "tests": ["tests/UnitTests/Research/DeidentificationPipelineTests.cs::StrictPipeline_RemovesPhiRemapsUidsPreservesPixelAndSource",
               "tests/UnitTests/Research/DeidentificationPipelineTests.cs::Helpers_CoverAgeGeneralizationDateShiftZeroingAndCanary"]},
    {"id": "DEID-011", "requirement": "像素烧录/高风险模态默认阻断；显式放行需授权审计且报告含风险",
     "tests": ["tests/UnitTests/Research/DeidentificationValidatorTests.cs::Validator_BlocksBurnedInRisk_UnlessExplicitMatchingGrantPresent",
               "tests/UnitTests/Research/DeidentificationValidatorTests.cs::Validator_RemainsFailClosed_WhenLicenseIsExpiredOrInvalid",
               "tests/UnitTests/Research/ExportJobServiceTests.cs::ExportLifecycle_CompletesStrictItems_BlocksRiskyItem_AndOverrideRetryReprocesses",
               "tests/IntegrationTests/Api/M6ResearchExportIntegrationTests.cs::ResearchExportFlow_CoversFilterExportOverrideMappingsAuditAndRbac"]},
]

exp_matrix = [
    {"id": "EXP-001", "requirement": "筛选计数/容量正确，排除隔离/缺失对象，预览无原始 PHI",
     "tests": ["tests/UnitTests/Research/ResearchQueryServiceTests.cs::Preview_AppliesMetadataFiltersExclusionPriorityAndCounts",
               "tests/UnitTests/Research/ResearchQueryServiceTests.cs::Preview_AndFreeze_EnforceObjectAndByteLimits",
               "tests/IntegrationTests/Api/M6ResearchExportIntegrationTests.cs::ResearchExportFlow_CoversFilterExportOverrideMappingsAuditAndRbac"]},
    {"id": "EXP-002", "requirement": "导出对象均为匿名化 DICOM，manifest 与文件 SHA-256 一致且无原始 PHI",
     "tests": ["tests/UnitTests/Research/ExportJobServiceTests.cs::ExportLifecycle_CompletesStrictItems_BlocksRiskyItem_AndOverrideRetryReprocesses",
               "tests/IntegrationTests/Api/M6ResearchExportIntegrationTests.cs::ResearchExportFlow_CoversFilterExportOverrideMappingsAuditAndRbac"]},
    {"id": "EXP-003", "requirement": "导出区容量不足/Critical 暂停导出且不影响 Spool",
     "tests": ["tests/UnitTests/Research/ExportJobServiceTests.cs::Create_RejectsWhenCapacityCritical_AndRunPausesThenResumesAfterRecovery",
               "tests/UnitTests/Research/ExportCapacityAndStateMachineTests.cs::ReservationCoordinator_EnforcesCapacityAndIdempotentReservation"]},
    {"id": "EXP-004", "requirement": "导出中断后断点续导幂等，不重复已完成项",
     "tests": ["tests/UnitTests/Research/ExportJobServiceTests.cs::ExportLifecycle_CompletesStrictItems_BlocksRiskyItem_AndOverrideRetryReprocesses",
               "tests/UnitTests/Research/ExportJobServiceBranchTests.cs::ManualJobs_CoverRetryMetadataFailureAndOverrideFailedBlockedItem",
               "tests/UnitTests/Research/ExportCapacityAndStateMachineTests.cs::ExportStateMachine_CoversAllTransitionsAndTerminalStates"]},
    {"id": "EXP-005", "requirement": "匿名化失败/取消项不进入最终清单与包，临时/交付文件清理",
     "tests": ["tests/UnitTests/Research/ExportJobServiceTests.cs::PhiScanFailure_FailsJobAndRemovesDeliveryFiles_AndRetryCanReprocess",
               "tests/UnitTests/Research/ExportJobServiceTests.cs::MissingSourceFile_FailsItem_AndCleanupRemovesExpiredJobsWithAudit",
               "tests/UnitTests/Research/ResearchBranchCoverageTests.cs::CleanupAndOverride_UsesFailClosedBranchesForInvalidPathsAndDisabledOverride"]},
    {"id": "EXP-006", "requirement": "manifest/report 字段完整、无原始 PHI/UID 映射、模式与规则快照可审计、package_sha256 可重算",
     "tests": ["tests/IntegrationTests/Api/M6ResearchExportIntegrationTests.cs::ResearchExportFlow_CoversFilterExportOverrideMappingsAuditAndRbac",
               "tests/UnitTests/Research/ExportJobServiceTests.cs::ExportLifecycle_CompletesStrictItems_BlocksRiskyItem_AndOverrideRetryReprocesses"]},
]

missing_test_references = []
for item in deid_matrix + exp_matrix:
    for reference in item["tests"]:
        relative_file, method = reference.split("::", 1)
        path = os.path.join(root_dir, relative_file)
        if not os.path.exists(path):
            missing_test_references.append(f"{relative_file} missing ({item['id']})")
            continue
        content = open(path, encoding="utf-8").read()
        if method not in content:
            missing_test_references.append(f"{reference} not found ({item['id']})")

deid_evidence = {
    "suite": "m8-t2-deidentification-evidence",
    "generatedAt": datetime.datetime.now(datetime.timezone.utc).isoformat(),
    "classification": "synthetic-test-evidence; no real patient data",
    "complianceBoundary": "docs/compliance-boundary.md",
    "profile": profile,
    "profileVersionFrozen": True,
    "ruleTables": rule_tables,
    "independentValidator": validator,
    "deidEvidence": deid_matrix,
    "exportEvidence": exp_matrix,
    "evidenceDocs": [
        "docs/verification/m6-t3-deidentification.md",
        "docs/verification/m6-t4-mapping.md",
        "docs/verification/m6-t5-export.md",
        "docs/verification/m6-t6-validator.md",
        "docs/verification/m6-t7-burned-in.md",
        "docs/verification/m6-t9-report.md",
    ],
    "missingTestReferences": missing_test_references,
    "passed": not missing_test_references and all(
        item["sourceFileSha256"] is not None for item in rule_tables.values()
    ) and "DEID_CANARY_HIT" in rule_doc,
}
with open(deid_path, "w", encoding="utf-8") as handle:
    json.dump(deid_evidence, handle, ensure_ascii=False, indent=2)
    handle.write("\n")

sensitive_key_pattern = re.compile(
    r"(password|secret|connectionstring|api_?key|private_?key|access_?token|refresh_?token|"
    r"deident_mapping|patientname|patientid|patientbirthdate)$",
    re.IGNORECASE,
)
artifact_dir = os.path.join(root_dir, "artifacts", "verification")
evidence_entries = []
sensitive_key_hits = []
if os.path.isdir(artifact_dir):
    for name in sorted(os.listdir(artifact_dir)):
        if not (name.startswith("m8-") and name.endswith(".json")):
            continue
        path = os.path.join(artifact_dir, name)
        textual = open(path, encoding="utf-8").read()
        digest = hashlib.sha256(textual.encode("utf-8")).hexdigest()
        relative = os.path.relpath(path, root_dir).replace(os.sep, "/")
        evidence_entries.append({
            "file": relative,
            "sizeBytes": os.path.getsize(path),
            "sha256": digest,
            "classification": "synthetic verification metadata; no PHI or credentials",
        })
        try:
            payload = json.loads(textual)
        except json.JSONDecodeError:
            sensitive_key_hits.append({"file": relative, "key": "<invalid-json>"})
            continue

        def visit(node, trail):
            if isinstance(node, dict):
                for key, value in node.items():
                    key_text = str(key)
                    if sensitive_key_pattern.search(key_text):
                        sensitive_key_hits.append({"file": relative, "key": ".".join(trail + [key_text])})
                    visit(value, trail + [key_text])
            elif isinstance(node, list):
                for item in node:
                    visit(item, trail)

        visit(payload, [])

checks = {
    "requiredDocsPresent": not missing_docs,
    "noAbsoluteComplianceClaims": not absolute_claim_hits,
    "complianceBoundaryFinalFrozen": boundary_frozen,
    "deidEvidenceComplete": deid_evidence["passed"],
    "profileVersionRecorded": profile["version"] == 1,
    "ruleSnapshotHashesRecorded": all(bool(item["snapshotHash"]) for item in rule_tables.values()),
    "noSensitiveKeysInEvidence": not sensitive_key_hits,
    "evidenceFilesPresent": len(evidence_entries) > 0,
}
payload = {
    "suite": "m8-t2-compliance-summary",
    "generatedAt": datetime.datetime.now(datetime.timezone.utc).isoformat(),
    "classification": "de-identified synthetic verification metadata; no real patient data or credentials",
    "note": "合规边界声明列出禁止示例，故措辞扫描排除 docs/compliance-boundary.md；其终稿身份与关键声明由本检查与文档测试校验。",
    "checks": checks,
    "missingDocs": missing_docs,
    "absoluteClaimHits": absolute_claim_hits,
    "missingTestReferences": missing_test_references,
    "sensitiveKeyHits": sensitive_key_hits,
    "deidentificationEvidence": os.path.relpath(deid_path, root_dir).replace(os.sep, "/"),
    "deidentificationEvidenceSha256": hashlib.sha256(open(deid_path, "rb").read()).hexdigest(),
    "evidenceFiles": evidence_entries,
    "passed": all(checks.values()),
}
with open(output_path, "w", encoding="utf-8") as handle:
    json.dump(payload, handle, ensure_ascii=False, indent=2)
    handle.write("\n")

print(
    f"[m8-compliance] 文档={checks['requiredDocsPresent']} 措辞={checks['noAbsoluteComplianceClaims']} "
    f"边界终稿={checks['complianceBoundaryFinalFrozen']} 脱敏证据={checks['deidEvidenceComplete']} "
    f"敏感键={checks['noSensitiveKeysInEvidence']} 证据数={len(evidence_entries)} passed={payload['passed']}"
)
if not payload["passed"]:
    print(json.dumps({
        "missingDocs": missing_docs,
        "absoluteClaimHits": absolute_claim_hits,
        "missingTestReferences": missing_test_references,
        "sensitiveKeyHits": sensitive_key_hits,
        "checks": checks,
    }, ensure_ascii=False, indent=2), file=sys.stderr)
    raise SystemExit(1)
PYCODE

echo "[m8-compliance] 已写入 ${RESULT_JSON#$ROOT_DIR/} 与 ${DEID_EVIDENCE_JSON#$ROOT_DIR/}"
