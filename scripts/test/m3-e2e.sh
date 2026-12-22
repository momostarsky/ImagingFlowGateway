#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
CONFIGURATION="Release"
ARTIFACT_DIR="$ROOT_DIR/artifacts/verification"
TRX_PATH="$ARTIFACT_DIR/m3-e2e.trx"
RESULT_JSON="$ARTIFACT_DIR/m3-e2e-results.json"
TEST_PROJECT="$ROOT_DIR/tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj"

M3_FILTER="FullyQualifiedName~EndToEnd.RoutingIntegrationTests|FullyQualifiedName~EndToEnd.MultiTargetPartialFailureIntegrationTests|FullyQualifiedName~EndToEnd.EndToEndCStoreLoopTests|FullyQualifiedName~EndToEnd.DeliveryRetryIntegrationTests|FullyQualifiedName~EndToEnd.KillRecoveryIntegrationTests|FullyQualifiedName~EndToEnd.LeaseRecoveryIntegrationTests|FullyQualifiedName~EndToEnd.JobReconciliationIntegrationTests|FullyQualifiedName~EndToEnd.JobOperationsE2eIntegrationTests|FullyQualifiedName~EndToEnd.DicomCompatibilityAndBidirectionalTests|FullyQualifiedName~EndToEnd.DicomProtocolAcceptanceTests|FullyQualifiedName~EndToEnd.NoFalseSuccessTests"

usage() {
    cat <<'USAGE'
用法：
  bash scripts/test/m3-e2e.sh                  # 构建并执行 M3 端到端与可靠性测试，产出 JSON 证据
  bash scripts/test/m3-e2e.sh --compile-only   # 仅 Release 构建（含集成测试编译），不需要 Docker/DCMTK
  bash scripts/test/m3-e2e.sh --help

前置条件（完整执行模式）：
  - dotnet SDK 10
  - Docker（Testcontainers 启动 PostgreSQL）
  - DCMTK 命令行：storescu、storescp、echoscu（位于 PATH）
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

echo "[m3-e2e] Release 构建解决方案..."
dotnet build ImagingFlowGateway.sln -c "$CONFIGURATION" --nologo

if [[ "${1:-}" == "--compile-only" ]]; then
    echo "[m3-e2e] 编译模式完成（未执行 Docker/PostgreSQL/DCMTK 集成用例）。"
    exit 0
fi

for command_name in dotnet docker storescu storescp echoscu; do
    if ! command -v "$command_name" >/dev/null 2>&1; then
        echo "[m3-e2e] 缺少命令：$command_name" >&2
        exit 2
    fi
done

if ! docker info >/dev/null 2>&1; then
    echo "[m3-e2e] Docker daemon 不可用，无法启动 Testcontainers PostgreSQL；请在有 Docker 的环境执行。" >&2
    exit 2
fi

DOCKER_VERSION="$(docker version --format '{{.Server.Version}}' 2>/dev/null || echo 'unknown')"
mkdir -p "$ARTIFACT_DIR"
rm -f "$TRX_PATH" "$RESULT_JSON"

echo "[m3-e2e] 运行 M3 端到端与可靠性测试..."
set +e
dotnet test "$TEST_PROJECT" \
    -c "$CONFIGURATION" \
    --no-build \
    --nologo \
    --filter "$M3_FILTER" \
    --logger "trx;LogFileName=$(basename "$TRX_PATH")" \
    --results-directory "$ARTIFACT_DIR"
TEST_EXIT=$?
set -e

python3 - "$TRX_PATH" "$RESULT_JSON" "$TEST_EXIT" "$DOCKER_VERSION" <<'PYCODE'
import datetime
import json
import os
import sys
import xml.etree.ElementTree as ET

trx_path, output_path, exit_code_raw, docker_version = sys.argv[1:5]
exit_code = int(exit_code_raw)
ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}

payload = {
    "suite": "m3-e2e-reliability",
    "generatedAt": datetime.datetime.now(datetime.timezone.utc).isoformat(),
    "configuration": "Release",
    "dockerServerVersion": docker_version,
    "testCommand": "dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-build --filter <M3 E2E/reliability classes>",
    "exitCode": exit_code,
    "trxPath": os.path.relpath(trx_path),
    "counters": {},
    "results": [],
    "error": None,
}

if not os.path.exists(trx_path):
    payload["error"] = "TRX result file was not produced; see dotnet test output."
else:
    root = ET.parse(trx_path).getroot()
    suite_name = root.attrib.get("name")
    payload["suiteName"] = suite_name
    counters = root.find(".//t:ResultSummary/t:Counters", ns)
    if counters is not None:
        payload["counters"] = dict(counters.attrib)
    test_metadata = {}
    for unit_test in root.findall(".//t:TestDefinitions/t:UnitTest", ns):
        method = unit_test.find("t:TestMethod", ns)
        test_metadata[unit_test.attrib.get("id", "")] = {
            "className": method.attrib.get("className", "") if method is not None else "",
            "methodName": method.attrib.get("name", "") if method is not None else "",
        }
    for result in root.findall(".//t:Results/t:UnitTestResult", ns):
        metadata = test_metadata.get(result.attrib.get("testId", ""), {})
        payload["results"].append({
            "name": result.attrib.get("testName", ""),
            "className": metadata.get("className", ""),
            "methodName": metadata.get("methodName", ""),
            "outcome": result.attrib.get("outcome", ""),
            "duration": result.attrib.get("duration", ""),
        })

with open(output_path, "w", encoding="utf-8") as handle:
    json.dump(payload, handle, ensure_ascii=False, indent=2)
    handle.write("\n")

print(f"[m3-e2e] 已写入 {os.path.relpath(output_path)}")
PYCODE

if [[ "$TEST_EXIT" -ne 0 ]]; then
    echo "[m3-e2e] 测试失败，退出码 $TEST_EXIT；详见 $RESULT_JSON 与 $TRX_PATH" >&2
    exit "$TEST_EXIT"
fi

echo "[m3-e2e] 全部 M3 端到端与可靠性测试通过。"
