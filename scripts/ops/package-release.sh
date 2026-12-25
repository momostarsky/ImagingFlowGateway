#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
CONFIGURATION="Release"
VERSION="0.9.0-m7-candidate"
OUTPUT_DIR="$ROOT_DIR/artifacts/deployment"

usage() {
    cat <<'USAGE'
用法：
  bash scripts/ops/package-release.sh [--version <版本>] [--output-dir <目录>]
  bash scripts/ops/package-release.sh --help

说明：
  发布 ApiHost/WorkerHost 并打包为候选部署包（tar.gz），供目标主机离线/受控部署与试用。
  包内容：api/、worker/ 发布程序集、deployment/、docker-compose.yml、.env.example、
  scripts/ops/、部署/运维/排障/合规边界文档、README/LICENSE/SECURITY 及 manifest.json（含 SHA-256）。
  同时写出 artifacts/verification/m7-t3-candidate-package.json 证据（包路径、大小、SHA-256、条目数）。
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
        --output-dir)
            OUTPUT_DIR="${2:?--output-dir 需要参数}"
            shift 2
            ;;
        *)
            usage >&2
            exit 64
            ;;
    esac
done

cd "$ROOT_DIR"
mkdir -p "$OUTPUT_DIR"

STAGE_DIR="$(mktemp -d)"
trap 'rm -rf "$STAGE_DIR"' EXIT

echo "[package-release] 发布 ApiHost / WorkerHost（$CONFIGURATION）..."
dotnet publish src/ImagingFlow.Gateway.ApiHost/ImagingFlow.Gateway.ApiHost.csproj \
    -c "$CONFIGURATION" --no-restore --nologo -o "$STAGE_DIR/api" /p:UseAppHost=false
dotnet publish src/ImagingFlow.Gateway.WorkerHost/ImagingFlow.Gateway.WorkerHost.csproj \
    -c "$CONFIGURATION" --no-restore --nologo -o "$STAGE_DIR/worker" /p:UseAppHost=false

mkdir -p "$STAGE_DIR/deployment" "$STAGE_DIR/scripts/ops" "$STAGE_DIR/docs"
cp -R deployment/docker deployment/systemd "$STAGE_DIR/deployment/"
cp docker-compose.yml .env.example README.md LICENSE SECURITY.md "$STAGE_DIR/"
cp scripts/ops/*.sh "$STAGE_DIR/scripts/ops/"
chmod +x "$STAGE_DIR/scripts/ops/"*.sh
for doc in deployment.md operations.md troubleshooting.md compliance-boundary.md compatibility-matrix.md known-issues.md; do
    cp "docs/$doc" "$STAGE_DIR/docs/$doc"
done

python3 - "$STAGE_DIR" "$VERSION" <<'PYCODE'
import hashlib
import json
import os
import sys

stage_dir, version = sys.argv[1:3]
entries = []
for root, _, files in os.walk(stage_dir):
    for name in sorted(files):
        path = os.path.join(root, name)
        relative = os.path.relpath(path, stage_dir)
        if relative == "manifest.json":
            continue
        digest = hashlib.sha256()
        with open(path, "rb") as handle:
            for chunk in iter(lambda: handle.read(1024 * 1024), b""):
                digest.update(chunk)
        entries.append({"path": relative.replace(os.sep, "/"), "sizeBytes": os.path.getsize(path), "sha256": digest.hexdigest()})
entries.sort(key=lambda item: item["path"])
manifest = {
    "format": "imagingflow.candidate-package.v1",
    "version": version,
    "entries": entries,
    "entryCount": len(entries),
}
with open(os.path.join(stage_dir, "manifest.json"), "w", encoding="utf-8") as handle:
    json.dump(manifest, handle, ensure_ascii=False, indent=2)
    handle.write("\n")
PYCODE

PACKAGE_NAME="imagingflow-gateway-${VERSION}-linux-x64.tar.gz"
PACKAGE_PATH="$OUTPUT_DIR/$PACKAGE_NAME"
tar -C "$STAGE_DIR" -czf "$PACKAGE_PATH" .
PACKAGE_SHA256="$(sha256sum "$PACKAGE_PATH" | awk '{print $1}')"
printf '%s  %s\n' "$PACKAGE_SHA256" "$PACKAGE_NAME" > "$PACKAGE_PATH.sha256"

python3 - "$ROOT_DIR/artifacts/verification/m7-t3-candidate-package.json" "$PACKAGE_PATH" "$PACKAGE_SHA256" "$VERSION" <<'PYCODE'
import datetime
import json
import os
import sys

output_path, package_path, sha256, version = sys.argv[1:5]
payload = {
    "suite": "m7-deployment-package",
    "timestampUtc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
    "format": "imagingflow.candidate-package.v1",
    "version": version,
    "package": os.path.relpath(package_path, os.getcwd()),
    "sizeBytes": os.path.getsize(package_path),
    "sha256": sha256,
    "checksumFile": os.path.relpath(package_path + ".sha256", os.getcwd()),
    "runtime": "linux-x64 framework-dependent (.NET 10 ASP.NET Runtime)",
    "contents": ["api/", "worker/", "deployment/docker", "deployment/systemd", "docker-compose.yml", ".env.example", "scripts/ops/", "docs/", "manifest.json"],
    "notProvenByPackage": [
        "目标主机证书/License/密钥配置与现场网络连通性",
        "客户现场 PACS/设备联调",
    ],
}
os.makedirs(os.path.dirname(output_path), exist_ok=True)
with open(output_path, "w", encoding="utf-8") as handle:
    json.dump(payload, handle, ensure_ascii=False, indent=2)
    handle.write("\n")
PYCODE

echo "[package-release] 候选部署包：$PACKAGE_PATH"
echo "[package-release] SHA-256：$PACKAGE_SHA256"
