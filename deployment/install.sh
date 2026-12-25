#!/usr/bin/env bash
set -euo pipefail

# ImagingFlow Gateway Linux 自包含发布包安装/升级脚本。
# 可在解压后的包根目录执行；会保留既有配置与旧版本发布目录以支持回滚。

PREFIX="/opt/imagingflow"
CONFIG_DIR="/etc/imagingflow"
DATA_DIR="/var/lib/imagingflow"
BACKUP_DIR="/var/backups/imagingflow"
SERVICE_USER="imagingflow"
SYSTEMD_DIR="/etc/systemd/system"
NO_SYSTEMD=0
SKIP_USER=0
SKIP_START=0
ROLLBACK_VERSION=""

usage() {
    cat <<'USAGE'
用法：
  sudo ./install.sh [选项]

选项：
  --prefix <目录>          发布根目录（默认 /opt/imagingflow）
  --config-dir <目录>      配置目录（默认 /etc/imagingflow）
  --data-dir <目录>        运行数据目录（默认 /var/lib/imagingflow）
  --backup-dir <目录>      备份根目录（默认 /var/backups/imagingflow）
  --user <用户>            运行用户（默认 imagingflow）
  --no-systemd             不安装/启动 systemd 单元（用于容器或受限演练）
  --skip-user              不创建系统用户/不调整目录属主
  --skip-start             安装后不启动服务
  --rollback <版本>        将 current 软链切回已安装版本（需配合 --prefix）
  --help                   显示帮助

说明：
  安装会原子切换到 releases/<version>，既有 imagingflow.env 不会被覆盖。
  升级：停止服务 → 备份 → 安装新版（本脚本）→ 迁移 → 启动/校验；详见 docs/migration-guide.md。
USAGE
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --help|-h)
            usage
            exit 0
            ;;
        --prefix)
            PREFIX="${2:?--prefix 需要参数}"
            shift 2
            ;;
        --config-dir)
            CONFIG_DIR="${2:?--config-dir 需要参数}"
            shift 2
            ;;
        --data-dir)
            DATA_DIR="${2:?--data-dir 需要参数}"
            shift 2
            ;;
        --backup-dir)
            BACKUP_DIR="${2:?--backup-dir 需要参数}"
            shift 2
            ;;
        --user)
            SERVICE_USER="${2:?--user 需要参数}"
            shift 2
            ;;
        --no-systemd)
            NO_SYSTEMD=1
            shift
            ;;
        --skip-user)
            SKIP_USER=1
            shift
            ;;
        --skip-start)
            SKIP_START=1
            shift
            ;;
        --rollback)
            ROLLBACK_VERSION="${2:?--rollback 需要参数}"
            shift 2
            ;;
        *)
            usage >&2
            exit 64
            ;;
    esac
done

PACKAGE_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PACKAGE_VERSION="$(python3 -c '
import json, os, sys
path = os.path.join(sys.argv[1], "manifest.json")
print(json.load(open(path, encoding="utf-8"))["version"] if os.path.exists(path) else "")
' "$PACKAGE_DIR")"

if [[ -n "$ROLLBACK_VERSION" ]]; then
    TARGET="$PREFIX/releases/$ROLLBACK_VERSION"
    if [[ ! -d "$TARGET" ]]; then
        echo "回滚目标不存在：$TARGET" >&2
        exit 1
    fi
    if [[ "$NO_SYSTEMD" -eq 0 ]] && command -v systemctl >/dev/null 2>&1; then
        systemctl stop imagingflow-api.service imagingflow-worker.service || true
    fi
    ln -sfn "$TARGET" "$PREFIX/current"
    echo "[install] current -> $TARGET"
    if [[ "$NO_SYSTEMD" -eq 0 && "$SKIP_START" -eq 0 ]] && command -v systemctl >/dev/null 2>&1; then
        systemctl start imagingflow-api.service imagingflow-worker.service
    fi
    exit 0
fi

if [[ -z "$PACKAGE_VERSION" ]]; then
    echo "缺少 manifest.json，无法确定发布版本。" >&2
    exit 1
fi
if [[ ! -x "$PACKAGE_DIR/api/ImagingFlow.Gateway.ApiHost" || ! -x "$PACKAGE_DIR/worker/ImagingFlow.Gateway.WorkerHost" ]]; then
    echo "发布包缺少自包含可执行文件。" >&2
    exit 1
fi

echo "[install] 安装 ImagingFlow Gateway $PACKAGE_VERSION 到 $PREFIX"
mkdir -p "$PREFIX/releases" "$CONFIG_DIR" "$DATA_DIR" "$BACKUP_DIR"

RELEASE_DIR="$PREFIX/releases/$PACKAGE_VERSION"
TEMP_DIR="$PREFIX/releases/.${PACKAGE_VERSION}.tmp.$$"
rm -rf "$TEMP_DIR"
mkdir -p "$TEMP_DIR"
cp -R "$PACKAGE_DIR/api" "$PACKAGE_DIR/worker" "$TEMP_DIR/"
mkdir -p "$TEMP_DIR/deployment" "$TEMP_DIR/scripts"
cp -R "$PACKAGE_DIR/deployment/systemd" "$TEMP_DIR/deployment/"
cp -R "$PACKAGE_DIR/scripts/ops" "$TEMP_DIR/scripts/"
cp "$PACKAGE_DIR/manifest.json" "$TEMP_DIR/"
if [[ -f "$PACKAGE_DIR/sbom-${PACKAGE_VERSION}.json" ]]; then
    cp "$PACKAGE_DIR/sbom-${PACKAGE_VERSION}.json" "$TEMP_DIR/"
fi
if [[ -d "$PACKAGE_DIR/docs" ]]; then
    cp -R "$PACKAGE_DIR/docs" "$TEMP_DIR/"
fi
chmod +x "$TEMP_DIR/scripts/ops/"*.sh 2>/dev/null || true
rm -rf "$RELEASE_DIR"
mv "$TEMP_DIR" "$RELEASE_DIR"

ENV_FILE="$CONFIG_DIR/imagingflow.env"
if [[ ! -f "$ENV_FILE" ]]; then
    cat > "$ENV_FILE" <<EOF
# ImagingFlow Gateway 运行配置（由 install.sh 首次生成，请按实际环境修改）
Database__ConnectionString=Host=127.0.0.1;Port=5432;Database=imagingflow_gateway;Username=imagingflow;Password=CHANGE_ME
Gateway__InstanceName=ImagingFlow Gateway
Gateway__EnvironmentName=Production
Gateway__DataRootPath=${DATA_DIR}
Api__ListenUrl=http://0.0.0.0:5080
Storage__RootPath=${DATA_DIR}/storage
Storage__WarningFreePercent=20
Storage__CriticalFreePercent=10
Backup__BackupRootPath=${BACKUP_DIR}
Backup__PgDumpExecutablePath=pg_dump
Backup__PgRestoreExecutablePath=pg_restore
# 管理员 API Key（生产请使用高强度随机值，权限 600）
# IMAGINGFLOW_ADMIN_API_KEY=
EOF
    chmod 600 "$ENV_FILE"
    echo "[install] 已生成配置模板：$ENV_FILE（请填写数据库连接等参数）"
else
    echo "[install] 保留既有配置：$ENV_FILE"
fi
if [[ ! -f "$CONFIG_DIR/imagingflow.env.example" ]]; then
    cp "$ENV_FILE" "$CONFIG_DIR/imagingflow.env.example"
    chmod 644 "$CONFIG_DIR/imagingflow.env.example"
fi

if [[ "$SKIP_USER" -eq 0 ]] && [[ "$(id -u)" -eq 0 ]]; then
    if ! id -u "$SERVICE_USER" >/dev/null 2>&1; then
        useradd --system --home-dir "$DATA_DIR" --shell /usr/sbin/nologin "$SERVICE_USER"
    fi
    chown -R "$SERVICE_USER:$SERVICE_USER" "$PREFIX/releases" "$DATA_DIR" "$BACKUP_DIR"
    chown root:"$SERVICE_USER" "$ENV_FILE"
    chmod 640 "$ENV_FILE"
fi

ln -sfn "$RELEASE_DIR" "$PREFIX/current"
echo "[install] current -> $RELEASE_DIR"

if [[ "$NO_SYSTEMD" -eq 0 ]]; then
    if [[ "$(id -u)" -ne 0 ]] || ! command -v systemctl >/dev/null 2>&1; then
        echo "[install] 未以 root 运行或 systemctl 不可用，跳过 systemd 安装；可使用 --no-systemd 显式跳过。" >&2
        exit 1
    fi
    for unit in imagingflow-api.service imagingflow-worker.service; do
        sed -e "s#/opt/imagingflow#$PREFIX#g" "$RELEASE_DIR/deployment/systemd/$unit" > "$SYSTEMD_DIR/$unit"
        chmod 644 "$SYSTEMD_DIR/$unit"
    done
    systemctl daemon-reload
    systemctl enable imagingflow-api.service imagingflow-worker.service >/dev/null
    if [[ "$SKIP_START" -eq 0 ]]; then
        systemctl restart imagingflow-api.service imagingflow-worker.service
        for _ in $(seq 1 30); do
            if curl -fsS http://127.0.0.1:5080/health/ready >/dev/null 2>&1; then
                echo "[install] /health/ready 通过"
                break
            fi
            sleep 2
        done
    fi
else
    echo "[install] 已按 --no-systemd 跳过 systemd 安装（发布目录与配置已就绪）。"
fi

echo "[install] 安装完成：$PACKAGE_VERSION"
