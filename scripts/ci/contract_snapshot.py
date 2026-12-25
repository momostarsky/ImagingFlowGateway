#!/usr/bin/env python3
"""M8-T1 契约快照生成与比对（错误码、审计动作、端点、配置键）。

默认只做比对；`--update` 会重写 contracts/ 下的基线快照（必须同时更新
docs/api-changelog.md 并经过评审）。变更未声明时 CI 失败。
"""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
from pathlib import Path

SNAPSHOT_FILES = {
    "error-codes": "error-codes.snapshot.txt",
    "audit-actions": "audit-actions.snapshot.txt",
    "endpoints": "endpoints.snapshot.txt",
    "config-keys": "config-keys.snapshot.txt",
}

CLASS_BLOCK_RE = re.compile(
    r"(?:public\s+)?(?:static\s+|sealed\s+|partial\s+)*class\s+(\w+)")
CONST_RE = re.compile(r'public\s+const\s+string\s+(\w+)\s*=\s*"([^"]+)"\s*;')
MAP_RE = re.compile(r'Map(Get|Post|Put|Delete|Patch)\("([^"]+)"')
ROUTE_CONST_RE = re.compile(r'const\s+string\s+(\w*Path\w*)\s*=\s*"([^"]+)"')
AUDIT_LITERAL_RE = re.compile(r'(AuditAction|Action)\s*=\s*"([A-Z0-9_]+)"')
SECTION_RE = re.compile(r'public\s+const\s+string\s+SectionName\s*=\s*"([^"]+)"')
PROPERTY_RE = re.compile(
    r"public\s+(?!const\b)([^\n=;]+?)\s+(\w+)\s*\{\s*get;\s*set;\s*\}")

CODE_CLASS_SUFFIXES = ("ErrorCodes", "FailureCodes", "ReasonCodes")
AUDIT_CLASS_SUFFIX = "AuditActions"


def iter_cs_files(repo_root: Path) -> list[Path]:
    src = repo_root / "src"
    result: list[Path] = []
    for path in src.rglob("*.cs"):
        parts = set(path.parts)
        if "obj" in parts or "bin" in parts:
            continue
        result.append(path)
    return sorted(result, key=lambda p: p.as_posix())


def extract_class_body(text: str, open_brace_index: int) -> str:
    depth = 0
    index = open_brace_index
    length = len(text)
    while index < length:
        char = text[index]
        nxt = text[index + 1] if index + 1 < length else ""
        if char == "/" and nxt == "/":
            newline = text.find("\n", index + 2)
            index = length if newline < 0 else newline + 1
            continue
        if char == "/" and nxt == "*":
            end = text.find("*/", index + 2)
            index = length if end < 0 else end + 2
            continue
        if char == '"':
            verbatim = index > 0 and text[index - 1] == "@"
            index += 1
            while index < length:
                if not verbatim and text[index] == "\\":
                    index += 2
                    continue
                if text[index] == '"':
                    if verbatim and index + 1 < length and text[index + 1] == '"':
                        index += 2
                        continue
                    index += 1
                    break
                index += 1
            continue
        if char == "'":
            index += 1
            while index < length:
                if text[index] == "\\":
                    index += 2
                    continue
                if text[index] == "'":
                    index += 1
                    break
                index += 1
            continue
        if char == "{":
            depth += 1
        elif char == "}":
            depth -= 1
            if depth == 0:
                return text[open_brace_index + 1:index]
        index += 1
    raise ValueError("Unbalanced class braces in source file")


def iter_class_blocks(text: str):
    for match in CLASS_BLOCK_RE.finditer(text):
        open_brace = text.find("{", match.end())
        if open_brace < 0:
            continue
        previous = text[match.end():open_brace]
        if ";" in previous:
            continue
        yield match.group(1), extract_class_body(text, open_brace)


def build_error_codes(files: list[Path]) -> list[str]:
    entries: set[str] = set()
    for path in files:
        text = path.read_text(encoding="utf-8")
        for name, body in iter_class_blocks(text):
            if not name.endswith(CODE_CLASS_SUFFIXES):
                continue
            for const_name, value in CONST_RE.findall(body):
                entries.add(f"{name}.{const_name} = {value}")
    return sorted(entries)


def build_audit_actions(files: list[Path]) -> list[str]:
    entries: set[str] = set()
    for path in files:
        text = path.read_text(encoding="utf-8")
        for name, body in iter_class_blocks(text):
            if not name.endswith(AUDIT_CLASS_SUFFIX):
                continue
            for const_name, value in CONST_RE.findall(body):
                if const_name in {"Actor", "Resource"}:
                    continue
                entries.add(f"{name}.{const_name} = {value}")
        for field, value in AUDIT_LITERAL_RE.findall(text):
            entries.add(f"literal.{field} = {value}")
    return sorted(entries)


def build_endpoints(files: list[Path]) -> list[str]:
    entries: set[str] = set()
    for path in files:
        text = path.read_text(encoding="utf-8")
        for method, route in MAP_RE.findall(text):
            entries.add(f"{method.upper()} {route}")
        for _, route in ROUTE_CONST_RE.findall(text):
            if route.startswith(("/api/", "/health/", "/login", "/logout", "/openapi")):
                entries.add(f"ROUTE {route}")
    return sorted(entries)


def parse_config_classes(files: list[Path]):
    classes: dict[str, tuple[str | None, list[tuple[str, str]]]] = {}
    for path in files:
        text = path.read_text(encoding="utf-8")
        for name, body in iter_class_blocks(text):
            if not name.endswith("Options"):
                continue
            section_match = SECTION_RE.search(body)
            section = section_match.group(1) if section_match else None
            properties: list[tuple[str, str]] = []
            for raw_type, prop_name in PROPERTY_RE.findall(body):
                prop_type = " ".join(raw_type.split())
                properties.append((prop_name, prop_type))
            classes[name] = (section, properties)
    return classes


def build_config_keys(files: list[Path]) -> list[str]:
    classes = parse_config_classes(files)
    entries: set[str] = set()

    def expand(class_name: str, prefix: str, seen: tuple[str, ...]):
        if class_name in seen or class_name not in classes:
            return
        _, properties = classes[class_name]
        for prop_name, prop_type in properties:
            key = f"{prefix}:{prop_name}"
            simple_type = prop_type.rstrip("?").replace("IList<", "").replace("List<", "")
            simple_type = simple_type.split("<")[0].strip()
            entries.add(f"{key} = {prop_type}")
            if simple_type in classes:
                expand(simple_type, key, (*seen, class_name))

    for class_name in sorted(classes):
        section, _ = classes[class_name]
        if section is None:
            continue
        expand(class_name, section, ())
    return sorted(entries)


def build_snapshots(repo_root: Path) -> dict[str, list[str]]:
    files = iter_cs_files(repo_root)
    return {
        "error-codes": build_error_codes(files),
        "audit-actions": build_audit_actions(files),
        "endpoints": build_endpoints(files),
        "config-keys": build_config_keys(files),
    }


def sha256_text(text: str) -> str:
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo-root", default=".")
    parser.add_argument("--update", action="store_true")
    parser.add_argument("--evidence", default="")
    parser.add_argument("--no-evidence", action="store_true")
    args = parser.parse_args()

    repo_root = Path(args.repo_root).resolve()
    contracts_dir = repo_root / "contracts"
    contracts_dir.mkdir(parents=True, exist_ok=True)

    snapshots = build_snapshots(repo_root)
    mismatches: list[str] = []
    file_status: dict[str, dict[str, object]] = {}

    for key, filename in SNAPSHOT_FILES.items():
        content = "\n".join(snapshots[key]) + "\n"
        target = contracts_dir / filename
        if args.update:
            target.write_text(content, encoding="utf-8")
            changed = True
        else:
            existing = target.read_text(encoding="utf-8") if target.exists() else ""
            changed = existing != content
            if not target.exists():
                mismatches.append(f"缺少契约快照 {filename}")
            elif changed:
                mismatches.append(f"契约快照不一致 {filename}")
        file_status[key] = {
            "file": f"contracts/{filename}",
            "entries": len(snapshots[key]),
            "sha256": sha256_text(content),
            "matched": not changed,
        }

    openapi_snapshot = contracts_dir / "openapi-v1.snapshot.json"
    openapi_hash = (
        hashlib.sha256(openapi_snapshot.read_bytes()).hexdigest()
        if openapi_snapshot.exists()
        else None
    )

    result = {
        "task": "M8-T1 contract freeze",
        "mode": "update" if args.update else "check",
        "passed": not mismatches,
        "snapshots": file_status,
        "openapiSnapshot": {
            "file": "contracts/openapi-v1.snapshot.json",
            "present": openapi_snapshot.exists(),
            "sha256": openapi_hash,
            "verifiedBy": "tests/IntegrationTests/Api/ApiContractSnapshotIntegrationTests.cs",
        },
        "mismatches": mismatches,
    }

    evidence_path = args.evidence
    if not evidence_path and not args.no_evidence:
        evidence_path = str(repo_root / "artifacts" / "verification" / "m8-contracts-check.json")
    if evidence_path:
        path = Path(evidence_path)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    if mismatches:
        print("契约快照比对失败：")
        for item in mismatches:
            print(f"  - {item}")
        print("请更新 docs/api-changelog.md 后执行 bash scripts/ci/check-contracts.sh --update 并评审差异。")
        return 1

    if not openapi_snapshot.exists():
        print("警告：contracts/openapi-v1.snapshot.json 尚未生成（运行集成测试 ApiContractSnapshotIntegrationTests 并设置 UPDATE_CONTRACT_SNAPSHOT=1）。")
    print(
        "契约快照比对通过："
        + ", ".join(f"{key}={status['entries']}" for key, status in file_status.items())
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
