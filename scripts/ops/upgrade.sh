#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"

ENV_FILE="${IMAGINGFLOW_ENV_FILE:-/etc/imagingflow/imagingflow.env}"
API_SERVICE="${IMAGINGFLOW_API_SERVICE:-imagingflow-api.service}"
WORKER_SERVICE="${IMAGINGFLOW_WORKER_SERVICE:-imagingflow-worker.service}"
BACKUP_DIR="${IMAGINGFLOW_UPGRADE_BACKUP_DIR:-/var/backups/imagingflow/upgrade}"
EF_PROJECT="${IMAGINGFLOW_EF_PROJECT:-$REPO_ROOT/src/ImagingFlow.Gateway.Modules/Persistence/ImagingFlow.Gateway.Persistence.csproj}"
EF_STARTUP_PROJECT="${IMAGINGFLOW_EF_STARTUP_PROJECT:-$REPO_ROOT/src/ImagingFlow.Gateway.ApiHost/ImagingFlow.Gateway.ApiHost.csproj}"
SKIP_BACKUP=false
SERVICES_STOPPED=false
BACKUP_PATH=""

usage() {
    echo "Usage: $0 [--skip-backup]" >&2
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --skip-backup)
            SKIP_BACKUP=true
            shift
            ;;
        *)
            usage
            exit 2
            ;;
    esac
done

read_env_file_value() {
    local key="$1"
    if [[ ! -f "$ENV_FILE" ]]; then
        return 0
    fi
    grep -E "^${key}=" "$ENV_FILE" | tail -n 1 | cut -d '=' -f 2- || true
}

export IMAGINGFLOW_API_URL="${IMAGINGFLOW_API_URL:-$(read_env_file_value Api__ListenUrl)}"
export IMAGINGFLOW_API_URL="${IMAGINGFLOW_API_URL:-http://127.0.0.1:5080}"
export IMAGINGFLOW_API_URL="${IMAGINGFLOW_API_URL/0.0.0.0/127.0.0.1}"

if [[ -z "${IMAGINGFLOW_ADMIN_API_KEY:-}" ]]; then
    IMAGINGFLOW_ADMIN_API_KEY="$(read_env_file_value IMAGINGFLOW_ADMIN_API_KEY)"
    export IMAGINGFLOW_ADMIN_API_KEY
fi

on_exit() {
    local status=$?
    if [[ $status -ne 0 && "$SERVICES_STOPPED" == "true" ]]; then
        echo "升级失败，服务保持停止状态。请检查日志后执行 scripts/ops/rollback.sh 回滚。" >&2
        if [[ -n "$BACKUP_PATH" ]]; then
            echo "升级前备份：$BACKUP_PATH" >&2
        fi
    fi
}
trap on_exit EXIT

create_pre_upgrade_backup() {
    if [[ "$SKIP_BACKUP" == "true" ]]; then
        echo "已按 --skip-backup 跳过升级前备份。" >&2
        return
    fi
    if [[ -z "${IMAGINGFLOW_ADMIN_API_KEY:-}" ]]; then
        echo "缺少 IMAGINGFLOW_ADMIN_API_KEY，无法创建升级前备份。" >&2
        exit 1
    fi

    mkdir -p "$BACKUP_DIR"
    local backup_json
    backup_json="$("$SCRIPT_DIR/backup.sh")"
    BACKUP_PATH="$(python3 -c '
import json, sys
payload = json.loads(sys.argv[1])
print(payload["backupPath"])
' "$backup_json")"
    local record_file
    record_file="$BACKUP_DIR/pre-upgrade-$(date -u +%Y%m%dT%H%M%SZ).json"
    printf '%s\n' "$backup_json" > "$record_file"
    chmod 600 "$record_file"
    echo "升级前备份完成：$BACKUP_PATH"
}

run_migrations() {
    if [[ -n "${IMAGINGFLOW_MIGRATIONS_CMD:-}" ]]; then
        IMAGINGFLOW_DB_CONNECTION="$DATABASE_CONNECTION" bash -c "$IMAGINGFLOW_MIGRATIONS_CMD"
        return
    fi
    local release_link="${IMAGINGFLOW_RELEASE_LINK:-/opt/imagingflow/current}"
    local api_binary="$release_link/api/ImagingFlow.Gateway.ApiHost"
    if [[ -x "$api_binary" ]]; then
        GATEWAY_DB_CONNECTION="$DATABASE_CONNECTION" "$api_binary" --migrate
        return
    fi
    GATEWAY_DB_CONNECTION="$DATABASE_CONNECTION" dotnet ef database update \
        --project "$EF_PROJECT" \
        --startup-project "$EF_STARTUP_PROJECT" \
        --configuration Release \
        --no-build
}

wait_for_ready() {
    local health_url="${IMAGINGFLOW_API_URL%/}/health/ready"
    local attempt
    for attempt in $(seq 1 60); do
        if curl -fsS "$health_url" >/dev/null 2>&1; then
            echo "API 健康检查通过：$health_url"
            return 0
        fi
        sleep 2
    done
    echo "API 在健康检查等待时间内未就绪：$health_url" >&2
    return 1
}

create_pre_upgrade_backup

echo "停止服务：$API_SERVICE $WORKER_SERVICE"
systemctl stop "$API_SERVICE" "$WORKER_SERVICE"
SERVICES_STOPPED=true

DATABASE_CONNECTION="${GATEWAY_DB_CONNECTION:-$(read_env_file_value Database__ConnectionString)}"
if [[ -z "${DATABASE_CONNECTION:-}" ]]; then
    echo "缺少 Database__ConnectionString 或 GATEWAY_DB_CONNECTION，无法执行迁移。" >&2
    exit 1
fi

echo "执行数据库迁移"
run_migrations

echo "启动服务：$API_SERVICE $WORKER_SERVICE"
systemctl start "$API_SERVICE" "$WORKER_SERVICE"
wait_for_ready
SERVICES_STOPPED=false
echo "升级完成。"
