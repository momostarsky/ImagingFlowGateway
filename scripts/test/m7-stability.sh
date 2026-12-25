#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
CONFIGURATION="Release"
ARTIFACT_DIR="$ROOT_DIR/artifacts/verification"
INTEGRATION_PROJECT="$ROOT_DIR/tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj"
LOAD_TRX="$ARTIFACT_DIR/m7-stability-load.trx"
FAULT_TRX="$ARTIFACT_DIR/m7-fault-drills.trx"
LOAD_JSON="$ARTIFACT_DIR/m7-t2-stability-load.json"
RESULT_JSON="$ARTIFACT_DIR/m7-t2-stability-results.json"
FAULT_FILTER="FullyQualifiedName~M7StabilityIntegrationTests|FullyQualifiedName~KillRecoveryIntegrationTests|FullyQualifiedName~LeaseRecoveryIntegrationTests|FullyQualifiedName~JobReconciliationIntegrationTests|FullyQualifiedName~DeliveryRetryIntegrationTests|FullyQualifiedName~NoFalseSuccessTests|FullyQualifiedName~MultiTargetPartialFailureIntegrationTests|FullyQualifiedName~SpoolStartupRecoveryTests|FullyQualifiedName~StorageRealDiskBudgetTests|FullyQualifiedName~StorageProtocolIntegrationTests|FullyQualifiedName~CEchoIntegrationTests"

DURATION_SECONDS="${M7_STABILITY_DURATION_SECONDS:-15}"
COMPILE_ONLY=0
SKIP_FAULT_DRILLS=0

usage() {
    cat <<'USAGE'
用法：
  bash scripts/test/m7-stability.sh [--duration-seconds <秒>] [--skip-fault-drills] [--compile-only]
  bash scripts/test/m7-stability.sh --help

说明：
  1) 加速长稳负载：M7StabilityIntegrationTests 在真实 WorkerHost + PostgreSQL + DCMTK storescp
     环境下持续发送合成对象，采样发送延迟、吞吐、Worker 工作集内存，并校验全部对象持久化、
     全部任务 Delivered、无虚假成功、目标落盘数量一致、内存阈值不越界。
     - 默认 15 秒（CI/本地快速验证）；正式 24h/72h 长稳可传 --duration-seconds 86400 / 259200
       或在支持长时间运行的环境通过 M7_STABILITY_DURATION_SECONDS 指定。
     - 环境变量 M7_STABILITY_DURATION_SECONDS 可设置默认时长；--duration-seconds 优先。
  2) 故障演练回归：KillRecovery、LeaseRecovery、JobReconciliation、DeliveryRetry、NoFalseSuccess、
     MultiTargetPartialFailure、SpoolStartupRecovery、StorageRealDiskBudget、StorageProtocol、
     CEcho 等集成用例（数据库/Worker 中断恢复、租约过期回收、重复投递与幂等、磁盘容量保护、
     重新扫描无索引对象、失败不虚报成功等）。
  3) 输出：artifacts/verification/m7-t2-stability-results.json 及两份 TRX/负载 JSON。
  4) --compile-only 仅 Release 构建，不执行 Docker/DCMTK 测试。

前置条件：dotnet SDK 10、Docker、DCMTK 3.6.x（echoscu、storescu、storescp）。
USAGE
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --help|-h)
            usage
            exit 0
            ;;
        --compile-only)
            COMPILE_ONLY=1
            shift
            ;;
        --skip-fault-drills)
            SKIP_FAULT_DRILLS=1
            shift
            ;;
        --duration-seconds)
            if [[ $# -lt 2 ]]; then
                echo "[m7-stability] --duration-seconds 需要参数。" >&2
                exit 64
            fi
            DURATION_SECONDS="$2"
            shift 2
            ;;
        *)
            usage >&2
            exit 64
            ;;
    esac
done

if ! [[ "$DURATION_SECONDS" =~ ^[0-9]+$ ]] || [[ "$DURATION_SECONDS" -lt 1 ]]; then
    echo "[m7-stability] --duration-seconds 必须是正整数，当前值：$DURATION_SECONDS" >&2
    exit 64
fi

cd "$ROOT_DIR"

echo "[m7-stability] Release 构建解决方案..."
dotnet build ImagingFlowGateway.sln -c "$CONFIGURATION" --nologo

if [[ "$COMPILE_ONLY" -eq 1 ]]; then
    echo "[m7-stability] 编译模式完成（未执行 Docker/DCMTK 集成用例）。"
    exit 0
fi

for command_name in dotnet docker echoscu storescu storescp; do
    if ! command -v "$command_name" >/dev/null 2>&1; then
        echo "[m7-stability] 缺少命令：$command_name" >&2
        exit 2
    fi
done

if ! docker info >/dev/null 2>&1; then
    echo "[m7-stability] Docker daemon 不可用，无法启动 Testcontainers PostgreSQL；请在有 Docker 的环境执行。" >&2
    exit 2
fi

mkdir -p "$ARTIFACT_DIR"
rm -f "$LOAD_TRX" "$FAULT_TRX" "$LOAD_JSON" "$RESULT_JSON"

echo "[m7-stability] 执行加速长稳负载（${DURATION_SECONDS}s）..."
set +e
M7_STABILITY_DURATION_SECONDS="$DURATION_SECONDS" dotnet test "$INTEGRATION_PROJECT" \
    -c "$CONFIGURATION" \
    --no-build \
    --no-restore \
    --nologo \
    --filter "FullyQualifiedName~M7StabilityIntegrationTests" \
    --logger "trx;LogFileName=$(basename "$LOAD_TRX")" \
    --results-directory "$ARTIFACT_DIR"
LOAD_EXIT=$?
set -e

FAULT_EXIT=0
if [[ "$SKIP_FAULT_DRILLS" -eq 0 ]]; then
    echo "[m7-stability] 执行故障演练回归集合..."
    set +e
    dotnet test "$INTEGRATION_PROJECT" \
        -c "$CONFIGURATION" \
        --no-build \
        --no-restore \
        --nologo \
        --filter "$FAULT_FILTER" \
        --logger "trx;LogFileName=$(basename "$FAULT_TRX")" \
        --results-directory "$ARTIFACT_DIR"
    FAULT_EXIT=$?
    set -e
fi

python3 - "$ARTIFACT_DIR" "$LOAD_TRX" "$FAULT_TRX" "$LOAD_JSON" "$RESULT_JSON" "$LOAD_EXIT" "$FAULT_EXIT" "$DURATION_SECONDS" "$SKIP_FAULT_DRILLS" <<'PYCODE'
import datetime
import json
import os
import sys
import xml.etree.ElementTree as ET

artifact_dir, load_trx, fault_trx, load_json, result_json = sys.argv[1:6]
load_exit, fault_exit, duration, skip_faults = (int(value) for value in sys.argv[6:10])
ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def parse_trx(path):
    if not os.path.exists(path):
        return None
    root = ET.parse(path).getroot()
    summary = root.find(".//t:ResultSummary", ns)
    counters = summary.find("t:Counters", ns) if summary is not None else None
    tests = []
    for test in root.findall(".//t:Results/t:UnitTestResult", ns):
        tests.append({
            "name": test.attrib.get("testName", ""),
            "outcome": test.attrib.get("outcome", ""),
            "duration": test.attrib.get("duration", ""),
        })
    return {
        "outcome": summary.attrib.get("outcome", "") if summary is not None else "",
        "counters": dict(counters.attrib) if counters is not None else {},
        "tests": tests,
    }


load_trx_data = parse_trx(load_trx)
fault_trx_data = parse_trx(fault_trx)
load_payload = None
if os.path.exists(load_json):
    with open(load_json, encoding="utf-8") as handle:
        load_payload = json.load(handle)

passed = load_exit == 0 and (skip_faults == 1 or fault_exit == 0)
payload = {
    "suite": "m7-stability",
    "generatedAt": datetime.datetime.now(datetime.timezone.utc).astimezone().isoformat(),
    "configuration": "Release",
    "loadDurationSecondsRequested": duration,
    "faultDrillsSkipped": skip_faults == 1,
    "stressLoad": {
        "exitCode": load_exit,
        "trx": os.path.relpath(load_trx, os.getcwd()),
        "result": load_trx_data,
        "evidence": load_payload,
    },
    "faultDrills": {
        "exitCode": fault_exit,
        "trx": os.path.relpath(fault_trx, os.getcwd()),
        "result": fault_trx_data,
    },
    "knownDefectsFixedDuringM7": [
        {
            "id": "M7-DEF-001",
            "summary": "QueueSchedulerHostedService heartbeat delay ignored lease cancellation, stalling each worker for LeaseRenewInterval (20s) after every fast delivery; sustained load collapsed to ~8 delivered objects/min.",
            "fix": "src/ImagingFlow.Gateway.WorkerHost/QueueSchedulerHostedService.cs RunHeartbeatAsync now waits on leaseLostCts.Token and exits immediately when processing completes.",
            "regression": "M7StabilityIntegrationTests.SustainedSyntheticLoad_DeliversAllObjectsWithoutFalseSuccess",
        }
    ],
    "passed": passed,
    "artifactDirectory": os.path.relpath(artifact_dir, os.getcwd()),
}
with open(result_json, "w", encoding="utf-8") as handle:
    json.dump(payload, handle, ensure_ascii=False, indent=2)
    handle.write("\n")

load_counters = (load_trx_data or {}).get("counters", {})
fault_counters = (fault_trx_data or {}).get("counters", {})
print(f"[m7-stability] 负荷测试：{load_counters.get('passed', '?')}/{load_counters.get('total', '?')}；"
      f"故障演练：{fault_counters.get('passed', '?')}/{fault_counters.get('total', '?')}；"
      f"passed={passed}")
print(f"[m7-stability] 已写入 {os.path.relpath(result_json)}")
PYCODE

if [[ "$LOAD_EXIT" -ne 0 || "$FAULT_EXIT" -ne 0 ]]; then
    echo "[m7-stability] 测试失败：load=$LOAD_EXIT fault=$FAULT_EXIT；详见 $RESULT_JSON" >&2
    exit 1
fi

echo "[m7-stability] 长稳负荷与故障演练回归全部通过。"
