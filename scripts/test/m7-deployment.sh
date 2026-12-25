#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
CONFIGURATION="Release"
ARTIFACT_DIR="$ROOT_DIR/artifacts/verification"
PROJECT_NAME="ifgw-m7-deploy"
DOCKER_LOG="$ARTIFACT_DIR/m7-t3-docker-deploy.log"
COMPOSE_CONFIG="$(mktemp)"
RESULT_JSON="$ARTIFACT_DIR/m7-t3-deployment-results.json"
COMPILE_ONLY=0
SKIP_DOCKER=0
trap 'rm -f "$COMPOSE_CONFIG"' EXIT

usage() {
    cat <<'USAGE'
用法：
  bash scripts/test/m7-deployment.sh [--compile-only] [--skip-docker]
  bash scripts/test/m7-deployment.sh --help

验证内容：
  1) Release 构建（0 警告目标）、ops/dev 脚本 bash -n 语法检查
  2) systemd 单元关键加固项静态校验 + systemd-analyze verify（若可用）
  3) Docker Compose 干净卷部署演练：构建镜像、migrate 成功退出、postgres/api/worker 健康、
     /health/live 与 /health/ready 成功、备份卷与数据卷已挂载；结束后清理项目容器与卷
  4) 生成候选部署包（scripts/ops/package-release.sh）并校验包内关键文件与 SHA-256
  输出 artifacts/verification/m7-t3-deployment-results.json
USAGE
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --help|-h)
            usage
            exit 0
            ;;
        --compile-only)
            COMPILE_ONLY=1
            shift
            ;;
        --skip-docker)
            SKIP_DOCKER=1
            shift
            ;;
        *)
            usage >&2
            exit 64
            ;;
    esac
done

cd "$ROOT_DIR"
mkdir -p "$ARTIFACT_DIR"
rm -f "$DOCKER_LOG" "$ARTIFACT_DIR/m7-t3-compose-config.json" "$RESULT_JSON"

echo "[m7-deployment] Release 构建解决方案..."
dotnet build ImagingFlowGateway.sln -c "$CONFIGURATION" --nologo

if [[ "$COMPILE_ONLY" -eq 1 ]]; then
    echo "[m7-deployment] 编译模式完成（未执行部署与打包验证）。"
    exit 0
fi

echo "[m7-deployment] 检查运维脚本语法..."
for script in scripts/ops/*.sh scripts/dev/*.sh scripts/test/m7-deployment.sh; do
    bash -n "$script"
done

SYSTEMD_VERIFY_OUTPUT=""
SYSTEMD_ANALYZE_AVAILABLE=0
if command -v systemd-analyze >/dev/null 2>&1; then
    SYSTEMD_ANALYZE_AVAILABLE=1
    SYSTEMD_VERIFY_OUTPUT="$(systemd-analyze verify deployment/systemd/imagingflow-api.service deployment/systemd/imagingflow-worker.service 2>&1 || true)"
fi

DOCKER_STATUS="skipped"
DOCKER_EXIT=0
CLEAN_DEPLOY_OK=0
MIGRATE_EXITED_ZERO=0
HEALTH_LIVE_OK=0
HEALTH_READY_OK=0
PAIRED_VOLUMES_OK=0

if [[ "$SKIP_DOCKER" -eq 0 ]]; then
    for command_name in docker curl python3; do
        if ! command -v "$command_name" >/dev/null 2>&1; then
            echo "[m7-deployment] 缺少命令：$command_name" >&2
            exit 2
        fi
    done
    if ! docker info >/dev/null 2>&1; then
        echo "[m7-deployment] Docker daemon 不可用；请在有 Docker 的环境执行，或使用 --skip-docker。" >&2
        exit 2
    fi

    echo "[m7-deployment] 校验 Compose 配置..."
    if [[ ! -f .env ]]; then
        cp .env.example .env
    fi
    COMPOSE_PROJECT_NAME="$PROJECT_NAME" docker compose config --format json > "$COMPOSE_CONFIG"

    echo "[m7-deployment] 清理同名项目旧容器/卷（干净卷部署演练）..."
    COMPOSE_PROJECT_NAME="$PROJECT_NAME" docker compose down -v --remove-orphans >/dev/null 2>&1 || true

    echo "[m7-deployment] 构建镜像并启动（全新卷）..."
    set +e
    COMPOSE_PROJECT_NAME="$PROJECT_NAME" KEEP_RUNNING=1 bash scripts/dev/verify-docker.sh > "$DOCKER_LOG" 2>&1
    DOCKER_EXIT=$?
    set -e
    if [[ "$DOCKER_EXIT" -eq 0 ]]; then
        DOCKER_STATUS="passed"
        CLEAN_DEPLOY_OK=1
    else
        DOCKER_STATUS="failed"
        tail -80 "$DOCKER_LOG" || true
    fi

    api_port="$(grep -E '^GATEWAY_API_PORT=' .env | tail -n 1 | cut -d= -f2- || true)"
    api_port="${api_port:-5080}"
    if curl -fsS "http://127.0.0.1:$api_port/health/live" >/dev/null 2>&1; then
        HEALTH_LIVE_OK=1
    fi
    if curl -fsS "http://127.0.0.1:$api_port/health/ready" >/dev/null 2>&1; then
        HEALTH_READY_OK=1
    fi
    migrate_container="$(COMPOSE_PROJECT_NAME="$PROJECT_NAME" docker compose ps -a -q migrate 2>/dev/null || true)"
    if [[ -n "$migrate_container" ]] && [[ "$(docker inspect -f '{{.State.ExitCode}}' "$migrate_container" 2>/dev/null || echo 1)" == "0" ]]; then
        MIGRATE_EXITED_ZERO=1
    fi
    api_container="$(COMPOSE_PROJECT_NAME="$PROJECT_NAME" docker compose ps -q api 2>/dev/null || true)"
    worker_container="$(COMPOSE_PROJECT_NAME="$PROJECT_NAME" docker compose ps -q worker 2>/dev/null || true)"
    if [[ -n "$api_container" && -n "$worker_container" ]]; then
        api_mounts="$(docker inspect -f '{{range .Mounts}}{{.Destination}};{{end}}' "$api_container" 2>/dev/null || true)"
        worker_mounts="$(docker inspect -f '{{range .Mounts}}{{.Destination}};{{end}}' "$worker_container" 2>/dev/null || true)"
        if [[ "$api_mounts" == *"/var/lib/imagingflow;"* && "$api_mounts" == *"/var/backups/imagingflow;"* && "$worker_mounts" == *"/var/lib/imagingflow;"* ]]; then
            PAIRED_VOLUMES_OK=1
        fi
    fi

    COMPOSE_PROJECT_NAME="$PROJECT_NAME" docker compose down -v --remove-orphans >/dev/null 2>&1 || true
else
    echo "[m7-deployment] 已按 --skip-docker 跳过 Docker 干净部署演练。"
fi

PACKAGE_EXIT=0
if [[ "${M7_SKIP_PACKAGE:-0}" != "1" ]]; then
    echo "[m7-deployment] 生成候选部署包..."
    set +e
    bash scripts/ops/package-release.sh > "$ARTIFACT_DIR/m7-t3-package.log" 2>&1
    PACKAGE_EXIT=$?
    set -e
    if [[ "$PACKAGE_EXIT" -eq 0 ]]; then
        package_path="$(find "$ROOT_DIR/artifacts/deployment" -maxdepth 1 -name 'imagingflow-gateway-*-linux-x64.tar.gz' | sort | tail -n 1)"
        package_listing="$(tar -tzf "$package_path")"
        for required_member in \
            "./api/ImagingFlow.Gateway.ApiHost.dll" \
            "./worker/ImagingFlow.Gateway.WorkerHost.dll" \
            "./manifest.json" \
            "./deployment/systemd/imagingflow-api.service" \
            "./scripts/ops/upgrade.sh"; do
            if ! grep -Fxq "$required_member" <<<"$package_listing"; then
                echo "[m7-deployment] 候选部署包缺少条目：$required_member" >&2
                PACKAGE_EXIT=1
                break
            fi
        done
        if [[ "$PACKAGE_EXIT" -eq 0 ]]; then
            if ! (cd "$(dirname "$package_path")" && sha256sum -c "$(basename "$package_path").sha256" >/dev/null); then
                echo "[m7-deployment] 候选部署包 SHA-256 校验失败。" >&2
                PACKAGE_EXIT=1
            fi
        fi
    else
        tail -60 "$ARTIFACT_DIR/m7-t3-package.log" || true
    fi
fi

python3 - "$ROOT_DIR" "$RESULT_JSON" "$DOCKER_LOG" "$COMPOSE_CONFIG" \
    "$DOCKER_STATUS" "$DOCKER_EXIT" "$CLEAN_DEPLOY_OK" "$MIGRATE_EXITED_ZERO" \
    "$HEALTH_LIVE_OK" "$HEALTH_READY_OK" "$PAIRED_VOLUMES_OK" \
    "$SYSTEMD_ANALYZE_AVAILABLE" "$SYSTEMD_VERIFY_OUTPUT" "$PACKAGE_EXIT" "$SKIP_DOCKER" <<'PYCODE'
import datetime
import json
import os
import re
import sys

(
    root_dir, result_json, docker_log, compose_config,
    docker_status, docker_exit, clean_deploy, migrate_exit0,
    live_ok, ready_ok, volumes_ok, systemd_available, systemd_output,
    package_exit, skip_docker,
) = sys.argv[1:16]
docker_exit = int(docker_exit)
clean_deploy = int(clean_deploy)
migrate_exit0 = int(migrate_exit0)
live_ok = int(live_ok)
ready_ok = int(ready_ok)
volumes_ok = int(volumes_ok)
package_exit = int(package_exit)
skip_docker = int(skip_docker)

api_unit = open(os.path.join(root_dir, "deployment/systemd/imagingflow-api.service"), encoding="utf-8").read()
worker_unit = open(os.path.join(root_dir, "deployment/systemd/imagingflow-worker.service"), encoding="utf-8").read()
required_shared = ["ProtectSystem=strict", "NoNewPrivileges=true", "PrivateTmp=true", "Restart=on-failure", "TimeoutStopSec=30", "EnvironmentFile=/etc/imagingflow/imagingflow.env"]
systemd_checks = {
    "apiRequiredDirectives": all(line in api_unit for line in required_shared + ["ReadWritePaths=/var/lib/imagingflow /var/backups/imagingflow"]),
    "workerRequiredDirectives": all(line in worker_unit for line in required_shared + ["ReadWritePaths=/var/lib/imagingflow"]),
    "workerNoBackupWrite": "/var/backups/imagingflow" not in worker_unit,
}

compose_checks = {}
if os.path.exists(compose_config):
    compose = json.load(open(compose_config, encoding="utf-8"))
    services = compose.get("services", {})
    compose_checks = {
        "services": sorted(services.keys()),
        "hasMigrateCompletedDependency": services.get("api", {}).get("depends_on", {}).get("migrate", {}).get("condition") == "service_completed_successfully",
        "apiVolumes": sorted(m.get("target") for m in services.get("api", {}).get("volumes", [])),
        "workerVolumes": sorted(m.get("target") for m in services.get("worker", {}).get("volumes", [])),
    }

package_artifact = os.path.join(root_dir, "artifacts/verification/m7-t3-candidate-package.json")
package_data = json.load(open(package_artifact, encoding="utf-8")) if os.path.exists(package_artifact) else None

docker_ok = skip_docker == 1 or (
    docker_exit == 0 and clean_deploy == 1 and migrate_exit0 == 1 and live_ok == 1 and ready_ok == 1 and volumes_ok == 1
)
package_ok = package_exit == 0 and package_data is not None
migrate_log_exited_zero = False
if os.path.exists(docker_log):
    migrate_log_exited_zero = "Exited (0)" in open(docker_log, encoding="utf-8").read()
_ = migrate_log_exited_zero

payload = {
    "suite": "m7-deployment",
    "generatedAt": datetime.datetime.now(datetime.timezone.utc).astimezone().isoformat(),
    "configuration": "Release",
    "systemd": {
        "systemdAnalyzeAvailable": systemd_available == "1",
        "systemdAnalyzeOutput": systemd_output.splitlines() if systemd_output else [],
        "checks": systemd_checks,
        "passed": all(systemd_checks.values()),
    },
    "dockerCompose": {
        "skipped": skip_docker == 1,
        "status": docker_status,
        "exitCode": docker_exit,
        "cleanDeploymentOnFreshVolumes": clean_deploy == 1,
        "migrateExitedZero": migrate_exit0 == 1,
        "healthLiveOk": live_ok == 1,
        "healthReadyOk": ready_ok == 1,
        "volumesMountedAsDocumented": volumes_ok == 1,
        "checks": compose_checks,
        "log": os.path.relpath(docker_log, os.getcwd()),
    },
    "candidatePackage": {
        "packageExitCode": package_exit,
        "evidence": package_data,
        "passed": package_ok,
    },
    "passed": all(systemd_checks.values()) and bool(docker_ok) and package_ok,
    "artifactDirectory": "artifacts/verification",
}
with open(result_json, "w", encoding="utf-8") as handle:
    json.dump(payload, handle, ensure_ascii=False, indent=2)
    handle.write("\n")

print(f"[m7-deployment] systemd={all(systemd_checks.values())} docker={bool(docker_ok)} package={package_ok} passed={payload['passed']}")
PYCODE

if [[ "$DOCKER_EXIT" -ne 0 || "$PACKAGE_EXIT" -ne 0 ]]; then
    echo "[m7-deployment] 验证失败：docker=$DOCKER_EXIT package=$PACKAGE_EXIT；详见 $RESULT_JSON" >&2
    exit 1
fi

python3 - "$RESULT_JSON" <<'PYCODE'
import json
import sys
data = json.load(open(sys.argv[1], encoding="utf-8"))
if not data["passed"]:
    raise SystemExit("M7 deployment verification checks failed: " + json.dumps({k: data[k] for k in ("systemd", "dockerCompose", "candidatePackage")}, ensure_ascii=False)[:2000])
PYCODE

echo "[m7-deployment] 部署体验验证通过（systemd 静态校验、Docker 干净卷部署、候选部署包）。"
