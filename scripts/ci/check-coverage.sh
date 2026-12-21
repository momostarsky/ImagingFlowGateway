#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$repo_root"

configuration="${CONFIGURATION:-Release}"
report_dir="${COVERAGE_REPORT_DIR:-artifacts/coverage}"
summary_path="${COVERAGE_SUMMARY_PATH:-$report_dir/coverage-summary.json}"

dotnet run \
    --project tools/ImagingFlow.Gateway.CoverageGate/ImagingFlow.Gateway.CoverageGate.csproj \
    --configuration "$configuration" \
    -- \
    --report "$report_dir" \
    --summary "$summary_path" \
    "$@"
