#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"

ENV_FILE="${IMAGINGFLOW_ENV_FILE:-/etc/imagingflow/imagingflow.env}"
API_SERVICE="${IMAGINGFLOW_API_SERVICE:-imagingflow-api.service}"
WORKER_SERVICE="${IMAGINGFLOW_WORKER_SERVICE:-imagingflow-worker.service}"
RELEASE_LINK="${IMAGINGFLOW_RELEASE_LINK:-/opt/imagingflow/current}"
EF_PROJECT="${IMAGINGFLOW_EF_PROJECT:-$REPO_ROOT/src/ImagingFlow.Gateway.Modules/Persistence/ImagingFlow.Gateway.Persistence.csproj}"
EF_STARTUP_PROJECT="${IMAGINGFLOW_EF_STARTUP_PROJECT:-$REPO_ROOT/src/ImagingFlow.Gateway.ApiHost/ImagingFlow.Gateway.ApiHost.csproj}"

if [[ $# -lt 1 ]]; then
    echo "Usage: $0 <backupPath> [--release-dir <dir>]" >&2
    exit 2
fi

BACKUP_PATH="$1"
shift
PREVIOUS_RELEASE_DIR=""
while [[ $# -gt 0 ]]; do
    case "$1" in
        --release-dir)
            if [[ $# -lt 2 ]]; then
                echo "--release-dir 需要目录参数" >&2
                exit 2
            fi
            PREVIOUS_RELEASE_DIR="$2"
            shift 2
            ;;
        *)
            echo "Unknown option: $1" >&2
            exit 2
            ;;
    esac
done

if [[ -n "$PREVIOUS_RELEASE_DIR" && ! -d "$PREVIOUS_RELEASE_DIR" ]]; then
    echo "上一版本发布目录不存在：$PREVIOUS_RELEASE_DIR" >&2
    exit 1
fi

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

wait_for_ready() {
    local health_url="${IMAGINGFLOW_API_URL%/}/health/ready"
    local attempt
    for attempt in $(seq 1 60); do
        if curl -fsS "$health_url" >/dev/null 2>&1; then
            return 0
        fi
        sleep 2
    done
    echo "API 在健康检查等待时间内未就绪：$health_url" >&2
    return 1
}

manifest_path="$BACKUP_PATH/manifest.json"
if [[ ! -f "$manifest_path" ]]; then
    echo "备份清单不存在：$manifest_path" >&2
    exit 1
fi

TARGET_MIGRATION="$(python3 -c '
import json, sys
with open(sys.argv[1], encoding="utf-8") as handle:
    print(json.load(handle).get("migrationVersion") or "")
' "$manifest_path")"
if [[ -z "$TARGET_MIGRATION" ]]; then
    echo "备份清单缺少迁移版本，无法自动回退数据库迁移。" >&2
    exit 1
fi

DATABASE_CONNECTION="${GATEWAY_DB_CONNECTION:-$(read_env_file_value Database__ConnectionString)}"
if [[ -z "${DATABASE_CONNECTION:-}" ]]; then
    echo "缺少 Database__ConnectionString 或 GATEWAY_DB_CONNECTION，无法回退数据库迁移。" >&2
    exit 1
fi

run_downgrade_migrations() {
    if [[ -n "${IMAGINGFLOW_ROLLBACK_MIGRATIONS_CMD:-}" ]]; then
        IMAGINGFLOW_DB_CONNECTION="$DATABASE_CONNECTION" \
            IMAGINGFLOW_ROLLBACK_TARGET="$TARGET_MIGRATION" \
            bash -c "$IMAGINGFLOW_ROLLBACK_MIGRATIONS_CMD"
        return
    fi
    GATEWAY_DB_CONNECTION="$DATABASE_CONNECTION" dotnet ef database update "$TARGET_MIGRATION" \
        --project "$EF_PROJECT" \
        --startup-project "$EF_STARTUP_PROJECT" \
        --configuration Release \
        --no-build
}

echo "停止服务：$API_SERVICE $WORKER_SERVICE"
systemctl stop "$API_SERVICE" "$WORKER_SERVICE"

echo "回退数据库迁移到备份版本：$TARGET_MIGRATION"
run_downgrade_migrations

echo "启动 API 执行备份恢复"
systemctl start "$API_SERVICE"
wait_for_ready

echo "恢复备份（强制覆盖目标库）：$BACKUP_PATH"
if [[ -z "${IMAGINGFLOW_ADMIN_API_KEY:-}" ]]; then
    echo "缺少 IMAGINGFLOW_ADMIN_API_KEY，无法通过 API 恢复备份。" >&2
    exit 1
fi
"$SCRIPT_DIR/restore.sh" "$BACKUP_PATH" --force

if [[ -n "$PREVIOUS_RELEASE_DIR" ]]; then
    echo "切换发布链接：$RELEASE_LINK -> $PREVIOUS_RELEASE_DIR"
    systemctl stop "$API_SERVICE"
    ln -sfn "$PREVIOUS_RELEASE_DIR" "$RELEASE_LINK"
fi

echo "启动服务：$API_SERVICE $WORKER_SERVICE"
systemctl start "$API_SERVICE" "$WORKER_SERVICE"
wait_for_ready
echo "回滚完成。"
