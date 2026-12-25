#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
VERSION="1.0.0"
GIT_SHA=""
OUTPUT_DIR="$ROOT_DIR/artifacts/release"
NO_EVIDENCE=0

usage() {
    cat <<'USAGE'
用法：
  bash scripts/ops/package-native-release.sh [--version <版本>] [--git-sha <SHA>] [--output-dir <目录>]

说明：
  发布 ApiHost/WorkerHost 为 linux-x64 自包含目录（随包 .NET 10 运行时，不依赖宿主机 dotnet），
  连同 systemd 单元、install.sh、ops 脚本、发布/迁移/合规文档、SBOM、manifest.json 打包为可复现 tar.gz，
  生成 SHA-256 清单与 artifacts/verification/m8-t2-native-package.json 证据。
  自包含目录发布体积较大；压缩包采用固定 mtime/属主/排序以保证同源可复现。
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
        --output-dir)
            OUTPUT_DIR="${2:?--output-dir 需要参数}"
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
mkdir -p "$OUTPUT_DIR" "$ROOT_DIR/artifacts/verification"

STAGE_DIR="$(mktemp -d)"
trap 'rm -rf "$STAGE_DIR"' EXIT

echo "[package-native-release] 发布自包含 ApiHost / WorkerHost（linux-x64，$VERSION）..."
dotnet publish src/ImagingFlow.Gateway.ApiHost/ImagingFlow.Gateway.ApiHost.csproj \
    -c Release -r linux-x64 --self-contained true --nologo \
    -p:UseAppHost=true -p:DebugType=None -p:DebugSymbols=false \
    -p:Deterministic=true -p:ContinuousIntegrationBuild=true \
    -p:Version="$VERSION" -p:SourceRevisionId="$GIT_SHA" \
    -o "$STAGE_DIR/api"
dotnet publish src/ImagingFlow.Gateway.WorkerHost/ImagingFlow.Gateway.WorkerHost.csproj \
    -c Release -r linux-x64 --self-contained true --nologo \
    -p:UseAppHost=true -p:DebugType=None -p:DebugSymbols=false \
    -p:Deterministic=true -p:ContinuousIntegrationBuild=true \
    -p:Version="$VERSION" -p:SourceRevisionId="$GIT_SHA" \
    -o "$STAGE_DIR/worker"

if [[ ! -x "$STAGE_DIR/api/ImagingFlow.Gateway.ApiHost" || ! -x "$STAGE_DIR/worker/ImagingFlow.Gateway.WorkerHost" ]]; then
    echo "自包含发布未生成可执行宿主文件。" >&2
    exit 1
fi
if [[ ! -f "$STAGE_DIR/api/ImagingFlow.Gateway.ApiHost.dll" ]]; then
    echo "自包含发布缺少主程序集。" >&2
    exit 1
fi

mkdir -p "$STAGE_DIR/deployment/systemd" "$STAGE_DIR/scripts/ops" "$STAGE_DIR/docs"
cp deployment/systemd/imagingflow-api.service deployment/systemd/imagingflow-worker.service "$STAGE_DIR/deployment/systemd/"
cp deployment/install.sh "$STAGE_DIR/install.sh"
chmod +x "$STAGE_DIR/install.sh"
cp scripts/ops/*.sh "$STAGE_DIR/scripts/ops/"
chmod +x "$STAGE_DIR/scripts/ops/"*.sh
cp docker-compose.yml .env.example README.md LICENSE SECURITY.md "$STAGE_DIR/"
for doc in deployment.md operations.md troubleshooting.md compliance-boundary.md compatibility-matrix.md known-issues.md \
    release-notes-1.0.md migration-guide.md api-contract-freeze.md licensing.md security.md \
    storage-lifecycle.md remote-storage.md storage-capacity-planning.md anonymization-and-research-export.md; do
    if [[ -f "docs/$doc" ]]; then
        cp "docs/$doc" "$STAGE_DIR/docs/$doc"
    fi
done

echo "[package-native-release] 生成/复用 SBOM..."
SBOM_PATH="$OUTPUT_DIR/sbom-${VERSION}.json"
bash scripts/ci/generate-sbom.sh --version "$VERSION" --git-sha "$GIT_SHA" --output "$SBOM_PATH" --no-evidence >/dev/null
cp "$SBOM_PATH" "$STAGE_DIR/sbom-${VERSION}.json"

python3 - "$STAGE_DIR" "$VERSION" "$GIT_SHA" <<'PYCODE'
import hashlib
import json
import os
import sys

stage_dir, version, git_sha = sys.argv[1:4]
entries = []
for root, _, files in os.walk(stage_dir):
    for name in sorted(files):
        path = os.path.join(root, name)
        relative = os.path.relpath(path, stage_dir).replace(os.sep, "/")
        if relative == "manifest.json":
            continue
        digest = hashlib.sha256()
        with open(path, "rb") as handle:
            for chunk in iter(lambda: handle.read(1024 * 1024), b""):
                digest.update(chunk)
        entries.append({
            "path": relative,
            "sizeBytes": os.path.getsize(path),
            "sha256": digest.hexdigest(),
        })
entries.sort(key=lambda item: item["path"])
manifest = {
    "format": "imagingflow.release-package.v1",
    "version": version,
    "gitSha": git_sha,
    "runtime": "linux-x64 self-contained (.NET 10)",
    "selfContained": True,
    "entryCount": len(entries),
    "entries": entries,
}
with open(os.path.join(stage_dir, "manifest.json"), "w", encoding="utf-8") as handle:
    json.dump(manifest, handle, ensure_ascii=False, indent=2)
    handle.write("\n")
PYCODE

PACKAGE_NAME="imagingflow-gateway-${VERSION}-linux-x64.tar.gz"
PACKAGE_PATH="$OUTPUT_DIR/$PACKAGE_NAME"
echo "[package-native-release] 确定性打包 ${PACKAGE_NAME}..."
tar --sort=name --mtime='UTC 2020-01-01' --owner=0 --group=0 --numeric-owner \
    -cf - -C "$STAGE_DIR" . | gzip -n -9 > "$PACKAGE_PATH"
PACKAGE_SHA256="$(sha256sum "$PACKAGE_PATH" | awk '{print $1}')"
printf '%s  %s\n' "$PACKAGE_SHA256" "$PACKAGE_NAME" > "$PACKAGE_PATH.sha256"

if [[ "$NO_EVIDENCE" -ne 1 ]]; then
    python3 - "$ROOT_DIR" "$PACKAGE_PATH" "$PACKAGE_SHA256" "$VERSION" "$GIT_SHA" <<'PYCODE'
import datetime
import json
import os
import sys

root_dir, package_path, sha256, version, git_sha = sys.argv[1:6]
payload = {
    "suite": "m8-native-package",
    "timestampUtc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
    "format": "imagingflow.release-package.v1",
    "version": version,
    "gitSha": git_sha,
    "selfContained": True,
    "runtime": "linux-x64 self-contained (.NET 10)",
    "package": os.path.relpath(package_path, root_dir),
    "sizeBytes": os.path.getsize(package_path),
    "sha256": sha256,
    "checksumFile": os.path.relpath(package_path + ".sha256", root_dir),
    "contents": [
        "api/ (self-contained executable + runtime)",
        "worker/ (self-contained executable + runtime)",
        "deployment/systemd",
        "install.sh",
        "scripts/ops/",
        "docs/",
        "sbom-<version>.json",
        "manifest.json",
    ],
}
output_path = os.path.join(root_dir, "artifacts/verification/m8-t2-native-package.json")
os.makedirs(os.path.dirname(output_path), exist_ok=True)
with open(output_path, "w", encoding="utf-8") as handle:
    json.dump(payload, handle, ensure_ascii=False, indent=2)
    handle.write("\n")
PYCODE
fi

echo "[package-native-release] 原生发布包：$PACKAGE_PATH"
echo "[package-native-release] SHA-256：$PACKAGE_SHA256"
