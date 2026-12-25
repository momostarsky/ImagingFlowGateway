#!/usr/bin/env bash
# M8-T3 发布演练入口：转发到 Python 编排脚本。
set -euo pipefail
ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
exec python3 "$ROOT_DIR/scripts/test/m8_release_rehearsal.py" "$@"
