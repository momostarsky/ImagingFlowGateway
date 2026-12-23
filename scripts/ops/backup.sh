#!/usr/bin/env bash
set -euo pipefail

# 通过管理 API 创建备份。需要运行中的 API 与管理员 API Key。
# 环境变量：
#   IMAGINGFLOW_API_URL        默认 http://127.0.0.1:5080
#   IMAGINGFLOW_ADMIN_API_KEY  必填，admin 角色 API Key
api_url="${IMAGINGFLOW_API_URL:-http://127.0.0.1:5080}"
api_key="${IMAGINGFLOW_ADMIN_API_KEY:?IMAGINGFLOW_ADMIN_API_KEY is required}"

curl -sS --fail-with-body \
    -X POST "$api_url/api/v1/backup" \
    -H "X-Api-Key: $api_key" \
    -H "Accept: application/json"
