#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
CONFIGURATION="Release"
ARTIFACT_DIR="$ROOT_DIR/artifacts/verification"
UNIT_PROJECT="$ROOT_DIR/tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj"
INTEGRATION_PROJECT="$ROOT_DIR/tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj"
UNIT_TRX="$ARTIFACT_DIR/m6-research-export-unit.trx"
INTEGRATION_TRX="$ARTIFACT_DIR/m6-research-export-integration.trx"
RESULT_JSON="$ARTIFACT_DIR/m6-research-export-results.json"
UNIT_FILTER="FullyQualifiedName~ResearchQueryServiceTests|FullyQualifiedName~RuleTableAndProfileTests|FullyQualifiedName~DeidentificationPipelineTests|FullyQualifiedName~DeidentificationPipelineBranchTests|FullyQualifiedName~DeidentificationValidatorTests|FullyQualifiedName~EncryptionAndMappingStoreTests|FullyQualifiedName~ExportJobServiceTests|FullyQualifiedName~ExportJobServiceBranchTests|FullyQualifiedName~ExportCapacityAndStateMachineTests|FullyQualifiedName~ResearchBranchCoverageTests|FullyQualifiedName~M6PersistenceStoreTests|FullyQualifiedName~ResearchOptionsTests|FullyQualifiedName~ResearchApiModelsTests|FullyQualifiedName~M6DocumentationTests"
INTEGRATION_FILTER="FullyQualifiedName~M6ResearchExportIntegrationTests|FullyQualifiedName~GatewayMigrationTests"

usage() {
    cat <<'USAGE'
用法：
  bash scripts/test/m6-research-export.sh                  # 构建并执行 M6 定向单测与端到端集成测试，产出 TRX/JSON 证据
  bash scripts/test/m6-research-export.sh --compile-only   # 仅 Release 构建解决方案，不执行 Docker/PostgreSQL 测试
  bash scripts/test/m6-research-export.sh --help

前置条件（完整执行模式）：
  - dotnet SDK 10
  - Docker（Testcontainers 启动 PostgreSQL）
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

echo "[m6-research-export] Release 构建解决方案..."
dotnet build ImagingFlowGateway.sln -c "$CONFIGURATION" --nologo

if [[ "${1:-}" == "--compile-only" ]]; then
    echo "[m6-research-export] 编译模式完成（未执行 Docker/PostgreSQL 集成用例）。"
    exit 0
fi

for command_name in dotnet docker; do
    if ! command -v "$command_name" >/dev/null 2>&1; then
        echo "[m6-research-export] 缺少命令：$command_name" >&2
        exit 2
    fi
done

if ! docker info >/dev/null 2>&1; then
    echo "[m6-research-export] Docker daemon 不可用，无法启动 Testcontainers PostgreSQL；请在有 Docker 的环境执行。" >&2
    exit 2
fi

DOCKER_VERSION="$(docker version --format '{{.Server.Version}}' 2>/dev/null || echo 'unknown')"
mkdir -p "$ARTIFACT_DIR"
rm -f "$UNIT_TRX" "$INTEGRATION_TRX" "$RESULT_JSON"

echo "[m6-research-export] 运行 M6 定向单元测试..."
set +e
dotnet test "$UNIT_PROJECT" \
    -c "$CONFIGURATION" \
    --no-build \
    --no-restore \
    --nologo \
    --filter "$UNIT_FILTER" \
    --logger "trx;LogFileName=$(basename "$UNIT_TRX")" \
    --results-directory "$ARTIFACT_DIR"
UNIT_EXIT=$?

echo "[m6-research-export] 运行 M6 匿名化/筛选导出端到端集成测试..."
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

python3 - "$ARTIFACT_DIR" "$UNIT_TRX" "$INTEGRATION_TRX" "$RESULT_JSON" "$UNIT_EXIT" "$INTEGRATION_EXIT" "$DOCKER_VERSION" <<'PYCODE'
import datetime
import json
import os
import sys
import xml.etree.ElementTree as ET

artifact_dir, unit_trx, integration_trx, output_path, unit_exit_raw, integration_exit_raw, docker_version = sys.argv[1:8]
unit_exit = int(unit_exit_raw)
integration_exit = int(integration_exit_raw)
ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def parse_trx(path):
    result = {
        "trx": os.path.relpath(path, os.getcwd()),
        "exists": os.path.exists(path),
        "exitCode": None,
        "outcome": "",
        "counters": {},
        "tests": [],
    }
    if not result["exists"]:
        return result
    root = ET.parse(path).getroot()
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
    return result


unit = parse_trx(unit_trx)
integration = parse_trx(integration_trx)
unit["exitCode"] = unit_exit
integration["exitCode"] = integration_exit
payload = {
    "suite": "m6-research-export",
    "generatedAt": datetime.datetime.now(datetime.timezone.utc).astimezone().isoformat(),
    "configuration": "Release",
    "dockerServerVersion": docker_version,
    "commands": {
        "unit": "dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj -c Release --no-build --filter <M6 research unit tests>",
        "integration": "dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj -c Release --no-build --filter <M6ResearchExportIntegrationTests|GatewayMigrationTests>",
    },
    "unit": unit,
    "integration": integration,
    "passed": unit_exit == 0 and integration_exit == 0,
    "artifactDirectory": os.path.relpath(artifact_dir, os.getcwd()),
}
with open(output_path, "w", encoding="utf-8") as handle:
    json.dump(payload, handle, ensure_ascii=False, indent=2)
    handle.write("\n")

print(f"[m6-research-export] 单元：{unit['counters'].get('passed', '?')}/{unit['counters'].get('total', '?')}，"
      f"集成：{integration['counters'].get('passed', '?')}/{integration['counters'].get('total', '?')}")
print(f"[m6-research-export] 已写入 {os.path.relpath(output_path)}")
PYCODE

if [[ "$UNIT_EXIT" -ne 0 || "$INTEGRATION_EXIT" -ne 0 ]]; then
    echo "[m6-research-export] 测试失败：unit=$UNIT_EXIT integration=$INTEGRATION_EXIT；详见 $RESULT_JSON" >&2
    exit 1
fi

echo "[m6-research-export] 全部 M6 筛选/匿名化/校验/导出定向测试通过。"
