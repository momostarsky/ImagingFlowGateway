# ImagingFlow Gateway V1.0 Installation and Deployment Guide

| Item | Details |
|---|---|
| Software version | ImagingFlow Gateway `1.0.0` (Git tag `v1.0.0`) |
| Deployment options | Linux x64 self-contained package + systemd (recommended); Docker Compose (alternative) |
| Intended readers | Implementation engineers, system administrators, database/network/security support staff |
| Companion documents | *Function Manual*, *User Manual* (same language folder) |

> **Security notice:** Replace all `<placeholders>` with site values. Never put passwords, database connection strings, API keys, TLS private keys, license files or real patient data in documents, chat or tickets. Validate the complete flow with synthetic data before connecting real clinical traffic under your data-governance process.

---

## 1. Choosing a Deployment Option

![Six-stage installation flow](../assets/install-flow.svg)

*Figure 1: Preparation, package verification, install, configuration, migration, start and health checks, then first sign-in and end-to-end validation.*

| Option | Best for | Advantages | Cautions |
|---|---|---|---|
| **Linux self-contained package + systemd (recommended)** | Production / hospital servers needing long-term service management | **No .NET runtime installation on target hosts**; dedicated `imagingflow` service user; systemd protection, logging, boot start; old version directories kept for rollback | Requires root/sudo for installation; host needs PostgreSQL 16+ and matching `pg_dump`/`pg_restore` |
| **Docker Compose** | Trials, demos, existing container platforms | One command starts PostgreSQL, migration, API and Worker; consistent environment | Manage images, volumes and backups; restrict management port access and never expose database ports to untrusted networks |

### 1.1 Architecture and Data Flow

![Overall architecture](../assets/architecture-overview.svg)

*Figure 2: Admin browsers use the management API; modalities send images over the DICOM port; metadata is stored in PostgreSQL; an optional mounted archive holds verified copies.*

### 1.2 Default Ports and Network Requirements

| Port / protocol | Default | Purpose | Recommendation |
|---|---|---|---|
| Management UI / API | `5080/TCP` (binds `127.0.0.1` by default) | Browser sign-in, REST API, health endpoints | Allow only management LAN/VPN/jump hosts; do not expose to the public Internet. When HTTPS is enabled, plan the listening and redirect ports together |
| DICOM | `11112/TCP` | Modality/sender C-ECHO and C-STORE | Allow only modality and destination PACS segments; when DICOM TLS is enabled, match peer port and certificates |
| PostgreSQL | `5432/TCP` | Gateway database access | Database must stay on internal/local networks; **never** expose to untrusted networks; Compose deployments should remove or restrict the `5432` mapping |

> The native package defaults to `Api__ListenUrl=http://127.0.0.1:5080/`. **You must change it explicitly** (for example `http://<server-LAN-IP>:5080` or `http://0.0.0.0:5080`) and enforce host firewall/VPN rules before browser users can connect. If a reverse proxy terminates HTTPS, follow proxy binding and source-restriction guidance.

---

## 2. Pre-Installation Preparation

### 2.1 Host and Dependency Checklist

| Check | Requirement / recommendation | How to verify |
|---|---|---|
| OS | Supported Linux x64 distribution with systemd; Windows native host is not verified — prefer WSL2/Docker | `uname -m`, `systemctl --version` |
| CPU / memory | Trial: ≥2 vCPU / 4 GB. Production: size by modality count, concurrency and exports; typically start at 4 vCPU / 8 GB | Monitor actual load and adjust |
| Time sync | Enable NTP/chrony; accurate time matters for certificates, tokens and audit | `timedatectl` |
| PostgreSQL | 16 or later, dedicated database and least-privilege account, UTF-8, separate storage/backup planning | `psql --version`, `SELECT version();` |
| DB client tools | Native install needs `pg_dump` and `pg_restore` compatible with the server major version | `pg_dump --version`, `pg_restore --version` |
| Disk | Separate Spool data volume and backup volume; RAID10 (performance + redundancy) or RAID6 + hot spare recommended; XFS/ext4 mounted with `noatime`; keep 5–10% for OS/metadata and configure an adequate emergency reserve | `lsblk`, `df -h`, mount options |
| Privileges | root/sudo for install; runtime user `imagingflow` cannot log in interactively (created by installer) | `id imagingflow` |
| Network | Connectivity to senders, destination PACS and database; host firewall opens only required ports | `nc -vz <host> <port>` or site-standard tool |
| Certificates (if TLS) | CA-issued server certificate and private key, CA chain, SAN containing actual DNS/IP address | `openssl x509 -in cert.pem -noout -text` |
| Archive (optional) | Mounted SMB/NFS share with sufficient capacity and permissions | Verify mount and writability |

> **Capacity planning is mandatory** before go-live. See section 4 and the storage diagram.

### 2.2 Database Preparation (Example)

```sql
CREATE ROLE imagingflow LOGIN PASSWORD '<strong-random-password>';
CREATE DATABASE imagingflow_gateway OWNER imagingflow ENCODING 'UTF8';
\c imagingflow_gateway
-- If a migration needs extensions, let the DBA assess and grant only what is required.
```

Connection string example (never commit to Git or documentation):

```text
Host=<db-host>;Port=5432;Database=imagingflow_gateway;Username=imagingflow;Password=<strong-random-password>
```

### 2.3 Verify the Release Package

Deliverables normally include:

- `imagingflow-gateway-1.0.0-linux-x64.tar.gz` and `.sha256`
- `sbom-1.0.0.json` (CycloneDX dependency inventory for supply-chain review)
- Docker images (when delivered)

On the target host:

```bash
sha256sum -c imagingflow-gateway-1.0.0-linux-x64.tar.gz.sha256
mkdir -p /tmp/ifgw-release
tar -xzf imagingflow-gateway-1.0.0-linux-x64.tar.gz -C /tmp/ifgw-release
```

> If the checksum does not match the delivery record, **stop** and contact the vendor; do not modify the package. The bundled `manifest.json` allows per-file size and SHA-256 verification.

---

## 3. Native Self-Contained Installation (Recommended)

### 3.1 Installation Steps

```bash
# 1) Verify and extract the package (section 2.3), then enter the extracted directory
cd /tmp/ifgw-release

# 2) First install: creates user/directories and installs systemd units.
#    --skip-start lets you finish configuration and migration first.
sudo bash install.sh --skip-start

# 3) Edit the configuration template (must be 0600)
sudo vi /etc/imagingflow/imagingflow.env
```

Default locations (override with `--prefix`, `--config-dir`, `--data-dir`, `--backup-dir`, `--user`):

| Directory / file | Default | Notes |
|---|---|---|
| Release directory | `/opt/imagingflow/releases/1.0.0/` | Self-contained API/Worker and ops scripts; old releases remain for rollback |
| Current link | `/opt/imagingflow/current` | Points to the active release |
| Environment file | `/etc/imagingflow/imagingflow.env` | Mode `0600`; includes database connection and secret-class settings |
| Data root | `/var/lib/imagingflow` | Spool (`spool/`), export area and similar data; size the dedicated disk accordingly |
| Backup directory | `/var/backups/imagingflow` | Backups and manifests; keep separate from data and copy off-host |
| systemd services | `imagingflow-api.service`, `imagingflow-worker.service` | Run as `imagingflow` under systemd protections |

### 3.2 Environment Configuration Example (`/etc/imagingflow/imagingflow.env`)

> Replace placeholders; never copy real secrets into documentation. Set permissions after editing: `sudo chown root:root /etc/imagingflow/imagingflow.env && sudo chmod 600 /etc/imagingflow/imagingflow.env`. Production should inject secrets from a secret/config management system.

```bash
# Basics
Gateway__DataRootPath=/var/lib/imagingflow
Database__ConnectionString=Host=<db-host>;Port=5432;Database=imagingflow_gateway;Username=imagingflow;Password=<strong-random-password>

# Management/API: loopback-only by default; configure LAN binding and firewall for site access
Api__ListenUrl=http://<server-LAN-IP>:5080

# Initial administrator (only takes effect when the database has no users; remove after sign-in/account setup)
Auth__BootstrapAdminUser=admin
Auth__BootstrapAdminPasswordHash=<PBKDF2 hash, see section 3.3>

# Used by ops scripts against the management API; high privilege, store safely.
# An admin API token issued in Settings can also be used.
IMAGINGFLOW_ADMIN_API_KEY=<high-entropy-random-admin-token>

# Capacity protection thresholds (percent free; Warning must be > Critical)
Storage__WarningFreePercent=20
Storage__CriticalFreePercent=10
Storage__EmergencyReserveBytes=1073741824

# Backup tools (match PostgreSQL major version)
Backup__BackupRootPath=/var/backups/imagingflow
Backup__PgDumpExecutablePath=/usr/bin/pg_dump
Backup__PgRestoreExecutablePath=/usr/bin/pg_restore
```

Optional settings:

- **Archive** — configure the mounted archive directory, sync window, minimum object age, batch limits and cleanup policy. Cleanup is OFF by default; enable archive verification first and evaluate cleanup separately.
- **Research export** — set `Research__MappingKeyPath` to a 32-byte mapping key file readable only by the service user. **This key is not included in ordinary backups**; back it up and rotate it separately or existing export mappings cannot be decrypted.
- **License** — `Licensing__LicenseFilePath=/etc/imagingflow-gateway/license.json`, read-only file; `Licensing__GracePeriodDays` defaults to 30. It affects commercial features only and never gates core safety or reception/delivery.
- **DICOM compatibility** — implementation engineers should evaluate legacy compatibility switches against actual devices, validate in a test environment and roll out gradually.

### 3.3 Initial Administrator Password Hash

Plain-text passwords are not stored. Configure the initial administrator using a PBKDF2-SHA256 hash (`PBKDF2$SHA256$210000$<saltBase64>$<hashBase64>`). Run this on the implementer’s workstation; input is hidden and not written to shell history:

```bash
python3 - <<'PY'
import base64, getpass, hashlib, os
password = getpass.getpass("Initial admin password: ").encode("utf-8")
salt = os.urandom(16)
digest = hashlib.pbkdf2_hmac("sha256", password, salt, 210000, dklen=32)
print(f"PBKDF2$SHA256$210000${base64.b64encode(salt).decode()}${base64.b64encode(digest).decode()}")
PY
```

Put the output into `Auth__BootstrapAdminPasswordHash`. After the first sign-in, review/create accounts in Settings, then remove or replace the bootstrap values and restart the service. **Password rules:** minimum 8 characters; a random passphrase of 12+ characters is recommended.

### 3.4 Database Migration and Start

```bash
# Run migrations with the same database connection string used by the service (in an announced window)
sudo -u imagingflow env GATEWAY_DB_CONNECTION='Host=<db-host>;Port=5432;Database=imagingflow_gateway;Username=imagingflow;Password=<strong-random-password>' \
  /opt/imagingflow/current/api/ImagingFlow.Gateway.ApiHost --migrate

# Enable and start services
sudo systemctl enable --now imagingflow-api.service imagingflow-worker.service
sudo systemctl status imagingflow-api.service imagingflow-worker.service --no-pager
```

> `install.sh` without `--skip-start` enables and starts the services, but **the database must already be migrated and the env file valid**, otherwise startup fails. Use the bundled `scripts/ops/upgrade.sh` and `rollback.sh` for upgrades and rollbacks (section 7).

### 3.5 Health Checks and First Validation

```bash
# Liveness: expect 200
curl -sS -i http://<server-LAN-IP>:5080/health/live

# Readiness: expect status=ready and database/spool/dicom_listener all healthy
curl -sS http://<server-LAN-IP>:5080/health/ready

# If HTTPS is enabled (replace port and CA path)
curl --cacert /etc/imagingflow/certs/ca.crt \
  --resolve <server-fqdn>:<HTTPS-port>:127.0.0.1 \
  https://<server-fqdn>:<HTTPS-port>/health/live
```

Sign in at `http://<server-LAN-IP>:5080/login` (or the HTTPS address), then:

1. Under **Nodes**, add a destination PACS/SCP (AE Title, IP, port, `role=Remote`; enable TLS if configured).
2. Run **C-ECHO** on the node; confirm `success=true` and status code 0.
3. Under **Routes**, create and enable a rule (for example source AE Title = `<modality-AE>` → destination node).
4. Send one **synthetic CT object** using DCMTK `storescu` or a test device; confirm receive success, stored object, `Delivered` transfer job and the file arriving at the destination receiver.
5. Check the **Storage** page shows `Normal` with sufficient free space and **Audit logs** record the actions.

---

## 4. Storage Configuration, Capacity Planning and Management

![Storage protection traffic light](../assets/storage-protection.svg)

*Figure 3: Normal/Warning/Critical free-space zones, recovery hysteresis, default guard values and the sizing example.*

### 4.1 Four Storage Areas in Plain Language

| Area | Analogy | Purpose | If lost |
|---|---|---|---|
| Spool (`spool/` under data root) | Front-desk in-tray | Holds received DICOM files awaiting delivery or archive | Undelivered or unarchived images are lost |
| PostgreSQL | Index catalogue and task ledger | Object locations, jobs, policies, audit records | System cannot reliably query or deliver |
| Backup directory (copy off-host) | Safe copy | Database dump, redacted config snapshot, checksum manifest | Hard to recover from failed upgrade or mistakes |
| Mounted remote archive (optional) | Remote warehouse | Verified archive copies | Does not stop current reception, but affects cleanup and historical restore |

### 4.2 Capacity Estimation (Calculator-Friendly)

1. **Daily volume** ≈ exams/day × average study size × 1.1 (in-flight/retry headroom).
2. **Planned capacity** ≈ daily volume × retention days (default 90) × 1.3 (growth margin) + emergency reserve (1–5 GiB recommended).
3. **Example** — 150 exams/day × 10 MiB × 1.1 = **1.61 GiB/day**; 1.61 × 90 × 1.3 + 1 GiB ≈ **189.53 GiB**.

Also allow for RAID usable capacity, filesystem/system overhead (reserve 5–10%), export/archive temporary space and future modality/exam growth. Keep Spool, database and backups on separate volumes.

### 4.3 Thresholds, Reserves and Protection Behavior

| Setting / concept | Default | Meaning and recommendation |
|---|---|---|
| Warning threshold `Storage__WarningFreePercent` | `20`% | Below this enters `Warning`: reception continues, but archive/expansion must be scheduled immediately |
| Critical threshold `Storage__CriticalFreePercent` | `10`% | Below this enters `Critical`: reception stops and the sender receives an explicit failure; admin action required |
| Emergency reserve `Storage__EmergencyReserveBytes` | `268435456` (256 MiB) | Safety cushion for system/metadata; production recommends 1–5 GiB based on volume size and write rate |
| Initial / increment reservation | 16 MiB / 16 MiB | Pre-check reservation for C-STORE to prevent concurrent writes filling the disk; normally keep defaults |
| Receive guard chunk | 4 MiB | Chunked free-space check during writes to prevent mid-object exhaustion |
| Monitor interval | 10 s | Probes volume free space; probe failure enters `Offline` and stops reception |
| Retention days | 90 days | Cleanup policy only applies to eligible objects; not “delete as soon as age expires” |
| Automatic cleanup | OFF by default | Enable only after archive and restore are proven reliable; **never force cleanup without Verified copies** |

**State machine:** `Normal` → (free < 20%) `Warning` → (free < 10%) `Critical` → (space freed and hysteresis met: Critical+5% and free bytes ≥ minimum free + emergency reserve + buffer) `Recovery` → `Normal`. Probe/volume failure enters `Offline`, with reception disabled.

**Operations:**

- After changing thresholds/reserves, update and restart both API and Worker. **Warning must be greater than Critical**; invalid configuration stops startup with a clear log error (for example `Invalid Storage configuration: Storage:WarningFreePercent must be greater than CriticalFreePercent.`).
- Use the **Storage** page to inspect state, rejection reasons and policy, and run **dry-run** to evaluate cleanup candidates (dry-run deletes nothing).
- On Warning, contact IT to expand or archive. On Critical, free/expand capacity first; never hand-delete `spool/` files or database rows. Confirm the state returns to `Normal` afterwards.
- Back up before configuration changes; test cleanup changes in a test environment or dry-run and record the change.

---

## 5. Certificate and TLS Security Configuration

![Certificate and TLS channels](../assets/tls-certificates.svg)

*Figure 4: Admin HTTPS and DICOM TLS/mTLS channels, configuration points, certificate requirements and rotation cautions.*

### 5.1 Admin HTTPS (Browser ↔ Management API)

1. Obtain a CA-issued server certificate whose SAN covers the actual DNS name or IP; the private key must match.
2. Place the certificate in a controlled directory (for example `/etc/imagingflow/certs/`): PEM containing certificate and private key in one file, or password-protected PKCS#12/PFX. Owner is the service account, permission `0600`/`0640`. **Never** put it in the data root, backup directory, config snapshot directory or source repo.
3. Configure `imagingflow.env`:

```bash
Api__ListenUrl=https://<server-fqdn-or-IP>:<HTTPS-port>
Security__Https__CertificatePath=/etc/imagingflow/certs/server.pem
# For PFX/PKCS#12:
# Security__Https__CertificatePassword=<certificate password, injected only via env/secret manager>
Security__Https__RequireHttps=true
Security__Https__HttpRedirectPort=5080
Security__Https__HstsEnabled=true
```

4. With `RequireHttps=true`, the same port cannot serve both TLS and plaintext: Kestrel binds a separate HTTP port (default 5080) returning `307` redirects. Allow that port in the firewall and ensure `HttpRedirectPort` does not conflict with the HTTPS port. If a reverse proxy terminates TLS, perform HTTP-to-HTTPS redirects at the proxy to avoid redirect loops.
5. Restart `imagingflow-api.service`. Startup strictly validates the certificate, private-key match and local TLS handshake; failures exit non-zero with a readable error and never print the password. **There is no “skip certificate validation” switch.**
6. Rotation: write a temp file with correct permissions, atomically `mv` it into place, restart the API service, and verify chain/expiry/access. Schedule renewal 30 days ahead and complete replacement at least 7 days before expiry.

### 5.2 DICOM TLS / mTLS (Modality ↔ Gateway ↔ Destination PACS)

Configure `Security:Tls` in `imagingflow.env` (example):

```bash
Security__Tls__Enabled=true
Security__Tls__CertificatePath=/etc/imagingflow/certs/dicom-server.pfx
Security__Tls__CertificatePassword=<certificate password, injected only via secret management>
Security__Tls__TrustedCaPath=/etc/imagingflow/certs/ca.crt
Security__Tls__RequireClientCertificate=true    # optional: require and validate peer certificates (mTLS)
Security__Tls__Protocols__0=Tls12
Security__Tls__Protocols__1=Tls13
# Optional: AllowedThumbprints allow-list, CertificateRotationCheckIntervalSeconds, etc. per release docs
```

- Set `UseTls=true` on each destination node as appropriate; the destination certificate hostname/SAN must validate.
- Keep certificate/CA permissions readable only by the service account; protocols are limited to TLS 1.2/1.3; no validation-bypass option exists.
- DICOM TLS checks certificate rotation periodically: a valid replacement can switch over automatically; failed rotation keeps the previous certificate, raises a critical alert and requires manual attention. Use the exact key names and supported formats from the delivered package documentation.
- Before go-live, test a TLS handshake/send with DCMTK or a test device and confirm no certificate errors on either side. Stop on any certificate warning; never bypass validation.

### 5.3 Certificate Operations Checklist (Print for the Wall)

- [ ] CA-issued certificate, correct SAN, unexpired; private key has minimum permissions
- [ ] Admin HTTPS and DICOM TLS (if enabled) each tested successfully
- [ ] NTP time sync healthy (validity checks depend on accurate time)
- [ ] Renewal calendar: renew 30 days ahead, replace and validate 7 days before expiry
- [ ] Never send private keys/passwords in email or chat; never include them in backup archives
- [ ] Rotate certificates and passwords immediately on staff departure, machine replacement or suspected exposure, and audit the change

---

## 6. Docker Compose Deployment (Alternative)

```bash
cp .env.example .env
# Edit .env: strong PostgreSQL password, GATEWAY_API_PORT, volume paths, backup path, site name, etc.
# Never commit real passwords to Git; restrict .env permissions.

docker compose up -d --build
docker compose ps
docker compose logs --tail=100 migrate api worker
```

- Compose includes `postgres`, a one-shot `migrate` service (`--migrate`, expected exit 0), `api` and `worker`; `api`/`worker` wait for successful migration.
- Health checks: `api` probes `/health/live`; `worker` checks the Worker process. After first start, verify `http://<server-IP>:<GATEWAY_API_PORT>/health/ready`.
- Persistence: use named volumes or bind mounts for PostgreSQL data, Spool and backup directories; back up before upgrades.
- Non-root: images run as non-root UID 1654. Grant mounted directories appropriate write permissions, never world-writable.
- Network security: default mappings can expose API and database ports on all host interfaces. **Restrict access with host firewall/security groups**, and remove or restrict the `5432` mapping. Place the management API behind a controlled reverse proxy/VPN when possible.
- Offline sites: prepare images/packages in a connected environment, then distribute via `docker save`/`docker load` or an internal registry. The target must be able to pull `postgres:16-alpine`; the vendor can supply mirrored images if Docker Hub is restricted.

---

## 7. Backup, Upgrade and Rollback

![Backup and restore flow](../assets/backup-restore.svg)

*Figure 5: Backup captures database, redacted config and checksum manifest. Restore targets an empty environment by default; non-empty targets need explicit force. Always review the consistency report.*

### 7.1 Backup (OPS-001)

```bash
# Use an admin API token; do not leave secrets in shell history/logs
IMAGINGFLOW_ADMIN_API_KEY=<admin-API-token> bash scripts/ops/backup.sh
```

- Backup directory: `<BackupRootPath>/<UTC-timestamp>-<short-id>/` with `database.dump`, `config.json` (redacted) and `manifest.json` (versions, file sizes, SHA-256, exclusions).
- Excluded by design: DataProtection key ring and de-identification mapping data. Back up/protect the relevant key material **separately** under your key-management policy.
- Recommended: at least daily, copy off-host; always before upgrades or config changes; periodically rehearse restore in an isolated environment and record results.
- `backup.sh` requires `pg_dump` and database read privileges; credentials are passed via environment variables, not command-line arguments or logs.

### 7.2 Upgrade (OPS-002)

The bundled upgrade script reads `/etc/imagingflow/imagingflow.env` (requires `Api__ListenUrl`, `Database__ConnectionString` and an admin key):

```bash
# 1) Install the new release directory and switch current, keeping the old version for rollback
sudo bash /tmp/ifgw-1.0.0/install.sh --skip-start --no-systemd   # illustrative; follow package instructions
# 2) Backup, stop services, migrate, start and wait for /health/ready
IMAGINGFLOW_ADMIN_API_KEY=<admin-API-token> sudo -E bash scripts/ops/upgrade.sh
```

After upgrading, verify service logs, `/health/ready=ready`, existing objects remain queryable, a synthetic object is delivered, and Storage is normal. On failure the script leaves services stopped and prompts for rollback; never skip the backup or force an old schema to start.

### 7.3 Rollback and Restore

- **Principle:** migrations move forward only. If a new schema is not backward-compatible, rollback means switching back to the previous release and restoring the pre-upgrade backup. Never manually edit tables to “downgrade”.
- **Non-empty protection:** restoring into a non-empty database without explicit `--force` returns `409 RESTORE_TARGET_NOT_EMPTY` to protect existing data. Only authorized staff should force-restore after confirmation.
- **Post-restore review:** every item in `missingFiles`, `extraFiles` and `checksumMismatches` requires human review. Spool files created after the backup appear under `extraFiles` and are **not silently deleted**; decide deliberately whether to keep them.
- Restore example:

```bash
bash scripts/ops/restore.sh <backup-directory-or-path> --force
```

- For full rollback (release + database + verification), follow `scripts/ops/rollback.sh` and the migration guide in the package; afterwards verify sign-in, objects, Spool consistency and one test delivery.

---

## 8. Offline License Activation (Commercial Features)

1. Obtain the offline-signed License JSON. **Do not reformat the file**; the signature covers the raw `payload` JSON bytes.
2. Copy it to a controlled path (for example `/etc/imagingflow-gateway/license.json`), owned appropriately and read-only (e.g. `chmod 440` or `0400`). Do not store it in the data root, backup directory or source repository.
3. Set `Licensing__LicenseFilePath=/etc/imagingflow-gateway/license.json` (optional `Licensing__GracePeriodDays`, default 30) and restart API and Worker.
4. After sign-in, check license status or call `GET /api/v1/license` (Reader or above) and confirm `status=valid`. For renewal, atomically replace the file; it reloads on the next evaluation without restart as long as permissions and raw format remain intact.
5. After grace expiry, commercial features become read-only/disabled with alerts; **core reception, storage, capacity protection, routing, cleanup protection and de-identification validation are unaffected by license state**. Offline licenses cannot be revoked online; never forge or edit them.

---

## 9. Go-Live Acceptance Checklist

| Phase | Check | Pass criteria |
|---|---|---|
| Pre-install | Host, time sync, PostgreSQL, ports, disk sizing, backup space, certificates, DB account | Checklist completed and signed |
| Install | Package SHA-256, `install.sh`, env permissions, migration, systemd | Verification passed; services active and ready |
| Health & login | `/health/live`, `/health/ready`, admin sign-in, separated accounts/roles | `ready`; all three dependencies `healthy`; no shared admin account |
| End-to-end | Node C-ECHO, route match, synthetic CT C-STORE, job Delivered, destination file check | Sender success; correct object/job state; checksums match |
| Capacity | Storage Normal, thresholds, dry-run, invalid-threshold startup rejection (test env) | Sensible thresholds; dry-run deletes nothing; explicit config errors |
| Security | TLS (if enabled), audit logs, redacted diagnostics, no secrets/PHI in logs | Certificate validation passes; no leakage |
| Backup/restore | Take a backup, record ID, rehearse restore in a test/isolated environment | Report reviewed; missing/checksum mismatches empty or explained |
| Handover | These manuals, release notes, certificate renewal plan, backup and escalation contacts | Delivered and training completed |

> Local/pre-production installation and drills do not replace customer-site acceptance. On-site modality/PACS integration, endurance tests, power-loss/reboot tests and customer data approvals must be completed and recorded per project plan.

---

## 10. Daily Operations and Troubleshooting Quick Reference (IT)

| Symptom | First checks | Actions |
|---|---|---|
| Service will not start | `journalctl -u imagingflow-api -u imagingflow-worker -n 200`; config validation errors | Common causes: database connection, unmigrated DB, certificate validation, invalid threshold order; fix per logs, never disable validation |
| Web page times out | `ss -lntp` for 5080/configured port; firewall; is `Api__ListenUrl` still `127.0.0.1`? | Configure LAN binding, restrict firewall origins, use VPN/jump host |
| Health `degraded` | Component fields in `/health/ready` (`database`/`spool`/`dicom_listener`); relevant logs | Fix DB connectivity, Spool mount/permissions or DICOM port/certificate/Worker accordingly |
| Modality send fails | AE Title match, port 11112, Storage Critical/Offline, DICOM TLS | Fix AE/firewall/tls settings; free space on Critical; never hand-delete Spool files |
| Received but not delivered | Route enabled and conditions match, destination C-ECHO, target credentials/TLS, queue state | Fix destination then retry; handle Dead Letter with a record |
| Disk Warning/Critical | `df -h`, mounts, inode usage, Storage page | Expand/archive first; confirm return to Normal; keep cleanup off/dry-run until proven |
| Backup fails | `pg_dump`/`pg_restore` present and compatible, backup permissions/space, admin key, DB connection | Fix tools/space/permissions, retry, record backup ID |
| Certificate alert/expiry | Expiry, SAN, CA chain, NTP, private-key permissions, rotation logs | Replace atomically in a maintenance window and restart API; check DICOM TLS rotation logs; never bypass validation |

---

## 11. Reference Material

- [Function Manual](Function-Manual.md) · [User Manual](User-Manual.md)
- Repository technical documents (a subset ships in the package): `docs/deployment.md`, `docs/operations.md`, `docs/migration-guide.md`, `docs/storage-capacity-planning.md`, `docs/troubleshooting.md`, `docs/licensing.md`, `docs/security.md`, `docs/known-issues.md`
- Other languages: `../zh-CN/安装部署手册.md`, `../es/Manual-de-Instalación-y-Despliegue.md`
