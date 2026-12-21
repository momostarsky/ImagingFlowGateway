#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$repo_root"

if ! docker info >/dev/null 2>&1; then
    echo "Docker daemon is not accessible. Ensure your user is in the docker group (for example run via 'sg docker -c ...' or re-login)." >&2
    exit 1
fi

if [[ ! -f .env ]]; then
    cp .env.example .env
    echo "Created .env from .env.example (local development placeholders)."
fi

api_port="${GATEWAY_API_PORT:-5080}"
env_api_port="$(grep -E '^GATEWAY_API_PORT=' .env | tail -n 1 | cut -d= -f2- || true)"
if [[ -n "$env_api_port" ]]; then
    api_port="$env_api_port"
fi

cleanup() {
    if [[ "${KEEP_RUNNING:-0}" != "1" ]]; then
        docker compose down --remove-orphans >/dev/null 2>&1 || true
    fi
}
trap cleanup EXIT

docker compose up -d --build

api_container="$(docker compose ps -q api)"
worker_container="$(docker compose ps -q worker)"

wait_for_health() {
    local container="$1"
    local name="$2"
    local status="unknown"
    for _ in $(seq 1 60); do
        status="$(docker inspect --format '{{if .State.Health}}{{.State.Health.Status}}{{else}}{{.State.Status}}{{end}}' "$container" 2>/dev/null || echo unknown)"
        if [[ "$status" == "healthy" ]]; then
            return 0
        fi
        if [[ "$status" == "unhealthy" || "$status" == "exited" ]]; then
            break
        fi
        sleep 1
    done
    echo "$name did not become healthy (status: $status)." >&2
    docker compose logs --tail=100 "$name" >&2 || true
    return 1
}

wait_for_health "$api_container" api
wait_for_health "$worker_container" worker

curl -fsS "http://127.0.0.1:$api_port/health/live"
echo
curl -fsS "http://127.0.0.1:$api_port/health/ready"
echo
docker compose ps
echo "Docker development environment verification passed."
