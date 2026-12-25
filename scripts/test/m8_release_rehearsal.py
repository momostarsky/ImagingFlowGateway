#!/usr/bin/env python3
"""M8-T3 发布演练：干净安装、rc.1→1.0.0 升级、回滚、OPS-001 备份恢复与容量规划校验。

脚本仅使用标准库与仓库已有脚本/命令，默认在临时目录演出并在结束时清理容器与进程。
结果写入 artifacts/verification/m8-t3-rehearsal.json。
"""

from __future__ import annotations

import argparse
import base64
import hashlib
import json
import os
import shutil
import signal
import socket
import stat
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from datetime import datetime, timezone
from http.cookiejar import CookieJar
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
ARTIFACT_DIR = ROOT / "artifacts" / "verification"
RESULT_PATH = ARTIFACT_DIR / "m8-t3-rehearsal.json"
ADMIN_USER = "admin"
ADMIN_PASSWORD = "GatewayAdmin!2026"
POSTGRES_USER = "imagingflow"
POSTGRES_PASSWORD = "M8RehearsalDb!2026"
SOURCE_DB = "ifgw_rehearsal"
RESTORE_DB = "ifgw_restore"
RC_VERSION = "1.0.0-rc.1"
RELEASE_VERSION = "1.0.0"


def log(message: str) -> None:
    stamp = datetime.now(timezone.utc).strftime("%H:%M:%S")
    print(f"[m8-t3 {stamp}] {message}", flush=True)


def run(
    command: list[str],
    *,
    cwd: Path | None = None,
    env: dict[str, str] | None = None,
    timeout: int = 600,
    check: bool = True,
    capture: bool = True,
) -> subprocess.CompletedProcess[str]:
    log("$ " + " ".join(str(part) for part in command[:6]) + (" ..." if len(command) > 6 else ""))
    result = subprocess.run(
        [str(part) for part in command],
        cwd=str(cwd) if cwd else None,
        env=env,
        text=True,
        capture_output=capture,
        timeout=timeout,
        check=False,
    )
    if check and result.returncode != 0:
        raise RuntimeError(
            f"命令失败（退出码 {result.returncode}）：{' '.join(str(part) for part in command)}\n"
            f"stdout:\n{(result.stdout or '')[-2000:]}\nstderr:\n{(result.stderr or '')[-2000:]}"
        )
    return result


def free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


def tcp_open(host: str, port: int) -> bool:
    try:
        with socket.create_connection((host, port), timeout=0.5):
            return True
    except OSError:
        return False


def wait_until(description: str, predicate, timeout: float = 60.0, interval: float = 0.5):
    deadline = time.monotonic() + timeout
    last_error: Exception | None = None
    while time.monotonic() < deadline:
        try:
            value = predicate()
            if value:
                return value
        except Exception as exc:  # noqa: BLE001 - 等待期间记录最后异常用于诊断
            last_error = exc
        time.sleep(interval)
    raise TimeoutError(f"等待超时（{timeout:.0f}s）：{description}；最后异常：{last_error}")


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def admin_password_hash() -> str:
    salt = os.urandom(16)
    derived = hashlib.pbkdf2_hmac("sha256", ADMIN_PASSWORD.encode("utf-8"), salt, 10_000, 32)
    return "PBKDF2$SHA256$10000$%s$%s" % (
        base64.b64encode(salt).decode("ascii"),
        base64.b64encode(derived).decode("ascii"),
    )


class Rehearsal:
    def __init__(self, args: argparse.Namespace) -> None:
        self.args = args
        self.work = Path(tempfile.mkdtemp(prefix="ifgw-m8-t3-"))
        self.processes: list[tuple[str, subprocess.Popen[str], Path]] = []
        self.pg_name = f"ifgw-m8-t3-pg-{os.getpid()}"
        self.pg_started = False
        self.pg_port = free_port()
        self.sink_port = free_port()
        self.sink_proc: subprocess.Popen[str] | None = None
        self.sink_dir = self.work / "sink"
        self.sink_dir.mkdir(parents=True, exist_ok=True)
        self.steps: list[dict[str, object]] = []
        self.checks: dict[str, object] = {}
        self.capacity: dict[str, object] = {}
        self.failure: str | None = None
        self.started_at = datetime.now(timezone.utc).astimezone().isoformat()
        self.password_hash = admin_password_hash()
        self.docker = shutil.which("docker") or "docker"

    # ---------- 步骤与证据 ----------
    def step(self, name: str, passed: bool, **details: object) -> None:
        entry: dict[str, object] = {
            "name": name,
            "passed": bool(passed),
            "timestamp": datetime.now(timezone.utc).astimezone().isoformat(),
        }
        entry.update(details)
        self.steps.append(entry)
        log(f"步骤 {name}: {'PASS' if passed else 'FAIL'} {details if details else ''}")

    def record(self, key: str, value: object) -> None:
        self.checks[key] = value

    def write_result(self) -> dict[str, object]:
        passed = self.failure is None and bool(self.steps) and all(bool(item["passed"]) for item in self.steps)
        payload: dict[str, object] = {
            "suite": "m8-t3-release-rehearsal",
            "generatedAt": datetime.now(timezone.utc).astimezone().isoformat(),
            "startedAt": self.started_at,
            "mode": "staged-prefix-no-systemd",
            "note": "受限主机无 root/systemd 权限，采用 install.sh --no-systemd 安装到临时前缀并以真实发布包进程直启；"
                    "PostgreSQL 使用 Docker 16-alpine，pg_dump/pg_restore 通过 Docker 包装脚本调用；"
                    "升级/回滚按运维脚本相同顺序执行（停服→安装/校验→迁移→启动→健康检查）。",
            "versions": {"previous": RC_VERSION, "release": RELEASE_VERSION},
            "passed": passed,
            "failure": self.failure,
            "steps": self.steps,
            "checks": self.checks,
            "capacity": self.capacity,
        }
        if not self.args.keep_work:
            payload["workDirectory"] = "<已清理>"
        else:
            payload["workDirectory"] = str(self.work)
        RESULT_PATH.parent.mkdir(parents=True, exist_ok=True)
        RESULT_PATH.write_text(json.dumps(payload, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        return payload

    # ---------- 进程与容器 ----------
    def start_process(self, name: str, binary: Path, env: dict[str, str], cwd: Path) -> subprocess.Popen[str]:
        log_file = self.work / "logs" / f"{name}.log"
        log_file.parent.mkdir(parents=True, exist_ok=True)
        handle = log_file.open("w", encoding="utf-8")
        process = subprocess.Popen(
            [str(binary)],
            cwd=str(cwd),
            env={**os.environ, **env},
            stdout=handle,
            stderr=subprocess.STDOUT,
            stdin=subprocess.DEVNULL,
            text=True,
            start_new_session=True,
        )
        handle.close()
        self.processes.append((name, process, log_file))
        return process

    def stop_processes(self, names: set[str] | None = None) -> None:
        remaining: list[tuple[str, subprocess.Popen[str], Path]] = []
        for name, process, log_file in reversed(self.processes):
            if names is not None and name not in names:
                remaining.append((name, process, log_file))
                continue
            if process.poll() is None:
                log(f"停止进程 {name} (pid={process.pid})")
                try:
                    os.killpg(process.pid, signal.SIGTERM)
                except ProcessLookupError:
                    pass
                try:
                    process.wait(timeout=15)
                except subprocess.TimeoutExpired:
                    try:
                        os.killpg(process.pid, signal.SIGKILL)
                    except ProcessLookupError:
                        pass
                    process.wait(timeout=5)
        self.processes = list(reversed(remaining))

    def tail_logs(self) -> str:
        parts: list[str] = []
        for name, _, log_file in self.processes:
            if log_file.exists():
                content = log_file.read_text(encoding="utf-8", errors="replace")
                parts.append(f"--- {name} ---\n{content[-1500:]}")
        return "\n".join(parts)

    def start_postgres(self) -> None:
        log("启动 PostgreSQL 16-alpine 容器")
        run(
            [
                self.docker, "run", "-d", "--rm", "--name", self.pg_name,
                "-e", f"POSTGRES_USER={POSTGRES_USER}",
                "-e", f"POSTGRES_PASSWORD={POSTGRES_PASSWORD}",
                "-e", f"POSTGRES_DB={SOURCE_DB}",
                "-p", f"127.0.0.1:{self.pg_port}:5432",
                "postgres:16-alpine",
            ]
        )
        self.pg_started = True
        wait_until(
            "PostgreSQL 接受连接",
            lambda: run(
                [self.docker, "exec", self.pg_name, "pg_isready", "-U", POSTGRES_USER, "-d", SOURCE_DB],
                check=False,
            ).returncode == 0,
            timeout=60,
        )
        # 首次初始化过程中容器会临时启动再重启 PostgreSQL，psql 建库需重试直至稳定可用。
        self.run_psql_with_retry("postgres", f'CREATE DATABASE "{RESTORE_DB}" OWNER {POSTGRES_USER};')

    def run_psql(self, database: str, sql: str) -> str:
        result = run(
            [
                self.docker, "exec", "-e", f"PGPASSWORD={POSTGRES_PASSWORD}",
                self.pg_name, "psql", "-U", POSTGRES_USER, "-d", database, "-tAc", sql,
            ]
        )
        return result.stdout.strip()

    def run_psql_with_retry(self, database: str, sql: str, timeout: float = 30.0) -> str:
        deadline = time.monotonic() + timeout
        last_error = ""
        while time.monotonic() < deadline:
            result = run(
                [
                    self.docker, "exec", "-e", f"PGPASSWORD={POSTGRES_PASSWORD}",
                    self.pg_name, "psql", "-U", POSTGRES_USER, "-d", database, "-tAc", sql,
                ],
                check=False,
            )
            if result.returncode == 0:
                return (result.stdout or "").strip()
            last_error = (result.stderr or result.stdout or "").strip()
            time.sleep(0.5)
        raise RuntimeError(f"psql 重试失败：{sql}；最后错误：{last_error[-500:]}")

    def cleanup(self) -> None:
        self.stop_processes()
        if self.sink_proc is not None and self.sink_proc.poll() is None:
            self.sink_proc.terminate()
            try:
                self.sink_proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                self.sink_proc.kill()
        if self.pg_started:
            run([self.docker, "rm", "-f", self.pg_name], check=False, capture=True)
        if not self.args.keep_work:
            shutil.rmtree(self.work, ignore_errors=True)

    # ---------- 环境与安装 ----------
    def make_pg_wrappers(self) -> tuple[Path, Path]:
        bin_dir = self.work / "bin"
        bin_dir.mkdir(parents=True, exist_ok=True)
        dump_script = bin_dir / "pg_dump"
        restore_script = bin_dir / "pg_restore"
        dump_script.write_text(
            "#!/usr/bin/env bash\n"
            "set -euo pipefail\n"
            "out=\"\"\nargs=()\n"
            "while [ \"$#\" -gt 0 ]; do\n"
            "  case \"$1\" in\n"
            "    --file) out=\"$2\"; shift 2 ;;\n"
            "    *) args+=(\"$1\"); shift ;;\n"
            "  esac\n"
            "done\n"
            "export PGHOST=/var/run/postgresql PGPORT=5432\n"
            f"exec {self.docker} exec -e PGHOST -e PGPORT -e PGDATABASE -e PGUSER -e PGPASSWORD -e PGCONNECT_TIMEOUT {self.pg_name} pg_dump \"${{args[@]}}\" > \"$out\"\n",
            encoding="utf-8",
        )
        restore_script.write_text(
            "#!/usr/bin/env bash\n"
            "set -euo pipefail\n"
            "dump=\"\"\nargs=()\n"
            "for arg in \"$@\"; do\n"
            "  if [ -f \"$arg\" ]; then dump=\"$arg\"; else args+=(\"$arg\"); fi\n"
            "done\n"
            "export PGHOST=/var/run/postgresql PGPORT=5432\n"
            f"exec {self.docker} exec -i -e PGHOST -e PGPORT -e PGDATABASE -e PGUSER -e PGPASSWORD -e PGCONNECT_TIMEOUT {self.pg_name} pg_restore \"${{args[@]}}\" < \"$dump\"\n",
            encoding="utf-8",
        )
        for script in (dump_script, restore_script):
            script.chmod(0o755)
        return dump_script, restore_script

    def build_env(
        self,
        database: str,
        api_port: int,
        dicom_port: int,
        data_dir: Path,
        backup_dir: Path,
        wrappers: tuple[Path, Path],
    ) -> dict[str, str]:
        return {
            "Database__ConnectionString": (
                f"Host=127.0.0.1;Port={self.pg_port};Database={database};"
                f"Username={POSTGRES_USER};Password={POSTGRES_PASSWORD}"
            ),
            "Gateway__InstanceName": "ImagingFlow Gateway M8 Rehearsal",
            "Gateway__EnvironmentName": "Production",
            "Gateway__DataRootPath": str(data_dir),
            "Api__ListenUrl": f"http://127.0.0.1:{api_port}",
            "Storage__RootPath": str(data_dir / "storage"),
            "Storage__WarningFreePercent": "20",
            "Storage__CriticalFreePercent": "10",
            "Storage__RetentionDays": "90",
            "Storage__CleanupEnabled": "false",
            "Storage__AllowCleanupWithoutArchive": "false",
            "Backup__BackupRootPath": str(backup_dir),
            "Backup__PgDumpExecutablePath": str(wrappers[0]),
            "Backup__PgRestoreExecutablePath": str(wrappers[1]),
            "Backup__ProcessTimeoutSeconds": "120",
            "Auth__BootstrapAdminUser": ADMIN_USER,
            "Auth__BootstrapAdminPasswordHash": self.password_hash,
            "Dicom__ListenIpAddress": "127.0.0.1",
            "Dicom__ListenPort": str(dicom_port),
            "Dicom__AeTitle": "IMAGINGFLOW",
            "Dicom__DeliveryPollIntervalSeconds": "1",
            "Dicom__DeliveryMaxAttempts": "2",
            "Dicom__DeliveryRequestTimeoutSeconds": "5",
            "Delivery__BaseRetryDelaySeconds": "1",
            "Delivery__MaxRetryDelaySeconds": "5",
        }

    def write_env_file(self, path: Path, values: dict[str, str]) -> None:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text("".join(f"{key}={value}\n" for key, value in values.items()), encoding="utf-8")
        path.chmod(0o600)

    def read_env_file(self, path: Path) -> dict[str, str]:
        values: dict[str, str] = {}
        for raw in path.read_text(encoding="utf-8").splitlines():
            line = raw.strip()
            if not line or line.startswith("#") or "=" not in line:
                continue
            key, _, value = line.partition("=")
            values[key.strip()] = value.strip()
        return values

    def extract_package(self, archive: Path, name: str) -> Path:
        destination = self.work / "packages" / name
        if destination.exists():
            shutil.rmtree(destination)
        destination.mkdir(parents=True)
        run(["tar", "-xzf", str(archive), "-C", str(destination)])
        return destination

    def install_package(
        self,
        package_dir: Path,
        prefix: Path,
        config_dir: Path,
        data_dir: Path,
        backup_dir: Path,
        *extra: str,
    ) -> str:
        result = run(
            [
                "bash", str(package_dir / "install.sh"),
                "--prefix", str(prefix),
                "--config-dir", str(config_dir),
                "--data-dir", str(data_dir),
                "--backup-dir", str(backup_dir),
                "--no-systemd", "--skip-user", "--skip-start",
                *extra,
            ]
        )
        return result.stdout + result.stderr

    def run_migrate(self, prefix: Path, env: dict[str, str], label: str) -> str:
        binary = prefix / "current" / "api" / "ImagingFlow.Gateway.ApiHost"
        result = run([str(binary), "--migrate"], env={**os.environ, **env}, cwd=prefix / "current", timeout=180)
        return result.stdout + result.stderr

    def migration_state(self, database: str) -> dict[str, object]:
        count = self.run_psql(database, 'SELECT COUNT(*) FROM "__EFMigrationsHistory";')
        latest = self.run_psql(database, 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 1;')
        return {"count": int(count), "latest": latest}

    # ---------- HTTP / 认证 ----------
    def http_json(
        self,
        method: str,
        url: str,
        *,
        token: str | None = None,
        body: object | None = None,
        expect: tuple[int, ...] = (200,),
        opener: urllib.request.OpenerDirector | None = None,
    ) -> tuple[int, object]:
        headers = {"Accept": "application/json"}
        data: bytes | None = None
        if body is not None:
            data = json.dumps(body).encode("utf-8")
            headers["Content-Type"] = "application/json"
        if token:
            headers["X-Api-Key"] = token
        request = urllib.request.Request(url, data=data, headers=headers, method=method)
        try:
            response = opener.open(request, timeout=30) if opener else urllib.request.urlopen(request, timeout=30)
            status = response.status
            raw = response.read().decode("utf-8")
        except urllib.error.HTTPError as error:
            status = error.code
            raw = error.read().decode("utf-8", errors="replace")
            if status not in expect:
                raise RuntimeError(f"HTTP {status} {method} {url}: {raw[:1000]}") from error
        if status not in expect:
            raise RuntimeError(f"HTTP {status} {method} {url}: {raw[:1000]}")
        return status, json.loads(raw) if raw else None

    def login_and_create_token(self, api_url: str) -> str:
        jar = CookieJar()
        opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar))
        form = urllib.parse.urlencode({"username": ADMIN_USER, "password": ADMIN_PASSWORD}).encode("utf-8")
        request = urllib.request.Request(api_url + "/login", data=form, method="POST")
        with opener.open(request, timeout=30) as response:
            if response.status != 200:
                raise RuntimeError(f"登录失败：HTTP {response.status}")
        _, token_payload = self.http_json(
            "POST",
            api_url + "/api/v1/auth/tokens",
            opener=opener,
            body={"name": f"m8-rehearsal-{uuid.uuid4().hex[:6]}", "role": "admin", "expiresAt": None},
            expect=(201,),
        )
        token = token_payload.get("token") if isinstance(token_payload, dict) else None
        if not token:
            raise RuntimeError("未取得管理员 API token")
        return str(token)

    def wait_api_ready(self, api_url: str, timeout: float = 60.0) -> dict[str, object]:
        def probe():
            try:
                with urllib.request.urlopen(api_url + "/health/ready", timeout=5) as response:
                    if response.status == 200:
                        return json.loads(response.read().decode("utf-8"))
            except Exception:  # noqa: BLE001 - 启动期间允许暂不可用
                return None
            return None

        payload = wait_until(f"API ready：{api_url}", probe, timeout=timeout, interval=0.5)
        return payload if isinstance(payload, dict) else {}

    def start_api(self, name: str, prefix: Path, env: dict[str, str], api_url: str) -> dict[str, object]:
        log(f"启动 API {name}")
        self.start_process(
            f"api-{name}",
            prefix / "current" / "api" / "ImagingFlow.Gateway.ApiHost",
            env,
            prefix / "current",
        )
        return self.wait_api_ready(api_url)

    def start_worker(self, name: str, prefix: Path, env: dict[str, str], api_url: str, dicom_port: int) -> dict[str, object]:
        log(f"启动 Worker {name}")
        self.start_process(
            f"worker-{name}",
            prefix / "current" / "worker" / "ImagingFlow.Gateway.WorkerHost",
            env,
            prefix / "current",
        )
        wait_until(f"DICOM 监听端口 {dicom_port}", lambda: tcp_open("127.0.0.1", dicom_port), timeout=45)
        return wait_until(
            f"dicom_listener 健康（{name}）",
            lambda: self._ready_with_listener(api_url),
            timeout=45,
        )

    def _ready_with_listener(self, api_url: str) -> dict[str, object] | None:
        try:
            with urllib.request.urlopen(api_url + "/health/ready", timeout=5) as response:
                if response.status != 200:
                    return None
                payload = json.loads(response.read().decode("utf-8"))
                checks = payload.get("checks") or {}
                if str(checks.get("dicom_listener", "")).lower() == "healthy":
                    return payload
        except Exception:  # noqa: BLE001
            return None
        return None

    def start_sink(self) -> None:
        log("启动 DCMTK storescp 接收端")
        log_file = self.work / "logs" / "storescp.log"
        log_file.parent.mkdir(parents=True, exist_ok=True)
        handle = log_file.open("w", encoding="utf-8")
        self.sink_proc = subprocess.Popen(
            ["storescp", "-v", "-aet", "SINK", "-p", str(self.sink_port), "-od", str(self.sink_dir)],
            stdout=handle,
            stderr=subprocess.STDOUT,
            stdin=subprocess.DEVNULL,
            text=True,
        )
        handle.close()
        wait_until("storescp 监听端口", lambda: tcp_open("127.0.0.1", self.sink_port), timeout=30)

    def create_sample(self, name: str, sop: str, study: str, series: str, description: str) -> Path:
        dump_path = self.work / f"{name}.dump"
        dcm_path = self.work / f"{name}.dcm"
        dump_path.write_text(
            "(0008,0016) UI 1.2.840.10008.5.1.4.1.1.2\n"
            f"(0008,0018) UI {sop}\n"
            "(0008,0060) CS CT\n"
            f"(0008,1030) LO {description}\n"
            "(0010,0010) PN M8^REHEARSAL\n"
            "(0010,0020) LO M8-REHEARSAL-001\n"
            "(0020,000D) UI %s\n"
            "(0020,000E) UI %s\n"
            "(0028,0002) US 1\n"
            "(0028,0004) CS MONOCHROME2\n"
            "(0028,0010) US 2\n"
            "(0028,0011) US 2\n"
            "(0028,0100) US 8\n"
            "(0028,0101) US 8\n"
            "(0028,0102) US 7\n"
            "(0028,0103) US 0\n"
            "(7FE0,0010) OB 1\\2\\3\\4\n" % (study, series),
            encoding="utf-8",
        )
        run(["dump2dcm", str(dump_path), str(dcm_path)])
        if not dcm_path.exists() or dcm_path.stat().st_size == 0:
            raise RuntimeError(f"合成 DICOM 文件生成失败：{dcm_path}")
        return dcm_path

    def send_dicom(self, dcm_path: Path, dicom_port: int) -> str:
        result = run(
            ["storescu", "-v", "-aet", "M8SCU", "-aec", "IMAGINGFLOW", "127.0.0.1", str(dicom_port), str(dcm_path)],
            timeout=60,
        )
        output = result.stdout + result.stderr
        if "Success" not in output and "0x0000" not in output:
            raise RuntimeError(f"storescu 未返回 Success：{output[-1200:]}")
        return output

    def sink_files(self) -> list[Path]:
        return sorted(path for path in self.sink_dir.iterdir() if path.is_file() and path.stat().st_size > 0)

    def list_objects(self, api_url: str, token: str) -> list[dict[str, object]]:
        _, payload = self.http_json("GET", api_url + "/api/v1/objects?page=1&pageSize=200", token=token)
        return list(payload.get("items", []))

    def find_object_by_sop(self, api_url: str, token: str, sop: str, expected: int) -> dict[str, object]:
        def probe():
            items = self.list_objects(api_url, token)
            matches = [item for item in items if item.get("sopInstanceUid") == sop]
            if len(items) >= expected and len(matches) == 1:
                return matches[0]
            return None

        return wait_until(f"对象入索引 {sop}", probe, timeout=45)

    def find_job_for_object(self, api_url: str, token: str, object_id: str) -> dict[str, object]:
        _, payload = self.http_json(
            "GET", f"{api_url}/api/v1/jobs?objectId={object_id}&page=1&pageSize=50", token=token
        )
        items = list(payload.get("items", []))
        if not items:
            raise RuntimeError(f"对象 {object_id} 没有投递任务")
        return items[0]

    def wait_delivered(self, api_url: str, token: str, sop: str, expected_objects: int, expected_sink_files: int) -> dict[str, object]:
        obj = self.find_object_by_sop(api_url, token, sop, expected_objects)
        if obj.get("routingStatus") != "Routed":
            raise RuntimeError(f"对象路由状态异常：{obj}")
        object_id = str(obj["id"])
        job = wait_until(
            f"任务 Delivered（{sop}）",
            lambda: (
                lambda current: current if current.get("status") == "Delivered" else None
            )(self.find_job_for_object(api_url, token, object_id)),
            timeout=45,
        )
        wait_until(
            f"接收端文件数达到 {expected_sink_files}",
            lambda: len(self.sink_files()) >= expected_sink_files,
            timeout=30,
        )
        details = self.http_json("GET", f"{api_url}/api/v1/objects/{object_id}", token=token)[1]
        return {"object": details, "job": job, "sinkFileCount": len(self.sink_files())}

    def create_node_and_route(self, api_url: str, token: str) -> dict[str, object]:
        _, node = self.http_json(
            "POST",
            api_url + "/api/v1/nodes",
            token=token,
            body={
                "name": "M8 Rehearsal Sink",
                "aeTitle": "SINK",
                "host": "127.0.0.1",
                "port": self.sink_port,
                "role": "Remote",
                "enabled": True,
            },
            expect=(201,),
        )
        node_id = str(node["id"])
        echo_status, echo = self.http_json(
            "POST", f"{api_url}/api/v1/nodes/{node_id}/echo", token=token, expect=(200,)
        )
        _, route = self.http_json(
            "POST",
            api_url + "/api/v1/routes",
            token=token,
            body={
                "priority": 10,
                "conditions": json.dumps({"sourceAeTitle": "M8SCU"}),
                "destinationIds": [node_id],
                "enabled": True,
            },
            expect=(201,),
        )
        return {"nodeId": node_id, "routeId": str(route["id"]), "echoStatus": echo_status, "echo": echo}

    def create_backup(self, api_url: str, token: str) -> dict[str, object]:
        result = run(
            ["bash", str(ROOT / "scripts" / "ops" / "backup.sh")],
            env={**os.environ, "IMAGINGFLOW_API_URL": api_url, "IMAGINGFLOW_ADMIN_API_KEY": token},
            timeout=180,
        )
        backup = json.loads(result.stdout)
        backup_path = Path(str(backup["backupPath"]))
        manifest_path = backup_path / "manifest.json"
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
        file_checks: dict[str, bool] = {}
        for entry in manifest.get("files", []):
            file_path = backup_path / str(entry["fileName"])
            file_checks[str(entry["fileName"])] = (
                file_path.exists()
                and file_path.stat().st_size == int(entry["sizeBytes"])
                and sha256_file(file_path) == str(entry["sha256"])
            )
        return {
            "response": backup,
            "backupPath": str(backup_path),
            "backupId": str(backup["backupId"]),
            "manifest": manifest,
            "manifestFileChecks": file_checks,
            "manifestHash": sha256_file(manifest_path),
        }

    def restore_backup(self, api_url: str, token: str, backup_path: str, force: bool) -> dict[str, object]:
        command = ["bash", str(ROOT / "scripts" / "ops" / "restore.sh"), backup_path]
        if force:
            command.append("--force")
        result = run(
            command,
            env={**os.environ, "IMAGINGFLOW_API_URL": api_url, "IMAGINGFLOW_ADMIN_API_KEY": token},
            timeout=180,
        )
        return json.loads(result.stdout)

    def snapshot_spool_files(self, data_root: Path) -> dict[str, str]:
        objects_dir = data_root / "spool" / "objects"
        result: dict[str, str] = {}
        if not objects_dir.exists():
            return result
        for path in sorted(objects_dir.rglob("*")):
            if path.is_file():
                relative = path.relative_to(data_root).as_posix()
                result[relative] = sha256_file(path)
        return result

    def validate_storage_api(self, api_url: str, token: str, data_root: Path) -> dict[str, object]:
        status_code, storage_status = self.http_json("GET", api_url + "/api/v1/storage/status", token=token)
        _, policy = self.http_json("GET", api_url + "/api/v1/storage/policies", token=token)
        _, dry_run = self.http_json("POST", api_url + "/api/v1/cleanup/dry-run", token=token)
        thresholds = storage_status.get("thresholds") if isinstance(storage_status, dict) else {}
        usage = shutil.disk_usage(data_root)
        plan_studies_per_day = 150
        plan_avg_object_mb = 10
        plan_inflight_factor = 1.1
        plan_retention_days = 90
        plan_growth_factor = 1.3
        plan_emergency_gb = 1.0
        daily_gb = plan_studies_per_day * plan_avg_object_mb * plan_inflight_factor / 1024.0
        planned_gb = daily_gb * plan_retention_days * plan_growth_factor + plan_emergency_gb
        self.capacity = {
            "thresholdsFromApi": thresholds,
            "policyFromApi": policy,
            "volume": {
                "status": storage_status.get("status"),
                "receptionAllowed": storage_status.get("receptionAllowed"),
                "freePercent": storage_status.get("freePercent"),
                "capacityBytes": storage_status.get("capacityBytes"),
                "freeBytes": storage_status.get("freeBytes"),
                "spoolUsedBytes": storage_status.get("spoolUsedBytes"),
            },
            "hostDisk": {
                "totalBytes": usage.total,
                "freeBytes": usage.free,
                "freePercent": round(usage.free / usage.total * 100.0, 2) if usage.total else 0.0,
            },
            "dryRun": {
                "mode": dry_run.get("mode") if isinstance(dry_run, dict) else None,
                "status": dry_run.get("status") if isinstance(dry_run, dict) else None,
                "candidateCount": dry_run.get("candidateCount") if isinstance(dry_run, dict) else None,
                "deletedCount": dry_run.get("deletedCount") if isinstance(dry_run, dict) else None,
            },
            "planningModel": {
                "studiesPerDay": plan_studies_per_day,
                "avgObjectMiB": plan_avg_object_mb,
                "inflightFactor": plan_inflight_factor,
                "retentionDays": plan_retention_days,
                "growthFactor": plan_growth_factor,
                "emergencyReserveGiB": plan_emergency_gb,
                "dailyReceiveGiB": round(daily_gb, 2),
                "plannedCapacityGiB": round(planned_gb, 2),
                "formula": "日接收量 = 日均检查数 × 平均对象大小 × (1 + 并发在途系数)；"
                           "规划容量 = 日接收量 × 保留天数 × 增长系数 + 应急预留",
            },
            "checks": {
                "thresholdsMatchConfig": (
                    float(thresholds.get("warningFreePercent", -1)) == 20.0
                    and float(thresholds.get("criticalFreePercent", -1)) == 10.0
                    and int(thresholds.get("emergencyReserveBytes", 0)) == 268_435_456
                    and int(thresholds.get("initialReservationBytes", 0)) == 16_777_216
                    and int(thresholds.get("receiveGuardChunkBytes", 0)) == 4_194_304
                ),
                "warningGreaterThanCritical": float(thresholds.get("warningFreePercent", 0)) > float(thresholds.get("criticalFreePercent", 0)),
                "receptionAllowed": bool(storage_status.get("receptionAllowed")),
                "statusNormalOrWarning": storage_status.get("status") in ("Normal", "Warning"),
                "emergencyReserveBelowPlan": int(thresholds.get("emergencyReserveBytes", 0)) < int(planned_gb * 1024 ** 3),
                "reservationsBelowEmergency": int(thresholds.get("initialReservationBytes", 0)) < int(thresholds.get("emergencyReserveBytes", 0)),
                "receiveChunkBelowEmergency": int(thresholds.get("receiveGuardChunkBytes", 0)) < int(thresholds.get("emergencyReserveBytes", 0)),
                "policyRetention90": int(policy.get("retentionDays", 0)) == 90,
                "policyCleanupDisabled": policy.get("cleanupEnabled") is False and policy.get("allowCleanupWithoutArchive") is False,
                "dryRunCompletedNoDeletion": (
                    dry_run.get("mode") == "DryRun"
                    and dry_run.get("status") == "Completed"
                    and int(dry_run.get("deletedCount", -1)) == 0
                ),
            },
            "httpStatus": status_code,
        }
        return self.capacity

    def validate_invalid_storage_config_rejected(self, base_env: dict[str, str]) -> dict[str, object]:
        bad_env = dict(base_env)
        bad_env["Api__ListenUrl"] = f"http://127.0.0.1:{free_port()}"
        bad_env["Dicom__ListenPort"] = str(free_port())
        bad_env["Storage__WarningFreePercent"] = "10"
        bad_env["Storage__CriticalFreePercent"] = "20"
        result = run(
            [str(self.work / "prefix-source" / "current" / "api" / "ImagingFlow.Gateway.ApiHost")],
            env={**os.environ, **bad_env},
            timeout=60,
            check=False,
        )
        combined = (result.stdout or "") + (result.stderr or "")
        return {
            "exitCode": result.returncode,
            "rejected": result.returncode != 0 and "Invalid Storage configuration" in combined,
            "message": next((line for line in combined.splitlines() if "Invalid Storage configuration" in line), "")[:400],
        }

    # ---------- 主流程 ----------
    def rehearse(self) -> None:
        for command_name in ("docker", "curl", "tar", "python3", "dump2dcm", "storescu", "storescp"):
            if not shutil.which(command_name):
                raise RuntimeError(f"缺少演练所需命令：{command_name}")
        run([self.docker, "info"], check=True)

        release_archive = ROOT / "artifacts" / "release" / f"imagingflow-gateway-{RELEASE_VERSION}-linux-x64.tar.gz"
        if not release_archive.exists():
            log("生成 1.0.0 自包含原生发布包")
            run(["bash", str(ROOT / "scripts" / "ops" / "package-native-release.sh"), "--version", RELEASE_VERSION])
        rc_dir = self.work / "packages" / "release-artifacts"
        log("生成 1.0.0-rc.1 自包含原生发布包（用于 rc.N-1 → 1.0.0 升级/回滚演练）")
        run(
            [
                "bash", str(ROOT / "scripts" / "ops" / "package-native-release.sh"),
                "--version", RC_VERSION, "--output-dir", str(rc_dir), "--no-evidence",
            ]
        )
        rc_archive = rc_dir / f"imagingflow-gateway-{RC_VERSION}-linux-x64.tar.gz"
        for archive in (release_archive, rc_archive):
            if not archive.exists():
                raise RuntimeError(f"缺少发布包：{archive}")
            sha_file = archive.with_name(archive.name + ".sha256")
            if sha_file.exists():
                run(["sha256sum", "-c", sha_file.name], cwd=archive.parent)
        rc_pkg = self.extract_package(rc_archive, "rc")
        release_pkg = self.extract_package(release_archive, "release")
        self.record("packages", {
            "rc": {"archive": rc_archive.name, "sha256": sha256_file(rc_archive)},
            "release": {"archive": release_archive.name, "sha256": sha256_file(release_archive)},
        })

        self.start_postgres()
        wrappers = self.make_pg_wrappers()
        source_api_port, source_dicom_port = free_port(), free_port()
        source_api = f"http://127.0.0.1:{source_api_port}"
        source_prefix = self.work / "prefix-source"
        source_config = self.work / "config-source"
        source_data = self.work / "data-source"
        source_backup = self.work / "backup-source"

        stdout = self.install_package(
            rc_pkg, source_prefix, source_config, source_data, source_backup
        )
        current_target = (source_prefix / "current").resolve()
        template = source_config / "imagingflow.env"
        template_mode = stat.S_IMODE(template.stat().st_mode) if template.exists() else None
        self.step(
            "clean-install-rc1",
            current_target.name == RC_VERSION and template_mode == 0o600,
            installedRelease=current_target.name,
            configTemplateMode=oct(template_mode) if template_mode is not None else None,
            installOutput=stdout.strip()[-600:],
        )
        source_env = self.build_env(
            SOURCE_DB, source_api_port, source_dicom_port, source_data, source_backup, wrappers
        )
        source_env_file = source_config / "imagingflow.env"
        self.write_env_file(source_env_file, source_env)
        config_hash_before_upgrade = sha256_file(source_env_file)

        self.run_migrate(source_prefix, source_env, "rc1")
        migration_before = self.migration_state(SOURCE_DB)
        self.record("migrationBeforeUpgrade", migration_before)

        health_rc1 = self.start_api("source", source_prefix, source_env, source_api)
        health_rc1_worker = self.start_worker(
            "source", source_prefix, source_env, source_api, source_dicom_port
        )
        self.start_sink()
        token = self.login_and_create_token(source_api)
        auth = self.create_node_and_route(source_api, token)
        self.step(
            "rc1-start-and-config",
            health_rc1.get("status") in ("ready", "degraded")
            and health_rc1_worker.get("status") == "ready",
            startupApiHealth=health_rc1,
            apiHealth=health_rc1_worker,
            nodeAndRoute=auth,
        )

        sample1 = self.create_sample(
            "sample1",
            "1.3.6.1.4.1.55555.8.1.1",
            "1.3.6.1.4.1.55555.8.1.2",
            "1.3.6.1.4.1.55555.8.1.3",
            "M8 Rehearsal Baseline",
        )
        sample2 = self.create_sample(
            "sample2",
            "1.3.6.1.4.1.55555.8.2.1",
            "1.3.6.1.4.1.55555.8.2.2",
            "1.3.6.1.4.1.55555.8.2.3",
            "M8 Rehearsal Post Upgrade",
        )
        send1_output = self.send_dicom(sample1, source_dicom_port)
        delivered1 = self.wait_delivered(source_api, token, "1.3.6.1.4.1.55555.8.1.1", 1, 1)
        object1 = delivered1["object"]
        self.step(
            "rc1-dicom-end-to-end",
            len(self.sink_files()) >= 1 and object1.get("routingStatus") == "Routed",
            objectId=object1.get("id"),
            sopInstanceUid=object1.get("sopInstanceUid"),
            checksum=object1.get("sha256"),
            jobStatus=delivered1["job"].get("status"),
            storeScuOutput=send1_output.strip()[-400:],
        )

        wait_until(
            "存储状态接口可用",
            lambda: self.http_json("GET", source_api + "/api/v1/storage/status", token=token)[0] == 200,
            timeout=45,
        )
        capacity = self.validate_storage_api(source_api, token, source_data)
        invalid_storage = self.validate_invalid_storage_config_rejected(source_env)
        capacity["invalidConfigRejection"] = invalid_storage
        self.step(
            "capacity-planning-validation",
            all(bool(value) for value in capacity["checks"].values()) and bool(invalid_storage["rejected"]),
            checks=capacity["checks"],
            invalidConfigRejection=invalid_storage,
        )

        backup = self.create_backup(source_api, token)
        manifest = backup["manifest"]
        excluded = list(manifest.get("excludedItems", []))
        backup_ok = (
            all(backup["manifestFileChecks"].values())
            and manifest.get("migrationVersion") == migration_before["latest"]
            and str(manifest.get("applicationVersion", "")).startswith(RC_VERSION)
            and "dataprotection_key_ring" in excluded
            and "deident_mapping_data" in excluded
        )
        self.step(
            "pre-upgrade-backup",
            backup_ok,
            backupId=backup["backupId"],
            backupPath=backup["backupPath"],
            manifestSha256=backup["manifestHash"],
            migrationVersion=manifest.get("migrationVersion"),
            applicationVersion=manifest.get("applicationVersion"),
            manifestFileChecks=backup["manifestFileChecks"],
            excludedItems=excluded,
        )
        backup_spool_snapshot = self.snapshot_spool_files(source_data)
        shutil.copytree(source_data / "spool", self.work / "backup-spool" / "spool", dirs_exist_ok=True)

        # ---------- 升级 rc.1 → 1.0.0 ----------
        self.stop_processes({"api-source", "worker-source"})
        stdout = self.install_package(
            release_pkg, source_prefix, source_config, source_data, source_backup
        )
        current_after_upgrade = (source_prefix / "current").resolve()
        self.run_migrate(source_prefix, source_env, "release")
        migration_after_upgrade = self.migration_state(SOURCE_DB)
        config_hash_after_upgrade = sha256_file(source_env_file)
        health_release = self.start_api("source", source_prefix, source_env, source_api)
        health_release_worker = self.start_worker(
            "source", source_prefix, source_env, source_api, source_dicom_port
        )
        object1_after_upgrade = self.http_json(
            "GET", f"{source_api}/api/v1/objects/{object1['id']}", token=token
        )[1]
        send2_output = self.send_dicom(sample2, source_dicom_port)
        delivered2 = self.wait_delivered(source_api, token, "1.3.6.1.4.1.55555.8.2.1", 2, 2)
        object2 = delivered2["object"]
        self.step(
            "upgrade-rc1-to-1.0.0",
            current_after_upgrade.name == RELEASE_VERSION
            and config_hash_after_upgrade == config_hash_before_upgrade
            and migration_after_upgrade == migration_before
            and health_release.get("status") in ("ready", "degraded")
            and health_release_worker.get("status") == "ready"
            and object1_after_upgrade.get("id") == object1.get("id")
            and object2.get("routingStatus") == "Routed",
            installedRelease=current_after_upgrade.name,
            configPreserved=config_hash_after_upgrade == config_hash_before_upgrade,
            migrationBefore=migration_before,
            migrationAfter=migration_after_upgrade,
            startupHealth=health_release,
            health=health_release_worker,
            storeScuOutput=send2_output.strip()[-400:],
            installOutput=stdout.strip()[-400:],
        )

        spool_after_upgrade = self.snapshot_spool_files(source_data)
        extras_expected = sorted(set(spool_after_upgrade) - set(backup_spool_snapshot))

        # ---------- 回滚到 rc.1 + 恢复升级前备份 ----------
        self.stop_processes({"api-source", "worker-source"})
        rollback_stdout = run(
            [
                "bash", str(rc_pkg / "install.sh"),
                "--prefix", str(source_prefix),
                "--no-systemd", "--skip-user", "--skip-start",
                "--rollback", RC_VERSION,
            ]
        ).stdout
        current_after_rollback = (source_prefix / "current").resolve()
        self.run_migrate(source_prefix, source_env, "rc1-rollback")
        migration_after_rollback = self.migration_state(SOURCE_DB)
        health_rollback = self.start_api("source", source_prefix, source_env, source_api)
        health_rollback_worker = self.start_worker(
            "source", source_prefix, source_env, source_api, source_dicom_port
        )
        rollback_report = self.restore_backup(
            source_api, token, backup["backupPath"], force=True
        )
        objects_after_rollback = self.list_objects(source_api, token)
        rollback_matches = [item.get("id") for item in objects_after_rollback] == [object1.get("id")]
        self.step(
            "rollback-and-restore",
            current_after_rollback.name == RC_VERSION
            and migration_after_rollback == migration_before
            and health_rollback.get("status") in ("ready", "degraded")
            and health_rollback_worker.get("status") == "ready"
            and rollback_report.get("backupId") == backup["backupId"]
            and not rollback_report.get("missingFiles")
            and not rollback_report.get("checksumMismatches")
            and sorted(rollback_report.get("extraFiles", [])) == extras_expected
            and rollback_matches,
            rolledBackRelease=current_after_rollback.name,
            migrationState=migration_after_rollback,
            restoreReport=rollback_report,
            expectedExtraFiles=extras_expected,
            objectsAfterRollback=[item.get("id") for item in objects_after_rollback],
            startupHealth=health_rollback,
            health=health_rollback_worker,
            rollbackOutput=rollback_stdout.strip()[-400:],
        )

        # ---------- OPS-001：从备份恢复到全新空环境 ----------
        self.stop_processes({"api-source", "worker-source"})
        restore_api_port, restore_dicom_port = free_port(), free_port()
        restore_api = f"http://127.0.0.1:{restore_api_port}"
        restore_prefix = self.work / "prefix-restore"
        restore_config = self.work / "config-restore"
        restore_data = self.work / "data-restore"
        restore_backup_dir = self.work / "backup-restore"
        self.install_package(release_pkg, restore_prefix, restore_config, restore_data, restore_backup_dir)
        restore_env = self.build_env(
            RESTORE_DB, restore_api_port, restore_dicom_port, restore_data, restore_backup_dir, wrappers
        )
        restore_env_file = restore_config / "imagingflow.env"
        self.write_env_file(restore_env_file, restore_env)
        self.run_migrate(restore_prefix, restore_env, "restore-target")
        restore_migration = self.migration_state(RESTORE_DB)
        restore_health_initial = self.start_api("restore", restore_prefix, restore_env, restore_api)
        restore_worker_health = self.start_worker(
            "restore", restore_prefix, restore_env, restore_api, restore_dicom_port
        )
        restore_token = self.login_and_create_token(restore_api)
        self.stop_processes({"api-restore", "worker-restore"})
        shutil.copytree(self.work / "backup-spool" / "spool", restore_data / "spool", dirs_exist_ok=True)
        self.start_process(
            "api-restore",
            restore_prefix / "current" / "api" / "ImagingFlow.Gateway.ApiHost",
            restore_env,
            restore_prefix / "current",
        )
        restore_health_after_copy = self.wait_api_ready(restore_api)
        non_force_status, non_force_body = self.http_json(
            "POST",
            restore_api + "/api/v1/restore",
            token=restore_token,
            body={"backupPath": backup["backupPath"], "force": False},
            expect=(409,),
        )
        non_force_code = non_force_body.get("code") if isinstance(non_force_body, dict) else None
        restore_report = self.restore_backup(
            restore_api, restore_token, backup["backupPath"], force=True
        )
        restored_objects = wait_until(
            "恢复后对象索引可见",
            lambda: self.list_objects(restore_api, token),
            timeout=30,
        )
        restored_object = restored_objects[0] if len(restored_objects) == 1 else {}
        restored_checksum = None
        if restored_object:
            _, restored_object_detail = self.http_json(
                "GET", f"{restore_api}/api/v1/objects/{restored_object['id']}", token=token
            )
            restored_object = restored_object_detail
            restored_checksum = restored_object.get("sha256")
        restored_spool = self.snapshot_spool_files(restore_data)
        restore_ok = (
            restore_migration == migration_before
            and restore_health_initial.get("status") in ("ready", "degraded")
            and restore_worker_health.get("status") == "ready"
            and restore_health_after_copy.get("status") in ("ready", "degraded")
            and non_force_status == 409
            and non_force_code == "RESTORE_TARGET_NOT_EMPTY"
            and restore_report.get("backupId") == backup["backupId"]
            and not restore_report.get("missingFiles")
            and not restore_report.get("extraFiles")
            and not restore_report.get("checksumMismatches")
            and [item.get("id") for item in restored_objects] == [object1.get("id")]
            and restored_checksum == object1.get("sha256")
            and restored_spool == backup_spool_snapshot
        )
        self.step(
            "ops001-clean-environment-restore",
            restore_ok,
            startupHealth=restore_health_initial,
            workerHealth=restore_worker_health,
            healthAfterSpoolCopy=restore_health_after_copy,
            targetMigration=restore_migration,
            expectedNonForceCode=non_force_code,
            restoreReport=restore_report,
            restoredObjectId=restored_object.get("id"),
            restoredChecksum=restored_checksum,
            restoredSpoolFileCount=len(restored_spool),
            backupSpoolFileCount=len(backup_spool_snapshot),
        )

    def execute(self) -> int:
        try:
            self.rehearse()
        except Exception as exc:  # noqa: BLE001 - 记录失败证据后退出
            self.failure = f"{type(exc).__name__}: {exc}"
            logs = self.tail_logs()
            if logs:
                print(logs[-4000:], file=sys.stderr, flush=True)
            log(f"演练失败：{self.failure}")
        finally:
            self.cleanup()
            payload = self.write_result()
        log(f"证据已写入 {RESULT_PATH.relative_to(ROOT)}；passed={payload['passed']}")
        return 0 if payload["passed"] else 1


def main() -> int:
    parser = argparse.ArgumentParser(description="M8-T3 干净环境发布演练")
    parser.add_argument("--keep-work", action="store_true", help="保留临时工作目录用于排障")
    args = parser.parse_args()
    return Rehearsal(args).execute()


if __name__ == "__main__":
    sys.exit(main())
