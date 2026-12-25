#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"

MODE="check"
EVIDENCE_ARGS=()
for arg in "$@"; do
  case "${arg}" in
    --update)
      MODE="update"
      ;;
    --no-evidence)
      EVIDENCE_ARGS+=("--no-evidence")
      ;;
    *)
      EVIDENCE_ARGS+=("${arg}")
      ;;
  esac
done

if [[ "${MODE}" == "update" ]]; then
  echo "更新契约快照（需评审并同步 docs/api-changelog.md）..."
  python3 "${SCRIPT_DIR}/contract_snapshot.py" --repo-root "${REPO_ROOT}" --update "${EVIDENCE_ARGS[@]}"
else
  echo "校验契约快照（错误码/审计动作/端点/配置键）..."
  python3 "${SCRIPT_DIR}/contract_snapshot.py" --repo-root "${REPO_ROOT}" "${EVIDENCE_ARGS[@]}"
fi
