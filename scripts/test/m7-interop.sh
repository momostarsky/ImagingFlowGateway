#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
CONFIGURATION="Release"
ARTIFACT_DIR="$ROOT_DIR/artifacts/verification"
INTEGRATION_PROJECT="$ROOT_DIR/tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj"
INTEGRATION_TRX="$ARTIFACT_DIR/m7-interop-integration.trx"
RESULT_JSON="$ARTIFACT_DIR/m7-t1-interop-results.json"
INTEGRATION_FILTER="FullyQualifiedName~M7InteropCompatibilityTests|FullyQualifiedName~DicomProtocolAcceptanceTests|FullyQualifiedName~DicomCompatibilityAndBidirectionalTests|FullyQualifiedName~CStoreProtocolIntegrationTests"

usage() {
    cat <<'USAGE'
用法：
  bash scripts/test/m7-interop.sh                  # 构建并执行 M7 互操作与协议验收测试，产出 TRX/JSON 证据
  bash scripts/test/m7-interop.sh --compile-only   # 仅 Release 构建解决方案，不执行 Docker/DCMTK 测试
  bash scripts/test/m7-interop.sh --help

前置条件（完整执行模式）：
  - dotnet SDK 10
  - Docker（Testcontainers 启动 PostgreSQL）
  - DCMTK 3.6.x（echoscu、storescu、storescp）
  - 独立 fo-dicom 对端工具：tools/ImagingFlow.Gateway.InteropPeer

测试范围：
  - M7InteropCompatibilityTests：独立 fo-dicom 对端（SCU/SCP）与 Gateway/DCMTK 双向互操作、拒绝场景
  - DicomProtocolAcceptanceTests：DICOM-001..005 验收
  - DicomCompatibilityAndBidirectionalTests：COMPAT-001 宽容模式与双向互操作
  - CStoreProtocolIntegrationTests：C-STORE 协议与 Transfer Syntax 拒绝
USAGE
}

if [[ "${1:-}" == "--help" || "${1:-}" == "-h" ]]; then
    usage
    exit 0
fi

if [[ -n "${1:-}" && "${1:-}" != "--compile-only" ]]; then
    usage >&2
    exit 64
fi

cd "$ROOT_DIR"

echo "[m7-interop] Release 构建解决方案（含 InteropPeer）..."
dotnet build ImagingFlowGateway.sln -c "$CONFIGURATION" --nologo

if [[ "${1:-}" == "--compile-only" ]]; then
    echo "[m7-interop] 编译模式完成（未执行 Docker/DCMTK 集成用例）。"
    exit 0
fi

for command_name in dotnet docker echoscu storescu storescp; do
    if ! command -v "$command_name" >/dev/null 2>&1; then
        echo "[m7-interop] 缺少命令：$command_name" >&2
        exit 2
    fi
done

if ! docker info >/dev/null 2>&1; then
    echo "[m7-interop] Docker daemon 不可用，无法启动 Testcontainers PostgreSQL；请在有 Docker 的环境执行。" >&2
    exit 2
fi

DOCKER_VERSION="$(docker version --format '{{.Server.Version}}' 2>/dev/null || echo 'unknown')"
dcmtk_output="$(storescu --version 2>&1 || true)"
if [[ "$dcmtk_output" =~ v([0-9]+\.[0-9]+\.[0-9]+) ]]; then
    DCMTK_VERSION="${BASH_REMATCH[1]}"
else
    DCMTK_VERSION="unknown"
fi
PEER_DLL="$ROOT_DIR/tools/ImagingFlow.Gateway.InteropPeer/bin/$CONFIGURATION/net10.0/ImagingFlow.Gateway.InteropPeer.dll"
if [[ ! -f "$PEER_DLL" ]]; then
    echo "[m7-interop] 未找到独立对端程序：$PEER_DLL" >&2
    exit 2
fi

mkdir -p "$ARTIFACT_DIR"
rm -f "$INTEGRATION_TRX" "$RESULT_JSON"

echo "[m7-interop] 运行 M7 互操作与协议验收测试..."
set +e
dotnet test "$INTEGRATION_PROJECT" \
    -c "$CONFIGURATION" \
    --no-build \
    --no-restore \
    --nologo \
    --filter "$INTEGRATION_FILTER" \
    --logger "trx;LogFileName=$(basename "$INTEGRATION_TRX")" \
    --results-directory "$ARTIFACT_DIR"
INTEGRATION_EXIT=$?
set -e

python3 - "$ARTIFACT_DIR" "$INTEGRATION_TRX" "$RESULT_JSON" "$INTEGRATION_EXIT" "$DOCKER_VERSION" "$DCMTK_VERSION" "$PEER_DLL" <<'PYCODE'
import datetime
import json
import os
import sys
import xml.etree.ElementTree as ET

artifact_dir, integration_trx, output_path, integration_exit_raw, docker_version, dcmtk_version, peer_dll = sys.argv[1:8]
integration_exit = int(integration_exit_raw)
ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}

result = {
    "trx": os.path.relpath(integration_trx, os.getcwd()),
    "exists": os.path.exists(integration_trx),
    "exitCode": integration_exit,
    "outcome": "",
    "counters": {},
    "tests": [],
}
if result["exists"]:
    root = ET.parse(integration_trx).getroot()
    summary = root.find(".//t:ResultSummary", ns)
    if summary is not None:
        result["outcome"] = summary.attrib.get("outcome", "")
    counters = summary.find("t:Counters", ns) if summary is not None else None
    if counters is not None:
        result["counters"] = dict(counters.attrib)
    for test in root.findall(".//t:Results/t:UnitTestResult", ns):
        result["tests"].append({
            "name": test.attrib.get("testName", ""),
            "outcome": test.attrib.get("outcome", ""),
            "duration": test.attrib.get("duration", ""),
        })

evidences = {}
for name in (
    "m7-t1-peer-scu-dcmtk-scp.json",
    "m7-t1-dcmtk-scu-peer-scp.json",
    "m7-t1-peer-rejections.json",
):
    path = os.path.join(artifact_dir, name)
    evidences[name] = os.path.exists(path)

payload = {
    "suite": "m7-interop",
    "generatedAt": datetime.datetime.now(datetime.timezone.utc).astimezone().isoformat(),
    "configuration": "Release",
    "dockerServerVersion": docker_version,
    "dcmtkVersion": dcmtk_version.strip(),
    "independentPeerDll": os.path.relpath(peer_dll, os.getcwd()),
    "evidenceFiles": evidences,
    "commands": {
        "integration": "dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-build --filter <M7InteropCompatibilityTests|DicomProtocolAcceptanceTests|DicomCompatibilityAndBidirectionalTests|CStoreProtocolIntegrationTests>",
    },
    "integration": result,
    "passed": integration_exit == 0 and all(evidences.values()),
    "artifactDirectory": os.path.relpath(artifact_dir, os.getcwd()),
}
with open(output_path, "w", encoding="utf-8") as handle:
    json.dump(payload, handle, ensure_ascii=False, indent=2)
    handle.write("\n")

print(f"[m7-interop] 集成：{result['counters'].get('passed', '?')}/{result['counters'].get('total', '?')}，"
      f"证据文件齐全：{all(evidences.values())}")
print(f"[m7-interop] 已写入 {os.path.relpath(output_path)}")
PYCODE

if [[ "$INTEGRATION_EXIT" -ne 0 ]]; then
    echo "[m7-interop] 测试失败：integration=$INTEGRATION_EXIT；详见 $RESULT_JSON" >&2
    exit 1
fi

echo "[m7-interop] 全部 M7 互操作与协议验收测试通过。"
