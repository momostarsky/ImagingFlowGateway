#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$repo_root"

configuration="${CONFIGURATION:-Release}"

dotnet restore ImagingFlowGateway.sln
dotnet build ImagingFlowGateway.sln --configuration "$configuration" --no-restore --warnaserror
