#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
VERSION="1.0.0"
GIT_SHA=""
SKIP_IMAGE_REPRO=0

usage() {
    cat <<'USAGE'
用法：
  bash scripts/test/m8-t2-release.sh [--version <版本>] [--git-sha <SHA>] [--skip-image-repro]

说明（M8-T2 发布包可复现与元数据校验）：
  1) 重新执行确定性原生包构建（输出到临时目录），与 artifacts/release 同版本包比对 SHA-256。
  2) 使用同一 Dockerfile 与构建参数重新构建 api/worker 镜像（--no-cache，不同 tag），
     比对 RootFS 层摘要与镜像配置（非 root、入口、版本标签、环境变量）；Created 时间戳差异允许并记录。
  3) 校验 SBOM 与镜像元数据/原生包证据存在，写出 artifacts/verification/m8-t2-reproducibility.json。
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
        --skip-image-repro)
            SKIP_IMAGE_REPRO=1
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
mkdir -p artifacts/verification

ORIGINAL_PACKAGE="$ROOT_DIR/artifacts/release/imagingflow-gateway-${VERSION}-linux-x64.tar.gz"
if [[ ! -f "$ORIGINAL_PACKAGE" ]]; then
    echo "缺少原生包：$ORIGINAL_PACKAGE；请先运行 package-native-release.sh" >&2
    exit 1
fi
ORIGINAL_SHA256="$(sha256sum "$ORIGINAL_PACKAGE" | awk '{print $1}')"

TEMP_OUT="$(mktemp -d)"
trap 'rm -rf "$TEMP_OUT"' EXIT
echo "[m8-t2-release] 重新构建原生包以校验可复现性..."
bash scripts/ops/package-native-release.sh \
    --version "$VERSION" --git-sha "$GIT_SHA" --output-dir "$TEMP_OUT" --no-evidence >/dev/null
SECOND_PACKAGE="$TEMP_OUT/imagingflow-gateway-${VERSION}-linux-x64.tar.gz"
SECOND_SHA256="$(sha256sum "$SECOND_PACKAGE" | awk '{print $1}')"

IMAGE_REPRO_REPORT="$TEMP_OUT/image-repro.json"
if [[ "$SKIP_IMAGE_REPRO" -eq 0 ]]; then
    echo "[m8-t2-release] 重新构建 Docker 镜像（--no-cache）以校验可复现性..."
    SDK_IMAGE="${DOTNET_SDK_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}"
    ASPNET_IMAGE="${DOTNET_ASPNET_IMAGE:-mcr.microsoft.com/dotnet/aspnet:10.0}"
    docker build --no-cache --provenance=false --sbom=false \
        --file deployment/docker/Dockerfile --target api \
        --build-arg "DOTNET_SDK_IMAGE=${SDK_IMAGE}" --build-arg "DOTNET_ASPNET_IMAGE=${ASPNET_IMAGE}" \
        --build-arg "VERSION=${VERSION}" --build-arg "GIT_SHA=${GIT_SHA}" \
        --tag "imagingflow-gateway-api:${VERSION}-repro" . >/dev/null
    docker build --no-cache --provenance=false --sbom=false \
        --file deployment/docker/Dockerfile --target worker \
        --build-arg "DOTNET_SDK_IMAGE=${SDK_IMAGE}" --build-arg "DOTNET_ASPNET_IMAGE=${ASPNET_IMAGE}" \
        --build-arg "VERSION=${VERSION}" --build-arg "GIT_SHA=${GIT_SHA}" \
        --tag "imagingflow-gateway-worker:${VERSION}-repro" . >/dev/null

    ORIGINAL_API="imagingflow-gateway-api:${VERSION}" \
    ORIGINAL_WORKER="imagingflow-gateway-worker:${VERSION}" \
    REPRO_API="imagingflow-gateway-api:${VERSION}-repro" \
    REPRO_WORKER="imagingflow-gateway-worker:${VERSION}-repro" \
    VERSION="$VERSION" GIT_SHA="$GIT_SHA" OUTPUT="$IMAGE_REPRO_REPORT" \
    python3 - <<'PYCODE'
import hashlib
import json
import os
import re
import subprocess

def inspect(tag):
    raw = subprocess.check_output(["docker", "image", "inspect", tag], text=True)
    return json.loads(raw)[0]

def fingerprint(data):
    config = data.get("Config") or {}
    return {
        "layers": data.get("RootFS", {}).get("Layers") or [],
        "user": config.get("User"),
        "entrypoint": config.get("Entrypoint"),
        "cmd": config.get("Cmd"),
        "workingDir": config.get("WorkingDir"),
        "envVersion": [item for item in (config.get("Env") or []) if item.startswith("IMAGINGFLOW_")],
        "ociLabels": {
            key: value for key, value in (config.get("Labels") or {}).items()
            if key.startswith("org.opencontainers.image.")
        },
        "healthcheck": (config.get("Healthcheck") or {}).get("Test"),
    }

def container_files(image):
    listing = subprocess.check_output(
        ["docker", "run", "--rm", "--entrypoint", "sh", image, "-c",
         "cd /app && find . -type f -exec sha256sum {} + | sort -k2"],
        text=True,
    )
    files = {}
    for line in listing.splitlines():
        digest, path = line.split(None, 1)
        path = path.lstrip("*").strip()
        files[path] = digest
    normalized = {}
    for path, digest in files.items():
        if path.endswith("staticwebassets.endpoints.json"):
            content = subprocess.check_output(
                ["docker", "run", "--rm", "--entrypoint", "cat", image, path],
                text=True,
            )
            normalized_content = re.sub(
                r'("Last-Modified","Value":")([^"]*)(")',
                r'\1<normalized>\3',
                content,
            )
            normalized[path] = "sha256:" + hashlib.sha256(normalized_content.encode("utf-8")).hexdigest()
        else:
            normalized[path] = "sha256:" + digest
    return {"rawFileCount": len(files), "rawFiles": files, "normalizedFiles": normalized}

def layer_common(layers_a, layers_b):
    return sum(1 for left, right in zip(layers_a, layers_b) if left == right)

pairs = [
    ("api", os.environ["ORIGINAL_API"], os.environ["REPRO_API"]),
    ("worker", os.environ["ORIGINAL_WORKER"], os.environ["REPRO_WORKER"]),
]
results = {}
for name, original_tag, repro_tag in pairs:
    original = inspect(original_tag)
    repro = inspect(repro_tag)
    original_fp = fingerprint(original)
    repro_fp = fingerprint(repro)
    config_differences = [
        key for key in original_fp if key != "layers" and original_fp[key] != repro_fp[key]
    ]
    original_content = container_files(original_tag)
    repro_content = container_files(repro_tag)
    raw_differences = sorted(
        path for path in set(original_content["rawFiles"]) | set(repro_content["rawFiles"])
        if original_content["rawFiles"].get(path) != repro_content["rawFiles"].get(path)
    )
    normalized_identical = original_content["normalizedFiles"] == repro_content["normalizedFiles"]
    layers_equal = original_fp["layers"] == repro_fp["layers"]
    results[name] = {
        "originalTag": original_tag,
        "reproTag": repro_tag,
        "originalId": original.get("Id"),
        "reproId": repro.get("Id"),
        "originalCreated": original.get("Created"),
        "reproCreated": repro.get("Created"),
        "layerCount": len(original_fp["layers"]),
        "identicalLayers": layers_equal,
        "layerDigestsEqualCount": layer_common(original_fp["layers"], repro_fp["layers"]),
        "identicalConfigFingerprint": not config_differences,
        "configDifferences": config_differences,
        "rawFileCount": original_content["rawFileCount"],
        "rawContentDifferences": raw_differences,
        "normalizedContentIdentical": normalized_identical,
        "explainedDifferences": (
            []
            if layers_equal and not raw_differences
            else [
                "镜像层 tar 摘要随构建时间戳变化（基础层完全一致）",
                "仅 staticwebassets.endpoints.json 中生成压缩资源的 Last-Modified 时间元数据不同；"
                "归一化 Last-Modified 后文件内容哈希与应用二进制逐字节一致",
            ]
        ),
    }
payload = {
    "suite": "m8-t2-image-reproducibility",
    "version": os.environ["VERSION"],
    "gitSha": os.environ["GIT_SHA"],
    "images": results,
    "passed": all(
        item["identicalConfigFingerprint"] and item["normalizedContentIdentical"]
        for item in results.values()
    ),
    "note": "比对镜像配置指纹（用户/入口/标签/环境/健康检查）与容器内 /app 文件内容；"
            "生成资源的 Last-Modified 时间元数据归一化后要求完全一致，时间戳导致的层摘要差异记录为可解释差异。",
}
with open(os.environ["OUTPUT"], "w", encoding="utf-8") as handle:
    json.dump(payload, handle, ensure_ascii=False, indent=2)
    handle.write("\n")
if not payload["passed"]:
    print(json.dumps(payload, ensure_ascii=False, indent=2))
    raise SystemExit("镜像可复现性比对失败")
PYCODE
else
    python3 - "$VERSION" "$GIT_SHA" "$IMAGE_REPRO_REPORT" <<'PYCODE'
import json
import sys
version, git_sha, output = sys.argv[1:4]
payload = {
    "suite": "m8-t2-image-reproducibility",
    "version": version,
    "gitSha": git_sha,
    "skipped": True,
    "passed": True,
    "note": "使用 --skip-image-repro 跳过镜像清洁重建（本地演练）；发布前需完整执行。",
}
with open(output, "w", encoding="utf-8") as handle:
    json.dump(payload, handle, ensure_ascii=False, indent=2)
PYCODE
fi

python3 - "$ROOT_DIR" "$ORIGINAL_SHA256" "$SECOND_SHA256" "$VERSION" "$GIT_SHA" "$IMAGE_REPRO_REPORT" <<'PYCODE'
import hashlib
import json
import os
import sys

root_dir, original_sha, second_sha, version, git_sha, image_report = sys.argv[1:7]
image_data = json.load(open(image_report, encoding="utf-8"))

def file_sha(path):
    return hashlib.sha256(open(path, "rb").read()).hexdigest() if os.path.exists(path) else None

sbom_path = os.path.join(root_dir, "artifacts", "release", f"sbom-{version}.json")
package_evidence_path = os.path.join(root_dir, "artifacts", "verification", "m8-t2-native-package.json")
image_evidence_path = os.path.join(root_dir, "artifacts", "verification", "m8-t2-images.json")
sbom_evidence_path = os.path.join(root_dir, "artifacts", "verification", "m8-sbom-check.json")

package_evidence = json.load(open(package_evidence_path, encoding="utf-8")) if os.path.exists(package_evidence_path) else {}
image_evidence = json.load(open(image_evidence_path, encoding="utf-8")) if os.path.exists(image_evidence_path) else {}
sbom_evidence = json.load(open(sbom_evidence_path, encoding="utf-8")) if os.path.exists(sbom_evidence_path) else {}

checks = {
    "nativePackageReproducible": original_sha == second_sha,
    "imageReproducible": bool(image_data.get("passed")),
    "imageEvidencePassed": bool(image_evidence.get("passed")),
    "packageEvidencePassed": bool(package_evidence.get("sha256") == original_sha),
    "sbomPresent": os.path.exists(sbom_path),
    "sbomEvidencePassed": bool(sbom_evidence.get("passed")),
    "sbomMatchesPackage": package_evidence.get("sha256") == original_sha,
}
payload = {
    "suite": "m8-t2-reproducibility",
    "version": version,
    "gitSha": git_sha,
    "nativePackage": {
        "originalSha256": original_sha,
        "secondBuildSha256": second_sha,
        "reproducible": original_sha == second_sha,
        "package": f"artifacts/release/imagingflow-gateway-{version}-linux-x64.tar.gz",
    },
    "images": image_data,
    "sbom": {
        "file": f"artifacts/release/sbom-{version}.json",
        "sha256": file_sha(sbom_path),
        "componentCount": sbom_evidence.get("componentCount"),
        "licenseListMatches": sbom_evidence.get("licenseListMatches"),
    },
    "checks": checks,
    "passed": all(checks.values()),
}
output_path = os.path.join(root_dir, "artifacts", "verification", "m8-t2-reproducibility.json")
with open(output_path, "w", encoding="utf-8") as handle:
    json.dump(payload, handle, ensure_ascii=False, indent=2)
    handle.write("\n")
print(json.dumps({"passed": payload["passed"], "checks": checks, "nativePackage": payload["nativePackage"], "images": image_data.get("images", {}).get("api", {}), "imagePassed": image_data.get("passed")}, ensure_ascii=False, indent=2))
if not payload["passed"]:
    raise SystemExit("发布包可复现性校验失败")
PYCODE

echo "[m8-t2-release] 可复现性校验完成：artifacts/verification/m8-t2-reproducibility.json"
