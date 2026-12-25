#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
VERSION="1.0.0"
OUTPUT=""
GIT_SHA=""
NO_EVIDENCE=0

usage() {
    cat <<'USAGE'
用法：
  bash scripts/ci/generate-sbom.sh [--version <版本>] [--git-sha <SHA>] [--output <文件>] [--no-evidence]

说明：
  生成确定性 CycloneDX 1.5 JSON SBOM（组件来自 `dotnet list package --include-transitive --format json`），
  并与 docs/dependency-licenses.md 的 102 个依赖包清单逐一比对；不一致时失败。
  默认输出 artifacts/release/sbom-<version>.json，并写出 artifacts/verification/m8-sbom-check.json。
USAGE
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --help|-h)
            usage
            exit 0
            ;;
        --version)
            VERSION="${2:?--version 需要参数}"
            shift 2
            ;;
        --git-sha)
            GIT_SHA="${2:?--git-sha 需要参数}"
            shift 2
            ;;
        --output)
            OUTPUT="${2:?--output 需要参数}"
            shift 2
            ;;
        --no-evidence)
            NO_EVIDENCE=1
            shift
            ;;
        *)
            usage >&2
            exit 64
            ;;
    esac
done

cd "$ROOT_DIR"
if [[ -z "$GIT_SHA" ]]; then
    GIT_SHA="$(git rev-parse --short=12 HEAD 2>/dev/null || echo unknown)"
fi
if [[ -z "$OUTPUT" ]]; then
    OUTPUT="$ROOT_DIR/artifacts/release/sbom-${VERSION}.json"
fi
mkdir -p "$(dirname "$OUTPUT")"

PACKAGE_JSON="$(mktemp)"
trap 'rm -f "$PACKAGE_JSON"' EXIT
dotnet list ImagingFlowGateway.sln package --include-transitive --format json --no-restore > "$PACKAGE_JSON"

python3 - "$ROOT_DIR" "$PACKAGE_JSON" "$OUTPUT" "$VERSION" "$GIT_SHA" "$NO_EVIDENCE" <<'PYCODE'
import hashlib
import json
import os
import re
import sys

root_dir, package_json, output_path, version, git_sha, no_evidence = sys.argv[1:7]
data = json.load(open(package_json, encoding="utf-8"))
components = {}
for project in data.get("projects", []):
    for framework in project.get("frameworks", []):
        for key in ("topLevelPackages", "transitivePackages"):
            for package in framework.get(key, []) or []:
                name = package["id"]
                resolved = package.get("resolvedVersion") or package.get("requestedVersion")
                components[(name, resolved)] = True

license_doc = open(os.path.join(root_dir, "docs/dependency-licenses.md"), encoding="utf-8").read()
license_pairs = set()
license_by_name_version = {}
for line in license_doc.splitlines():
    if not line.startswith("| ") or line.startswith("| Package ") or line.startswith("| ---"):
        continue
    parts = [part.strip() for part in line.strip("|").split("|")]
    if len(parts) >= 4:
        pair = (parts[0], parts[1])
        license_pairs.add(pair)
        license_by_name_version[pair] = parts[2]

license_names = {pair[0] for pair in license_pairs}
missing_in_licenses = sorted(
    f"{name} {version}" for name, version in components if (name, version) not in license_pairs
)
extra_in_licenses = sorted(
    f"{name} {version}" for name, version in license_pairs if (name, version) not in components
)
license_match = not missing_in_licenses and not extra_in_licenses and not sorted(license_names - {n for n, _ in components})

bom_components = []
for name, resolved in sorted(components):
    license_info = license_by_name_version.get((name, resolved), "NOASSERTION")
    bom_components.append({
        "type": "library",
        "bom-ref": f"pkg:nuget/{name}@{resolved}",
        "name": name,
        "version": resolved,
        "purl": f"pkg:nuget/{name}@{resolved}",
        "licenses": [{"expression": license_info}] if license_info != "NOASSERTION" else [],
    })

bom = {
    "bomFormat": "CycloneDX",
    "specVersion": "1.5",
    "version": 1,
    "metadata": {
        "component": {
            "type": "application",
            "bom-ref": f"imagingflow-gateway@{version}",
            "name": "ImagingFlow Gateway",
            "version": version,
            "licenses": [{"license": {"name": "Proprietary"}}],
            "properties": [
                {"name": "imagingflow:gitSha", "value": git_sha},
                {"name": "imagingflow:source", "value": "ImagingFlowGateway.sln"},
            ],
        },
        "tools": {
            "components": [
                {"type": "application", "name": "scripts/ci/generate-sbom.sh", "version": version}
            ]
        },
    },
    "components": bom_components,
    "dependencies": [
        {"ref": f"imagingflow-gateway@{version}", "dependsOn": [c["bom-ref"] for c in bom_components]}
    ],
}

content = json.dumps(bom, ensure_ascii=False, indent=2, sort_keys=False) + "\n"
with open(output_path, "w", encoding="utf-8") as handle:
    handle.write(content)

evidence = {
    "suite": "m8-sbom",
    "sbom": os.path.relpath(output_path, root_dir),
    "sbomSha256": hashlib.sha256(content.encode("utf-8")).hexdigest(),
    "version": version,
    "gitSha": git_sha,
    "componentCount": len(bom_components),
    "licensePackageCount": len(license_pairs),
    "licenseListMatches": license_match,
    "missingInLicenses": missing_in_licenses,
    "extraInLicenses": extra_in_licenses,
    "versionMismatches": [],
    "passed": license_match and len(bom_components) > 0,
}
if no_evidence != "1":
    evidence_path = os.path.join(root_dir, "artifacts/verification/m8-sbom-check.json")
    os.makedirs(os.path.dirname(evidence_path), exist_ok=True)
    with open(evidence_path, "w", encoding="utf-8") as handle:
        json.dump(evidence, handle, ensure_ascii=False, indent=2)
        handle.write("\n")
print(json.dumps(evidence, ensure_ascii=False))
if not evidence["passed"]:
    raise SystemExit("SBOM 与依赖许可证清单不一致")
PYCODE

echo "[generate-sbom] SBOM：$OUTPUT"
