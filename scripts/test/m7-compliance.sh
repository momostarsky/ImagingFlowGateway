#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
ARTIFACT_DIR="$ROOT_DIR/artifacts/verification"
RESULT_JSON="$ARTIFACT_DIR/m7-t4-compliance-summary.json"

usage() {
    cat <<'USAGE'
用法：
  bash scripts/test/m7-compliance.sh
  bash scripts/test/m7-compliance.sh --help

说明（M7-T4 脱敏证据摘要与合规措辞扫描）：
  1) 检查 M7 合规/试用文档齐全：compliance-boundary、known-issues、trial-feedback、
     compatibility-matrix、verification/m7-t1..t4。
  2) 扫描对外/试用交付文档中的绝对合规措辞（如 HIPAA Compliant/Certified）。
     合规边界声明本身列出禁止示例，扫描时排除该文件；其内容由文档测试校验。
  3) 扫描 artifacts/verification/m7-*.json 中的敏感键（password/secret/connectionString/
     apiKey/token/privateKey 等）并确认不存在原始 PHI/凭据键；生成 SHA-256 脱敏证据摘要。
  4) 写出 artifacts/verification/m7-t4-compliance-summary.json。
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
rm -f "$RESULT_JSON"

python3 - "$ROOT_DIR" "$RESULT_JSON" <<'PYCODE'
import datetime
import hashlib
import json
import os
import re
import sys

root_dir, output_path = sys.argv[1:3]

required_docs = [
    "docs/compliance-boundary.md",
    "docs/known-issues.md",
    "docs/trial-feedback.md",
    "docs/compatibility-matrix.md",
    "docs/verification/m7-t1-interop.md",
    "docs/verification/m7-t2-stability.md",
    "docs/verification/m7-t3-deployment.md",
    "docs/verification/m7-t4-compliance.md",
]
missing_docs = [path for path in required_docs if not os.path.exists(os.path.join(root_dir, path))]

scan_docs = [
    "README.md",
    "docs/compatibility-matrix.md",
    "docs/known-issues.md",
    "docs/trial-feedback.md",
    "docs/deployment.md",
    "docs/operations.md",
    "docs/troubleshooting.md",
    "docs/verification/m7-t1-interop.md",
    "docs/verification/m7-t2-stability.md",
    "docs/verification/m7-t3-deployment.md",
    "docs/verification/m7-t4-compliance.md",
]
absolute_claim_pattern = re.compile(
    r"HIPAA\s+(?:Compliant|Certified)|(?:已|已获得|通过)\s*HIPAA\s*认证|保证完全匿名化|绝对不存在\s*PHI",
    re.IGNORECASE,
)
absolute_claim_hits = []
for relative in scan_docs:
    path = os.path.join(root_dir, relative)
    if not os.path.exists(path):
        continue
    with open(path, encoding="utf-8") as handle:
        for line_number, line in enumerate(handle, start=1):
            if absolute_claim_pattern.search(line):
                absolute_claim_hits.append({"file": relative, "line": line_number, "text": line.strip()[:160]})

sensitive_key_pattern = re.compile(
    r"(password|secret|connectionstring|api_?key|private_?key|access_?token|refresh_?token|deident_mapping|patientname|patientid)$",
    re.IGNORECASE,
)

evidence_entries = []
sensitive_key_hits = []
artifact_dir = os.path.join(root_dir, "artifacts", "verification")
if os.path.isdir(artifact_dir):
    for name in sorted(os.listdir(artifact_dir)):
        if not (name.startswith("m7-") and name.endswith(".json")):
            continue
        path = os.path.join(artifact_dir, name)
        digest = hashlib.sha256(open(path, "rb").read()).hexdigest()
        relative = os.path.relpath(path, root_dir).replace(os.sep, "/")
        evidence_entries.append({
            "file": relative,
            "sizeBytes": os.path.getsize(path),
            "sha256": digest,
            "dataClass": "synthetic-test-metadata",
        })
        try:
            payload = json.load(open(path, encoding="utf-8"))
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
    "noSensitiveKeysInEvidence": not sensitive_key_hits,
    "evidenceFilesPresent": len(evidence_entries) > 0,
    "complianceBoundaryHasM7Addendum": "M7-T4" in open(os.path.join(root_dir, "docs/compliance-boundary.md"), encoding="utf-8").read(),
}
payload = {
    "suite": "m7-compliance-evidence-summary",
    "generatedAt": datetime.datetime.now(datetime.timezone.utc).astimezone().isoformat(),
    "classification": "de-identified synthetic verification metadata; no real patient data or credentials",
    "note": "合规边界声明列出禁止示例，故措辞扫描范围排除 docs/compliance-boundary.md；该文件存在性与 M7 增补由本检查与文档测试校验。",
    "checks": checks,
    "missingDocs": missing_docs,
    "absoluteClaimHits": absolute_claim_hits,
    "sensitiveKeyHits": sensitive_key_hits,
    "evidenceFiles": evidence_entries,
    "passed": all(checks.values()),
}
with open(output_path, "w", encoding="utf-8") as handle:
    json.dump(payload, handle, ensure_ascii=False, indent=2)
    handle.write("\n")

print(f"[m7-compliance] 文档={checks['requiredDocsPresent']} 措辞={checks['noAbsoluteComplianceClaims']} "
      f"敏感键={checks['noSensitiveKeysInEvidence']} 证据数={len(evidence_entries)} passed={payload['passed']}")
if not payload["passed"]:
    print(json.dumps({k: payload[k] for k in ("missingDocs", "absoluteClaimHits", "sensitiveKeyHits")}, ensure_ascii=False), file=sys.stderr)
    raise SystemExit(1)
PYCODE

echo "[m7-compliance] 已写入 ${RESULT_JSON#$ROOT_DIR/}"
