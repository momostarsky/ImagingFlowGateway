#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$script_dir/../.." && pwd)"
cd "$repo_root"

solution="ImagingFlowGateway.sln"
packages_input=""
nuget_cache="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
output_path="docs/dependency-licenses.md"
check_mode="false"

usage() {
    cat <<'EOF'
Usage: scripts/ci/generate-licenses.sh [options]

Generates docs/dependency-licenses.md from NuGet project dependencies and local
package metadata. Fails when a package has missing/unknown or disallowed license
metadata. Use --check in CI to detect stale license lists.

Options:
  --solution PATH          Solution to scan (default: ImagingFlowGateway.sln)
  --packages-input FILE    Use pre-generated `dotnet list package --include-transitive --format json`
  --nuget-cache PATH       NuGet global packages folder (default: $NUGET_PACKAGES or ~/.nuget/packages)
  --output PATH            Output markdown path (default: docs/dependency-licenses.md)
  --check                  Verify existing output matches generated content instead of writing
  -h, --help               Show this help
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --solution)
            solution="$2"
            shift 2
            ;;
        --packages-input)
            packages_input="$2"
            shift 2
            ;;
        --nuget-cache)
            nuget_cache="$2"
            shift 2
            ;;
        --output)
            output_path="$2"
            shift 2
            ;;
        --check)
            check_mode="true"
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            echo "Unknown argument: $1" >&2
            usage >&2
            exit 2
            ;;
    esac
done

if ! command -v python3 >/dev/null 2>&1; then
    echo "python3 is required to generate the dependency license list." >&2
    exit 2
fi

tmp_dir="$(mktemp -d)"
cleanup() {
    rm -rf "$tmp_dir"
}
trap cleanup EXIT

if [[ -z "$packages_input" ]]; then
    packages_input="$tmp_dir/packages.json"
    if ! dotnet list "$solution" package --include-transitive --format json >"$packages_input" 2>"$tmp_dir/packages.err"; then
        cat "$tmp_dir/packages.err" >&2
        echo "Failed to enumerate NuGet packages." >&2
        exit 2
    fi
fi

python3 - "$packages_input" "$nuget_cache" "$output_path" "$check_mode" <<'PY'
from __future__ import annotations

import glob
import json
import os
import re
import sys
import xml.etree.ElementTree as ElementTree

packages_path, nuget_cache, output_path, check_mode = sys.argv[1:5]


def fail_input(message: str) -> None:
    print(f"Dependency license input error: {message}", file=sys.stderr)
    sys.exit(2)


try:
    with open(packages_path, "r", encoding="utf-8") as handle:
        packages_doc = json.load(handle)
except OSError as exc:
    fail_input(f"cannot read package list '{packages_path}': {exc}")
except json.JSONDecodeError as exc:
    fail_input(f"invalid JSON in package list '{packages_path}': {exc}")

if not isinstance(packages_doc, dict) or not isinstance(packages_doc.get("projects", []), list):
    fail_input(f"package list '{packages_path}' is not a dotnet list package JSON document")

ALLOWED_LICENSES = {
    "MIT",
    "Apache-2.0",
    "MS-PL",
    "PostgreSQL",
    "BSD-2-Clause",
    "BSD-3-Clause",
    "ISC",
    "MPL-2.0",
    "Zlib",
    "Unlicense",
    "CC0-1.0",
    "LGPL-2.1-only",
    "LGPL-2.1-or-later",
    "LGPL-3.0-only",
    "LGPL-3.0-or-later",
}
ALLOWED_EXCEPTIONS = {
    "LLVM-exception",
    "Classpath-exception-2.0",
    "GCC-exception-3.1",
    "Autoconf-exception-3.0",
    "Bison-exception-2.2",
    "OpenSSL-exception",
}
LEGACY_LICENSE_URLS = {
    "http://go.microsoft.com/fwlink/?linkid=329770": "MIT",
    "http://opensource.org/licenses/ms-pl": "MS-PL",
    "https://opensource.org/licenses/ms-pl": "MS-PL",
    "https://github.com/dotnet/standard/blob/master/license.txt": "MIT",
    "https://raw.githubusercontent.com/xunit/xunit/master/license.txt": "Apache-2.0",
}


def validate_expression(expression: str) -> str | None:
    tokens = re.findall(r"[A-Za-z0-9.+-]+|[()]", expression)
    if not tokens:
        return "empty license expression"
    saw_license = False
    expecting_exception = False
    for token in tokens:
        if token in {"(", ")"}:
            continue
        if token in {"AND", "OR"}:
            expecting_exception = False
            continue
        if token == "WITH":
            expecting_exception = True
            continue
        if expecting_exception:
            if token not in ALLOWED_EXCEPTIONS:
                return f"license exception '{token}' is not allowed"
            expecting_exception = False
            continue
        if token not in ALLOWED_LICENSES:
            return f"license identifier '{token}' is not allowed"
        saw_license = True
    if not saw_license:
        return "license expression has no license identifier"
    if expecting_exception:
        return "license expression ends with WITH without an exception"
    return None


def find_nuspec(package_id: str, version: str) -> str | None:
    directory = os.path.join(nuget_cache, package_id.lower(), version.lower())
    preferred = os.path.join(directory, f"{package_id.lower()}.nuspec")
    if os.path.isfile(preferred):
        return preferred
    candidates = sorted(glob.glob(os.path.join(directory, "*.nuspec")))
    return candidates[0] if candidates else None


def read_license_metadata(package_id: str, version: str) -> tuple[str, str, str | None]:
    nuspec = find_nuspec(package_id, version)
    if nuspec is None:
        return (
            "Unknown",
            "missing",
            f"NuGet metadata not found under '{os.path.join(nuget_cache, package_id.lower(), version.lower())}'; run dotnet restore first",
        )
    try:
        root = ElementTree.parse(nuspec).getroot()
    except (OSError, ElementTree.ParseError) as exc:
        return ("Unknown", "missing", f"cannot parse nuspec '{nuspec}': {exc}")

    license_element = None
    license_url = ""
    for element in root.iter():
        local_name = element.tag.rsplit("}", 1)[-1]
        if local_name == "license" and license_element is None:
            license_element = element
        elif local_name == "licenseUrl" and not license_url:
            license_url = (element.text or "").strip()

    if license_element is not None:
        license_type = (license_element.attrib.get("type") or "expression").strip().lower()
        license_value = (license_element.text or "").strip()
        if license_type == "expression" and license_value:
            problem = validate_expression(license_value)
            return (license_value, "expression", problem)
        if license_type == "file":
            return (
                "Unknown",
                f"license-file: {license_value or 'unspecified'}",
                "license metadata uses <license type=\"file\">; register the license text/expression manually",
            )
        if license_value:
            return ("Unknown", f"license({license_type}): {license_value}", "unsupported license metadata type")

    if license_url:
        mapped = LEGACY_LICENSE_URLS.get(license_url.lower())
        if mapped is None:
            return ("Unknown", f"licenseUrl: {license_url}", "unmapped legacy licenseUrl; add an explicit mapping after review")
        problem = validate_expression(mapped)
        return (mapped, f"licenseUrl: {license_url}", problem)

    return ("Unknown", "missing", "nuspec has no <license> or <licenseUrl> metadata")


packages: dict[tuple[str, str], str] = {}
for project in packages_doc.get("projects", []):
    for framework in project.get("frameworks", []) or []:
        for kind in ("topLevelPackages", "transitivePackages"):
            for package in framework.get(kind, []) or []:
                package_id = str(package.get("id", "")).strip()
                raw_version = str(package.get("resolvedVersion") or package.get("requestedVersion") or "").strip()
                version = raw_version.split("/", 1)[0].strip()
                if not package_id or not version or version.startswith("("):
                    continue
                packages[(package_id, version)] = package_id

rows: list[tuple[str, str, str, str]] = []
violations: list[str] = []
for package_id, version in sorted(packages, key=lambda item: (item[0].lower(), item[0], item[1])):
    license_name, source, problem = read_license_metadata(package_id, version)
    rows.append((package_id, version, license_name, source))
    if problem:
        violations.append(f"{package_id} {version}: {problem} ({source})")

if violations:
    for violation in violations:
        print(f"Dependency license policy violation: {violation}", file=sys.stderr)
    sys.exit(1)


def escape_cell(value: str) -> str:
    return value.replace("|", "\\|").replace("\n", " ")


lines = [
    "# 依赖与许可证清单",
    "",
    "本文档由 `scripts/ci/generate-licenses.sh` 基于 NuGet 依赖图（含传递依赖）与本地包元数据自动生成，请勿手工编辑。修改依赖后运行该脚本更新；CI 通过 `--check` 校验清单与当前依赖一致。",
    "",
    f"- 依赖包数量（含传递依赖）：{len(rows)}",
    "- 许可证策略：仅允许宽松/弱 Copyleft 与已登记许可证表达式，拒绝 GPL/AGPL 等强 Copyleft、未知或缺失许可证。",
    "- 说明：`licenseUrl` 来源为包元数据中未提供 SPDX 表达式的旧式许可证链接，已在脚本中按受审映射归一；新出现的未映射链接将被门禁拒绝。",
    "",
    "| Package | Version | License | License Source |",
    "| --- | --- | --- | --- |",
]
for package_id, version, license_name, source in rows:
    lines.append(
        f"| {escape_cell(package_id)} | {escape_cell(version)} | {escape_cell(license_name)} | {escape_cell(source)} |"
    )
content = "\n".join(lines) + "\n"

if check_mode == "true":
    try:
        with open(output_path, "r", encoding="utf-8") as handle:
            existing = handle.read()
    except OSError as exc:
        print(f"Dependency license list is missing ({output_path}): {exc}", file=sys.stderr)
        sys.exit(1)
    if existing != content:
        print(
            f"Dependency license list '{output_path}' is out of date; run `bash scripts/ci/generate-licenses.sh` and commit the result.",
            file=sys.stderr,
        )
        sys.exit(1)
    print(f"Dependency license list is up to date ({len(rows)} packages).")
else:
    parent = os.path.dirname(os.path.abspath(output_path))
    os.makedirs(parent, exist_ok=True)
    with open(output_path, "w", encoding="utf-8") as handle:
        handle.write(content)
    print(f"Wrote {output_path} ({len(rows)} packages).")
PY
