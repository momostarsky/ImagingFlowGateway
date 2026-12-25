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
  bash scripts/ops/build-release-images.sh [--version <版本>] [--git-sha <SHA>] [--output-dir <目录>]

说明：
  构建 api/worker 发布镜像（非 root、多阶段），注入版本标签与 Git SHA；
  写出镜像元数据/摘要证据 artifacts/verification/m8-t2-images.json。
  可通过 DOTNET_SDK_IMAGE / DOTNET_ASPNET_IMAGE 指定镜像仓库（如国内镜像）。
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

SDK_IMAGE="${DOTNET_SDK_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}"
ASPNET_IMAGE="${DOTNET_ASPNET_IMAGE:-mcr.microsoft.com/dotnet/aspnet:10.0}"
API_IMAGE="imagingflow-gateway-api:${VERSION}"
WORKER_IMAGE="imagingflow-gateway-worker:${VERSION}"

build_image() {
    local target="$1" tag="$2"
    echo "[build-release-images] 构建 ${tag}（target=${target}）..."
    docker build \
        --file deployment/docker/Dockerfile \
        --target "$target" \
        --build-arg "DOTNET_SDK_IMAGE=${SDK_IMAGE}" \
        --build-arg "DOTNET_ASPNET_IMAGE=${ASPNET_IMAGE}" \
        --build-arg "VERSION=${VERSION}" \
        --build-arg "GIT_SHA=${GIT_SHA}" \
        --tag "$tag" \
        .
}

build_image api "$API_IMAGE"
build_image worker "$WORKER_IMAGE"

if [[ "$NO_EVIDENCE" -ne 1 ]]; then
    API_TAG="$API_IMAGE" WORKER_TAG="$WORKER_IMAGE" VERSION="$VERSION" GIT_SHA="$GIT_SHA" \
    OUTPUT_DIR="$OUTPUT_DIR" ROOT_DIR="$ROOT_DIR" \
    python3 - <<'PYCODE'
import datetime
import json
import os
import subprocess

def inspect(tag):
    raw = subprocess.check_output(["docker", "image", "inspect", tag], text=True)
    data = json.loads(raw)[0]
    config = data.get("Config", {})
    labels = config.get("Labels") or {}
    return {
        "tag": tag,
        "id": data.get("Id"),
        "repoDigests": data.get("RepoDigests") or [],
        "created": data.get("Created"),
        "sizeBytes": data.get("Size"),
        "user": config.get("User"),
        "entrypoint": config.get("Entrypoint"),
        "envVersion": [item for item in (config.get("Env") or []) if item.startswith("IMAGINGFLOW_")],
        "ociLabels": {k: v for k, v in labels.items() if k.startswith("org.opencontainers.image.")},
        "healthcheck": (config.get("Healthcheck") or {}).get("Test"),
    }

api = inspect(os.environ["API_TAG"])
worker = inspect(os.environ["WORKER_TAG"])
non_root = all(item["user"] and item["user"] not in ("0", "root") for item in (api, worker))
version_ok = all(
    item["ociLabels"].get("org.opencontainers.image.version") == os.environ["VERSION"]
    and item["ociLabels"].get("org.opencontainers.image.revision") == os.environ["GIT_SHA"]
    for item in (api, worker)
)
payload = {
    "suite": "m8-release-images",
    "timestampUtc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
    "version": os.environ["VERSION"],
    "gitSha": os.environ["GIT_SHA"],
    "images": {"api": api, "worker": worker},
    "checks": {
        "nonRoot": non_root,
        "versionLabelsInjected": version_ok,
        "apiHealthcheckPresent": bool(api["healthcheck"]),
        "workerHealthcheckPresent": bool(worker["healthcheck"]),
    },
    "passed": non_root and version_ok and bool(api["healthcheck"]) and bool(worker["healthcheck"]),
}
output_path = os.path.join(os.environ["ROOT_DIR"], "artifacts/verification/m8-t2-images.json")
os.makedirs(os.path.dirname(output_path), exist_ok=True)
with open(output_path, "w", encoding="utf-8") as handle:
    json.dump(payload, handle, ensure_ascii=False, indent=2)
    handle.write("\n")
print(json.dumps(payload, ensure_ascii=False))
if not payload["passed"]:
    raise SystemExit("发布镜像校验失败")
PYCODE
fi

echo "[build-release-images] 完成：$API_IMAGE, $WORKER_IMAGE"
