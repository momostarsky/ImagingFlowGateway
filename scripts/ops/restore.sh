#!/usr/bin/env bash
set -euo pipefail

# 通过管理 API 从指定备份目录恢复。需要运行中的 API 与管理员 API Key。
# 用法：restore.sh <backupPath> [--force]
# 环境变量：
#   IMAGINGFLOW_API_URL        默认 http://127.0.0.1:5080
#   IMAGINGFLOW_ADMIN_API_KEY  必填，admin 角色 API Key
if [[ $# -lt 1 || $# -gt 2 ]]; then
    echo "Usage: $0 <backupPath> [--force]" >&2
    exit 2
fi

backup_path="$1"
force=false
if [[ $# -eq 2 ]]; then
    if [[ "$2" != "--force" ]]; then
        echo "Unknown option: $2" >&2
        exit 2
    fi
    force=true
fi

api_url="${IMAGINGFLOW_API_URL:-http://127.0.0.1:5080}"
api_key="${IMAGINGFLOW_ADMIN_API_KEY:?IMAGINGFLOW_ADMIN_API_KEY is required}"
payload="$(python3 -c '
import json, sys
print(json.dumps({"backupPath": sys.argv[1], "force": sys.argv[2] == "true"}))
' "$backup_path" "$force")"

curl -sS --fail-with-body \
    -X POST "$api_url/api/v1/restore" \
    -H "X-Api-Key: $api_key" \
    -H "Content-Type: application/json" \
    -H "Accept: application/json" \
    --data-binary "$payload"
