#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$repo_root"

configuration="${CONFIGURATION:-Release}"
artifact_dir="$repo_root/artifacts/verification"
mkdir -p "$artifact_dir"

api_port="${GATEWAY_API_PORT:-5080}"
api_url="http://127.0.0.1:$api_port"
api_log="$artifact_dir/api-host.log"
api_health="$artifact_dir/api-health.json"
worker_log="$artifact_dir/worker-host.log"

cleanup() {
    if [[ -n "${api_pid:-}" ]] && kill -0 "$api_pid" 2>/dev/null; then
        kill "$api_pid" 2>/dev/null || true
        wait "$api_pid" 2>/dev/null || true
    fi
}
trap cleanup EXIT

Api__ListenUrl="$api_url" dotnet run \
    --project src/ImagingFlow.Gateway.ApiHost \
    --configuration "$configuration" \
    --no-build >"$api_log" 2>&1 &
api_pid=$!

healthy=false
for _ in $(seq 1 40); do
    if curl -fsS "$api_url/health/live" >"$api_health" 2>/dev/null; then
        healthy=true
        break
    fi
    if ! kill -0 "$api_pid" 2>/dev/null; then
        break
    fi
    sleep 0.25
done

if [[ "$healthy" != "true" ]]; then
    echo "API host did not become healthy. Log: $api_log" >&2
    cat "$api_log" >&2 || true
    exit 1
fi

grep -q '"status":"ok"' "$api_health"
echo "API host health check passed: $(cat "$api_health")"

timeout --signal=TERM 5s dotnet run \
    --project src/ImagingFlow.Gateway.WorkerHost \
    --configuration "$configuration" \
    --no-build >"$worker_log" 2>&1 || status=$?
status="${status:-0}"

if [[ "$status" -ne 0 && "$status" -ne 124 ]]; then
    echo "Worker host exited unexpectedly with status $status. Log: $worker_log" >&2
    cat "$worker_log" >&2 || true
    exit 1
fi

if ! grep -q 'Worker host started' "$worker_log"; then
    echo "Worker host startup marker not found. Log: $worker_log" >&2
    cat "$worker_log" >&2 || true
    exit 1
fi

echo "Worker host startup check passed."
