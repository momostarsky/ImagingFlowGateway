#!/usr/bin/env bash
set -euo pipefail

# M2-T5 reproducible capacity rejection check using DCMTK storescu.
# Requires: built Release binaries, reachable PostgreSQL, python3, storescu (DCMTK 3.6.x).
# The worker is started with an extremely large MinimumFreeSpaceBytes so the first
# capacity sample is Critical and C-STORE requests must be rejected with 0xA700.

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$repo_root"

configuration="${CONFIGURATION:-Release}"
artifact_dir="${VERIFICATION_ARTIFACT_DIR:-$repo_root/artifacts/verification}"
mkdir -p "$artifact_dir"

host="${GATEWAY_DICOM_HOST:-127.0.0.1}"
port="${GATEWAY_DICOM_PORT:-$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1]); s.close()')}"
ae_title="${GATEWAY_AE_TITLE:-IMAGINGFLOW}"
calling_ae="${GATEWAY_CALLING_AE:-M2_SCU}"
database_connection="${GATEWAY_DB_CONNECTION:-Host=127.0.0.1;Port=5432;Database=imagingflow_gateway;Username=imagingflow;Password=imagingflow}"
worker_dll="$repo_root/src/ImagingFlow.Gateway.WorkerHost/bin/$configuration/net10.0/ImagingFlow.Gateway.WorkerHost.dll"
fixture="$artifact_dir/m2-rejection-fixture.dcm"
worker_log="$artifact_dir/m2-rejection-worker.log"
storescu_log="$artifact_dir/m2-rejection-storescu.log"
result_json="$artifact_dir/m2-capacity-rejection.json"
data_root="$(mktemp -d)"

if ! command -v storescu >/dev/null 2>&1; then
    echo "storescu (DCMTK) is required. See docs/dcmtk-installation.md." >&2
    exit 2
fi
if ! command -v python3 >/dev/null 2>&1; then
    echo "python3 is required to generate the synthetic DICOM fixture." >&2
    exit 2
fi
if [[ "${GATEWAY_START_WORKER:-1}" == "1" && ! -f "$worker_dll" ]]; then
    echo "WorkerHost binary not found: $worker_dll (run dotnet build -c $configuration first)." >&2
    exit 2
fi

cleanup() {
    if [[ -n "${worker_pid:-}" ]] && kill -0 "$worker_pid" 2>/dev/null; then
        kill "$worker_pid" 2>/dev/null || true
        wait "$worker_pid" 2>/dev/null || true
    fi
    rm -rf "$data_root"
}
trap cleanup EXIT

generate_fixture() {
    python3 - "$fixture" <<'PY'
import struct
import sys
import uuid


def pad(vr, value):
    if isinstance(value, str):
        raw = value.encode("ascii")
        pad_char = b"\x00" if vr == "UI" else b" "
    else:
        raw = value
        pad_char = b"\x00"
    if len(raw) % 2 == 1:
        raw += pad_char
    return raw


def element(group, elem, vr, value):
    tag = struct.pack("<HH", group, elem)
    raw = pad(vr, value)
    if vr in {"OB", "OW", "OF", "SQ", "UT", "UN", "UR", "UC", "OD", "OL", "OV", "SV", "UV"}:
        return tag + vr.encode("ascii") + b"\x00\x00" + struct.pack("<I", len(raw)) + raw
    return tag + vr.encode("ascii") + struct.pack("<H", len(raw)) + raw


sop_class = "1.2.840.10008.5.1.4.1.1.7"
sop_instance = f"2.25.{uuid.uuid4().int}"
study_uid = f"2.25.{uuid.uuid4().int}"
series_uid = f"2.25.{uuid.uuid4().int}"
impl_uid = "1.2.826.0.1.3680043.10.9999"

meta_body = b"".join(
    [
        element(0x0002, 0x0001, "OB", b"\x00\x01"),
        element(0x0002, 0x0002, "UI", sop_class),
        element(0x0002, 0x0003, "UI", sop_instance),
        element(0x0002, 0x0010, "UI", "1.2.840.10008.1.2.1"),
        element(0x0002, 0x0012, "UI", impl_uid),
    ]
)
file_meta = element(0x0002, 0x0000, "UL", struct.pack("<I", len(meta_body))) + meta_body

dataset = b"".join(
    [
        element(0x0008, 0x0016, "UI", sop_class),
        element(0x0008, 0x0018, "UI", sop_instance),
        element(0x0008, 0x0020, "DA", "20261222"),
        element(0x0008, 0x0030, "TM", "120000"),
        element(0x0008, 0x0060, "CS", "SC"),
        element(0x0020, 0x000D, "UI", study_uid),
        element(0x0020, 0x000E, "UI", series_uid),
        element(0x0028, 0x0002, "US", struct.pack("<H", 1)),
        element(0x0028, 0x0004, "CS", "MONOCHROME2"),
        element(0x0028, 0x0010, "US", struct.pack("<H", 2)),
        element(0x0028, 0x0011, "US", struct.pack("<H", 2)),
        element(0x0028, 0x0100, "US", struct.pack("<H", 8)),
        element(0x0028, 0x0101, "US", struct.pack("<H", 8)),
        element(0x0028, 0x0102, "US", struct.pack("<H", 7)),
        element(0x0028, 0x0103, "US", struct.pack("<H", 0)),
        element(0x7FE0, 0x0010, "OB", bytes([0, 64, 128, 192])),
    ]
)

with open(sys.argv[1], "wb") as handle:
    handle.write(b"\x00" * 128 + b"DICM" + file_meta + dataset)
PY
}

generate_fixture
storescu_version="$(storescu --version 2>&1 | head -n 1 || true)"

if [[ "${GATEWAY_START_WORKER:-1}" == "1" ]]; then
    Gateway__DataRootPath="$data_root" \
    Database__ConnectionString="$database_connection" \
    Dicom__ListenIpAddress="$host" \
    Dicom__ListenPort="$port" \
    Dicom__AeTitle="$ae_title" \
    Storage__MonitorIntervalSeconds="1" \
    Storage__MinimumFreeSpaceBytes="4611686018427387904" \
    dotnet "$worker_dll" </dev/null >"$worker_log" 2>&1 &
    worker_pid=$!

    ready=false
    for _ in $(seq 1 120); do
        if python3 -c "import socket,sys; s=socket.socket(); s.settimeout(0.2); sys.exit(0 if s.connect_ex(('$host',$port))==0 else 1)"; then
            ready=true
            break
        fi
        if ! kill -0 "$worker_pid" 2>/dev/null; then
            echo "WorkerHost exited before listening. Log: $worker_log" >&2
            cat "$worker_log" >&2 || true
            exit 1
        fi
        sleep 0.25
    done
    if [[ "$ready" != "true" ]]; then
        echo "Timed out waiting for DICOM SCP on $host:$port. Log: $worker_log" >&2
        cat "$worker_log" >&2 || true
        exit 1
    fi
fi

set +e
storescu -v -aet "$calling_ae" -aec "$ae_title" "$host" "$port" "$fixture" >"$storescu_log" 2>&1
storescu_exit=$?
set -e

status_found=false
if grep -Eiq '(0x)?A700|Out of Resources' "$storescu_log"; then
    status_found=true
fi
success_seen=false
if grep -Eq 'Status: (Success|0x0000)' "$storescu_log"; then
    success_seen=true
fi

count_spool_files() {
    if [[ -d "$1" ]]; then
        find "$1" -type f | wc -l | tr -d ' '
    else
        printf '0'
    fi
}
spool_temp_files="$(count_spool_files "$data_root/spool/temp")"
spool_incoming_files="$(count_spool_files "$data_root/spool/incoming")"

passed=true
if [[ "$storescu_exit" -eq 0 || "$status_found" != "true" || "$success_seen" == "true" ]]; then
    passed=false
fi
if [[ "${GATEWAY_START_WORKER:-1}" == "1" ]] && ! grep -q 'STORAGE_PROTECTION_CRITICAL' "$worker_log"; then
    passed=false
fi
if [[ "$spool_temp_files" -ne 0 || "$spool_incoming_files" -ne 0 ]]; then
    passed=false
fi

python3 - "$result_json" "$storescu_version" "$calling_ae" "$ae_title" "$host" "$port" "$storescu_exit" "$status_found" "$success_seen" "$passed" "$spool_temp_files" "$spool_incoming_files" "$storescu_log" <<'PY'
import json
import sys

result_path, version, calling_ae, ae_title, host, port, exit_code, status_found, success_seen, passed, spool_temp_files, spool_incoming_files, log_path = sys.argv[1:]
with open(log_path, "r", encoding="utf-8", errors="replace") as handle:
    tail = handle.read().splitlines()[-20:]

payload = {
    "task": "M2-T5",
    "dcmtkStorescuVersion": version,
    "callingAe": calling_ae,
    "calledAe": ae_title,
    "endpoint": f"{host}:{port}",
    "storescuExitCode": int(exit_code),
    "statusA700Detected": status_found == "true",
    "successStatusSeen": success_seen == "true",
    "spoolTempFileCount": int(spool_temp_files),
    "spoolIncomingFileCount": int(spool_incoming_files),
    "passed": passed == "true",
    "storescuOutputTail": tail,
}
with open(result_path, "w", encoding="utf-8") as handle:
    json.dump(payload, handle, indent=2, ensure_ascii=False)
    handle.write("\n")
PY

if [[ "$passed" != "true" ]]; then
    echo "Capacity rejection verification failed (exit=$storescu_exit statusA700=$status_found successSeen=$success_seen spoolTemp=$spool_temp_files spoolIncoming=$spool_incoming_files)." >&2
    echo "storescu output: $storescu_log" >&2
    tail -n 40 "$storescu_log" >&2 || true
    exit 1
fi

echo "Capacity rejection verified: storescu exit=$storescu_exit, 0xA700 detected, no success status. Result: $result_json"
