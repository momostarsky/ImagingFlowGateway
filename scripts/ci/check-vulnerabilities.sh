#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$script_dir/../.." && pwd)"
cd "$repo_root"

solution="ImagingFlowGateway.sln"
risk_file="docs/security-risks.md"
output_dir="artifacts/security"
today="$(date -u +%F)"
vulnerable_input=""
deprecated_input=""

usage() {
    cat <<'EOF'
Usage: scripts/ci/check-vulnerabilities.sh [options]

Runs NuGet vulnerability (including transitive) and deprecation scans, applies
policy from docs/security-risks.md, and writes reports under artifacts/security.

Options:
  --solution PATH            Solution to scan (default: ImagingFlowGateway.sln)
  --risk-file PATH           Markdown risk register (default: docs/security-risks.md)
  --output-dir PATH          Report directory (default: artifacts/security)
  --today YYYY-MM-DD         Evaluation date for waiver deadlines (default: UTC today)
  --vulnerable-input FILE    Use pre-generated `dotnet list package --vulnerable --format json`
  --deprecated-input FILE    Use pre-generated `dotnet list package --deprecated --format json`
  -h, --help                 Show this help
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --solution)
            solution="$2"
            shift 2
            ;;
        --risk-file)
            risk_file="$2"
            shift 2
            ;;
        --output-dir)
            output_dir="$2"
            shift 2
            ;;
        --today)
            today="$2"
            shift 2
            ;;
        --vulnerable-input)
            vulnerable_input="$2"
            shift 2
            ;;
        --deprecated-input)
            deprecated_input="$2"
            shift 2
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
    echo "python3 is required to evaluate security baseline reports." >&2
    exit 2
fi

tmp_dir="$(mktemp -d)"
cleanup() {
    rm -rf "$tmp_dir"
}
trap cleanup EXIT

if [[ -z "$vulnerable_input" ]]; then
    vulnerable_input="$tmp_dir/vulnerable.json"
    if ! dotnet list "$solution" package --vulnerable --include-transitive --format json >"$vulnerable_input" 2>"$tmp_dir/vulnerable.err"; then
        cat "$tmp_dir/vulnerable.err" >&2
        echo "Failed to run NuGet vulnerability scan." >&2
        exit 2
    fi
fi

if [[ -z "$deprecated_input" ]]; then
    deprecated_input="$tmp_dir/deprecated.json"
    if ! dotnet list "$solution" package --deprecated --format json >"$deprecated_input" 2>"$tmp_dir/deprecated.err"; then
        cat "$tmp_dir/deprecated.err" >&2
        echo "Failed to run NuGet deprecation scan." >&2
        exit 2
    fi
fi

python3 - "$vulnerable_input" "$deprecated_input" "$risk_file" "$output_dir" "$today" <<'PY'
from __future__ import annotations

import datetime
import fnmatch
import json
import os
import re
import sys

vulnerable_path, deprecated_path, risk_path, output_dir, today_text = sys.argv[1:6]


def fail_input(message: str) -> None:
    print(f"Security baseline input error: {message}", file=sys.stderr)
    sys.exit(2)


try:
    today = datetime.date.fromisoformat(today_text)
except ValueError as exc:
    fail_input(f"invalid --today value '{today_text}': {exc}")


def load_json(path: str, label: str) -> dict:
    try:
        with open(path, "r", encoding="utf-8") as handle:
            data = json.load(handle)
    except OSError as exc:
        fail_input(f"cannot read {label} report '{path}': {exc}")
    except json.JSONDecodeError as exc:
        fail_input(f"invalid JSON in {label} report '{path}': {exc}")
    if not isinstance(data, dict) or not isinstance(data.get("projects", []), list):
        fail_input(f"{label} report '{path}' is not a dotnet list package JSON document")
    return data


def display_project(raw_path: str) -> str:
    raw_path = (raw_path or "").strip()
    if not raw_path:
        return "unknown-project"
    try:
        relative = os.path.relpath(raw_path, os.getcwd())
    except ValueError:
        relative = raw_path
    if relative.startswith(".."):
        relative = os.path.basename(raw_path)
    return relative.replace(os.sep, "/")


def normalize_severity(raw: object) -> tuple[str, str]:
    value = str(raw or "").strip()
    key = value.lower()
    mapping = {
        "critical": "Critical",
        "high": "High",
        "moderate": "Moderate",
        "low": "Low",
    }
    if key in mapping:
        return key, mapping[key]
    return "unknown", value or "Unknown"


def parse_risk_register(path: str) -> list[dict]:
    try:
        with open(path, "r", encoding="utf-8") as handle:
            text = handle.read()
    except OSError as exc:
        fail_input(f"cannot read risk register '{path}': {exc}")

    marker = re.search(
        r"<!--\s*security-risks:dispositions:begin\s*-->(.*?)<!--\s*security-risks:dispositions:end\s*-->",
        text,
        re.DOTALL,
    )
    if marker is None:
        fail_input(
            f"risk register '{path}' must contain a dispositions table between "
            "<!-- security-risks:dispositions:begin --> and <!-- security-risks:dispositions:end -->"
        )

    waivers: list[dict] = []
    for raw_line in marker.group(1).splitlines():
        line = raw_line.strip()
        if not line.startswith("|"):
            continue
        cells = [cell.strip() for cell in line.strip("|").split("|")]
        if not cells or all(re.fullmatch(r":?-{3,}:?", cell) for cell in cells if cell):
            continue
        if cells[0].lower() in {"type", "类型"}:
            continue
        if len(cells) != 6:
            fail_input(
                f"invalid disposition row (expected 6 columns: Type | Package | Advisory | Disposition | Owner | Deadline): {line}"
            )
        waiver_type, package, advisory, disposition, owner, deadline_text = cells
        waiver_type = waiver_type.lower()
        if waiver_type not in {"vulnerability", "deprecated"}:
            fail_input(f"invalid disposition type '{waiver_type}' in row: {line}")
        if not package or not advisory or not disposition or not owner:
            fail_input(f"disposition row has empty required cell: {line}")
        try:
            deadline = datetime.date.fromisoformat(deadline_text)
        except ValueError:
            fail_input(f"invalid disposition deadline '{deadline_text}' (expected YYYY-MM-DD): {line}")
        waivers.append(
            {
                "type": waiver_type,
                "package": package,
                "advisory": advisory,
                "disposition": disposition,
                "owner": owner,
                "deadline": deadline,
            }
        )
    return waivers


def waiver_matches(waiver: dict, waiver_type: str, package: str, advisory: str) -> bool:
    if waiver["type"] != waiver_type:
        return False
    if not fnmatch.fnmatchcase(package.lower(), waiver["package"].lower()):
        return False
    expected = waiver["advisory"].strip().lower()
    if expected in {"*", "any"}:
        return True
    actual = (advisory or "").strip().lower()
    if not actual:
        return False
    tail = actual.rstrip("/").split("/")[-1]
    return (
        expected == actual
        or expected == tail
        or fnmatch.fnmatchcase(actual, expected)
        or fnmatch.fnmatchcase(tail, expected)
    )


def select_waiver(waivers: list[dict], waiver_type: str, package: str, advisory: str) -> tuple[dict | None, dict | None]:
    matching = [entry for entry in waivers if waiver_matches(entry, waiver_type, package, advisory)]
    active = [entry for entry in matching if entry["deadline"] >= today]
    if active:
        return active[0], None
    if matching:
        return None, sorted(matching, key=lambda entry: entry["deadline"])[-1]
    return None, None


waivers = parse_risk_register(risk_path)
vulnerable_doc = load_json(vulnerable_path, "vulnerability")
deprecated_doc = load_json(deprecated_path, "deprecation")

projects_scanned = len({display_project(project.get("path", "")) for project in vulnerable_doc.get("projects", [])})

vulnerability_entries: dict[tuple[str, str, str, str], dict] = {}
for project in vulnerable_doc.get("projects", []):
    project_name = display_project(project.get("path", ""))
    for framework in project.get("frameworks", []) or []:
        for kind in ("topLevelPackages", "transitivePackages"):
            for package in framework.get(kind, []) or []:
                for vulnerability in package.get("vulnerabilities", []) or []:
                    package_id = str(package.get("id", "")).strip()
                    version = str(package.get("resolvedVersion") or package.get("requestedVersion") or "").strip()
                    severity_key, severity_label = normalize_severity(vulnerability.get("severity"))
                    advisory = str(
                        vulnerability.get("advisoryurl")
                        or vulnerability.get("advisoryUrl")
                        or vulnerability.get("advisory")
                        or ""
                    ).strip()
                    key = (package_id, version, severity_key, advisory)
                    entry = vulnerability_entries.setdefault(
                        key,
                        {
                            "package": package_id,
                            "version": version,
                            "severity": severity_label,
                            "severityKey": severity_key,
                            "advisory": advisory,
                            "projects": set(),
                        },
                    )
                    entry["projects"].add(project_name)

deprecated_entries: dict[tuple[str, str, str, str], dict] = {}
for project in deprecated_doc.get("projects", []):
    project_name = display_project(project.get("path", ""))
    for framework in project.get("frameworks", []) or []:
        for kind in ("topLevelPackages", "transitivePackages"):
            for package in framework.get(kind, []) or []:
                reasons = package.get("deprecationReasons") or []
                if not reasons:
                    continue
                package_id = str(package.get("id", "")).strip()
                version = str(package.get("resolvedVersion") or package.get("requestedVersion") or "").strip()
                reason_text = ", ".join(str(reason) for reason in reasons)
                alternative = package.get("alternativePackage") or {}
                alternative_id = str(alternative.get("id", "")).strip()
                alternative_range = str(alternative.get("versionRange", "")).strip()
                alternative_text = " ".join(part for part in (alternative_id, alternative_range) if part)
                key = (package_id, version, reason_text, alternative_text)
                entry = deprecated_entries.setdefault(
                    key,
                    {
                        "package": package_id,
                        "version": version,
                        "reasons": reason_text,
                        "alternative": alternative_text,
                        "projects": set(),
                    },
                )
                entry["projects"].add(project_name)

violations: list[dict] = []
warnings: list[dict] = []
vulnerability_findings: list[dict] = []
deprecated_findings: list[dict] = []

for entry in sorted(
    vulnerability_entries.values(),
    key=lambda item: (item["package"].lower(), item["version"], item["severityKey"], item["advisory"]),
):
    active_waiver, expired_waiver = select_waiver(waivers, "vulnerability", entry["package"], entry["advisory"])
    blocking = entry["severityKey"] not in {"low", "moderate"}
    finding = {
        "package": entry["package"],
        "version": entry["version"],
        "severity": entry["severity"],
        "advisory": entry["advisory"],
        "projects": sorted(entry["projects"]),
    }
    if not blocking:
        finding["status"] = "warning"
        warnings.append({**finding, "kind": "vulnerability"})
    elif active_waiver is not None:
        finding["status"] = "waived"
        finding["waiver"] = {
            "advisory": active_waiver["advisory"],
            "disposition": active_waiver["disposition"],
            "owner": active_waiver["owner"],
            "deadline": active_waiver["deadline"].isoformat(),
        }
    else:
        finding["status"] = "violation"
        reason = (
            f"waiver expired on {expired_waiver['deadline'].isoformat()}"
            if expired_waiver is not None
            else "no active disposition in security risk register"
        )
        violations.append(
            {
                "kind": "vulnerability",
                "package": entry["package"],
                "version": entry["version"],
                "severity": entry["severity"],
                "advisory": entry["advisory"],
                "reason": reason,
                "projects": sorted(entry["projects"]),
            }
        )
    vulnerability_findings.append(finding)

for entry in sorted(
    deprecated_entries.values(),
    key=lambda item: (item["package"].lower(), item["version"], item["reasons"], item["alternative"]),
):
    active_waiver, expired_waiver = select_waiver(waivers, "deprecated", entry["package"], entry["reasons"])
    finding = {
        "package": entry["package"],
        "version": entry["version"],
        "reasons": entry["reasons"],
        "alternative": entry["alternative"],
        "projects": sorted(entry["projects"]),
    }
    if active_waiver is not None:
        finding["status"] = "waived"
        finding["waiver"] = {
            "advisory": active_waiver["advisory"],
            "disposition": active_waiver["disposition"],
            "owner": active_waiver["owner"],
            "deadline": active_waiver["deadline"].isoformat(),
        }
    else:
        finding["status"] = "violation"
        reason = (
            f"waiver expired on {expired_waiver['deadline'].isoformat()}"
            if expired_waiver is not None
            else "no active disposition in security risk register"
        )
        violations.append(
            {
                "kind": "deprecated",
                "package": entry["package"],
                "version": entry["version"],
                "severity": entry["reasons"],
                "advisory": entry["reasons"],
                "reason": reason,
                "projects": sorted(entry["projects"]),
            }
        )
    deprecated_findings.append(finding)

waived_count = sum(1 for item in vulnerability_findings + deprecated_findings if item["status"] == "waived")
summary = {
    "projectsScanned": projects_scanned,
    "vulnerabilityFindings": len(vulnerability_findings),
    "deprecatedPackages": len(deprecated_findings),
    "waived": waived_count,
    "warnings": len(warnings),
    "violations": len(violations),
}

generated_at = datetime.datetime.now(datetime.timezone.utc).isoformat()
combined = {
    "generatedAt": generated_at,
    "evaluationDate": today.isoformat(),
    "policy": {
        "blockedVulnerabilitySeverities": ["high", "critical", "unknown"],
        "deprecatedBlocking": True,
        "riskRegister": risk_path,
    },
    "summary": summary,
    "vulnerabilities": vulnerability_findings,
    "deprecatedPackages": deprecated_findings,
    "warnings": warnings,
    "violations": violations,
}
vulnerability_report = {
    "generatedAt": generated_at,
    "evaluationDate": today.isoformat(),
    "summary": {
        "projectsScanned": projects_scanned,
        "findings": len(vulnerability_findings),
        "warnings": len(warnings),
        "violations": sum(1 for item in violations if item["kind"] == "vulnerability"),
    },
    "findings": vulnerability_findings,
    "violations": [item for item in violations if item["kind"] == "vulnerability"],
}
deprecation_report = {
    "generatedAt": generated_at,
    "evaluationDate": today.isoformat(),
    "summary": {
        "projectsScanned": len({display_project(project.get("path", "")) for project in deprecated_doc.get("projects", [])}),
        "deprecatedPackages": len(deprecated_findings),
        "violations": sum(1 for item in violations if item["kind"] == "deprecated"),
    },
    "findings": deprecated_findings,
    "violations": [item for item in violations if item["kind"] == "deprecated"],
}

os.makedirs(output_dir, exist_ok=True)


def write_json(name: str, payload: dict) -> None:
    with open(os.path.join(output_dir, name), "w", encoding="utf-8") as handle:
        json.dump(payload, handle, ensure_ascii=False, indent=2)
        handle.write("\n")


write_json("security-baseline-report.json", combined)
write_json("vulnerability-report.json", vulnerability_report)
write_json("deprecation-report.json", deprecation_report)

lines = [
    "# Security baseline report",
    "",
    f"- Evaluation date: {today.isoformat()}",
    f"- Projects scanned: {summary['projectsScanned']}",
    f"- Vulnerability findings: {summary['vulnerabilityFindings']}",
    f"- Deprecated packages: {summary['deprecatedPackages']}",
    f"- Waived findings: {summary['waived']}",
    f"- Warnings: {summary['warnings']}",
    f"- Violations: {summary['violations']}",
    "",
    "## Violations",
    "",
]
if violations:
    lines += ["| Kind | Package | Version | Detail | Reason |", "| --- | --- | --- | --- | --- |"]
    for item in violations:
        detail = item.get("advisory") or item.get("severity") or ""
        lines.append(
            f"| {item['kind']} | {item['package']} | {item['version']} | {detail} | {item['reason']} |"
        )
else:
    lines.append("None.")
lines += ["", "## Waived findings", ""]
waived_items = [item for item in vulnerability_findings + deprecated_findings if item["status"] == "waived"]
if waived_items:
    lines += ["| Kind | Package | Version | Detail | Owner | Deadline |", "| --- | --- | --- | --- | --- | --- |"]
    for item in waived_items:
        detail = item.get("advisory") or item.get("reasons") or item.get("severity") or ""
        waiver = item["waiver"]
        lines.append(
            f"| {'vulnerability' if 'advisory' in item else 'deprecated'} | {item['package']} | {item['version']} | {detail} | {waiver['owner']} | {waiver['deadline']} |"
        )
else:
    lines.append("None.")
with open(os.path.join(output_dir, "security-baseline-summary.md"), "w", encoding="utf-8") as handle:
    handle.write("\n".join(lines) + "\n")

print(
    "Security baseline: "
    f"projects={summary['projectsScanned']} vulnerabilityFindings={summary['vulnerabilityFindings']} "
    f"deprecatedPackages={summary['deprecatedPackages']} waived={summary['waived']} "
    f"warnings={summary['warnings']} violations={summary['violations']}"
)
print(f"Reports written to {output_dir}")
if violations:
    for item in violations:
        print(
            f"Security baseline violation [{item['kind']}] {item['package']} {item['version']}: "
            f"{item.get('advisory') or item.get('severity') or ''} ({item['reason']})",
            file=sys.stderr,
        )
    sys.exit(1)
PY
