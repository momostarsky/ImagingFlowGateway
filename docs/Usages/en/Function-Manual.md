# ImagingFlow Gateway V1.0 Function Manual

| Item | Details |
|---|---|
| Product | ImagingFlow Gateway — reliable medical image receiving and forwarding gateway |
| Document version | 1.0 (software version `1.0.0`, Git tag `v1.0.0`) |
| Intended readers | Customer management, imaging/IT business owners, project and procurement reviewers, implementation and operations staff |
| Companion documents | *Installation and Deployment Guide*, *User Manual* (same language folder) |
| Notice | This document describes software functions, boundaries and entry points. It does not constitute a legal opinion, certification, or clinical diagnosis conclusion. |

> **In one sentence:** ImagingFlow Gateway is a **reliable relay** between imaging devices (senders) and the destination PACS: it safely accepts each image first, then delivers it according to configured rules. When disk space is unsafe, it rejects clearly instead of pretending success. Optional archive and research de-identification export follow a strict “verify-before-act” principle.

---

## 1. Purpose and Value

CT, MR, DR, ultrasound and other modalities normally send images directly to PACS. Network interruptions, PACS maintenance, full disks or device retransmission problems cause lost or duplicate studies and make troubleshooting difficult.

ImagingFlow Gateway sits between senders and destinations and addresses four problems:

1. **Reliable intake** — persist the file safely in local Spool and record its index before returning success; storage or database errors produce an explicit failure, not a false success.
2. **Reliable delivery** — route by configurable rules (e.g. source AE Title or modality), retry failures automatically, and allow retry, pause, resume or cancel with full visibility.
3. **Controlled operations** — a browser console shows nodes, routes, transfers, objects, storage state and audit logs; disk pressure is detected early and protected automatically.
4. **Safe expansion** — optional remote archive, cleanup, research filtering and de-identified export use conservative defaults, verification before cleanup and clear audit trails.

![ImagingFlow Gateway overall architecture](../assets/architecture-overview.svg)

*Figure 1: Overall architecture. Modalities (DICOM SCU) send to the gateway (listener, Spool, routing and delivery, background workers, management API/console); metadata lives in PostgreSQL; delivery goes to the destination PACS/SCP. Dashed paths show database, management and optional archive connections.*

---

## 2. End-to-End Processing of One DICOM Object

![Reliable workflow for one DICOM object](../assets/workflow-receive-route.svg)

*Figure 2: Six stages from receive to delivery, followed by the optional archive, cleanup and restore lifecycle.*

1. **Receive** — the gateway accepts C-ECHO (connectivity test) and C-STORE (image objects) on the DICOM port (default `11112`), validates the calling AE Title and, if configured, uses DICOM TLS.
2. **Capacity guard** — Spool free space and protection state are checked. Normal and Warning allow reception; Critical, Recovery or Offline rejects/aborts reception to avoid corrupt writes.
3. **Persist** — the file is written atomically to local Spool and metadata is written to PostgreSQL. **Success is returned to the sender only after both complete.** Any failure is reported as failure.
4. **Route match** — enabled routing rules are evaluated by priority and conditions such as source AE Title or modality to select the destination node.
5. **Delivery** — a delivery job sends the object to the target PACS/SCP with C-STORE. Failures retry with backoff; staff can retry, pause, resume or cancel; exhausted jobs enter Dead Letter.
6. **Visibility and audit** — objects, delivery states, errors, storage state and operations are visible in the console and audit logs without exposing secrets or direct patient identifiers.

Optional lifecycle: after delivery, objects may be archived to a mounted remote store and verified by size and SHA-256. Local cleanup is only possible when a **Verified** archive copy exists and policy allows it (automatic cleanup is OFF by default). Restore requires a Verified copy and rebuilds delivery jobs.

---

## 3. Function Catalogue

### 3.1 DICOM communication and interoperability

| Function | Description | Value |
|---|---|---|
| C-ECHO | Test reachability of the gateway or a destination node | Fast isolation before go-live and during incidents |
| C-STORE receive | Accept objects from devices, validate AE Title, return success only after durable persistence | Devices know whether an image was safely accepted |
| C-STORE forwarding | Act as DICOM SCU toward the destination PACS/SCP | No change to how devices send images; adds a reliable relay |
| AE Title and routing conditions | Match destinations by source AE Title, modality and related conditions | Route different devices or exam types to different destinations |
| Compatibility controls | Scoped transfer-syntax / legacy-device compatibility options; stricter parsing is the default posture | Controlled legacy support; validate each device on site |
| Optional DICOM TLS | TLS 1.2/1.3, trusted CA, optional mutual TLS (mTLS) and certificate hot-rotation checks | Protects image transfer across network segments |

> Interoperability: verified against DCMTK 3.6.6 as an independent DICOM peer. Customer modalities, PACS models and transfer syntaxes still require on-site integration testing and sign-off.

### 3.2 Reliable intake and storage capacity protection

- **Atomic write + database index** — each object is written to a temporary file, validated, atomically renamed and indexed before success is reported; no partial “successful” objects.
- **State model** — `Normal` → `Warning` → `Critical` → `Recovery`, plus `Offline` when the volume is unavailable; decisions combine free-space percentage and reserve protection.
- **Defaults** — lower than 20% free enters Warning; lower than 10% enters Critical and stops reception; recovery needs both hysteresis and reserve conditions. Emergency reserve defaults to 256 MiB; production sizing often uses 1–5 GiB.
- **Never a fake success** — when capacity is critical, reserve is breached, the database write fails or the disk is unwritable, the sender gets a DICOM failure and no completed job is invented.
- **Cleanup safety** — automatic cleanup is off by default. Cleanup requires a Verified archive copy, writes cleanup records before deletion, and the high-risk “no-archive cleanup” mode is off by default and needs explicit confirmation.
- **Visibility** — the Storage page shows free space, state, rejection reasons, retention policy and a safe dry-run that never deletes files.

![Storage protection and capacity planning](../assets/storage-protection.svg)

*Figure 3: Traffic-light model for Spool free space, default guard values and a sizing example: 150 exams/day × 10 MiB × 1.1 ≈ 1.61 GiB/day; 90-day planning ≈ 189.53 GiB.*

### 3.3 Routing, delivery jobs and retries

| Capability | Description |
|---|---|
| Routing rules | Multiple conditions with priorities; enable/disable; effective state visible after changes |
| Delivery jobs | Target node, status, attempt count, error classification and last error summary |
| Retry and backoff | Retriable errors such as destination offline or timeout retry automatically; exhausted jobs enter `Dead Letter` |
| Manual action | Retry, pause, resume or cancel eligible jobs; every action is audited |
| Traceable states | `Pending`, `InProgress`, `RetryWait`, `Delivered`, `Failed`, `DeadLetter`, `Unknown`, `Cancelled` and similar states are shown together |
| Source integrity | Source files are read-only; delivery status and object checksums remain traceable |

### 3.4 Storage lifecycle and remote archive (optional)

- **Target** — a mounted SMB/NFS directory; the application does not need direct object-storage credentials.
- **Eligibility** — objects must be persisted, all related delivery jobs must be `Delivered`, and the object must meet minimum age, batch limits and allowed archive window to avoid competing with daytime work.
- **Verification** — each remote write is verified by size and SHA-256 before it becomes `Verified`; failures keep the local file, retry and raise alerts.
- **Restore** — restore by Study Instance UID and/or Series Instance UID from Verified copies in the console; restore rebuilds delivery jobs, reports partial failures and leaves original state unchanged on failure.
- **Cleanup protection** — no Verified copy, disabled policy, unapproved high-risk mode or active jobs prevent cleanup; cleanup records are written before files are deleted.

### 3.5 Research filtering, de-identification and export

Intended for authorized research and teaching preparation. **The default posture is de-identified export; there is no switch to bypass safety checks.**

1. **Filter and preview** — filter by study date range, modality, body part, source AE Title and metadata; preview counts matches without modifying or exporting files.
2. **Freeze query and create export** — review match counts, estimated bytes, exclusions, quarantined/missing objects and warnings before creating a job.
3. **Rule-based de-identification** — default profile `default-strict-safe-harbor` v1 uses rule tables based on PS3.15 Annex E and the Safe Harbor 18 identifier categories (113 rules each), applying remove, dummy, date zeroing or shifting, age generalization, text cleaning and UID remapping.
4. **Independent fail-closed validation** — every exported file is read back and checked for declaration, residual tags, canary values, UID validity, burned-in risk and file integrity; any failure keeps the item out of the final manifest and package.
5. **Burned-in pixel warning** — text or identifiers burned into pixels cannot be removed by tag cleaning. Such objects are blocked by default with a warning; only an authorized override records acceptance of the risk, and manual review or re-acquisition is still required.
6. **Deliverables** — `manifest.csv`, `deidentification-report.json`, de-identified files and an optional `package.zip`; the report records profile mode, rule table version, rule snapshot hash, counts and failed items, without original direct identifiers.
7. **Capacity and resume** — export pauses when export-area capacity is low without blocking core reception, resumes after recovery, supports cancel/retry and optional expiry cleanup (off by default).

### 3.6 Management console, API and audit

![Admin console map](../assets/console-map.svg)

*Figure 4: Console pages and everyday tasks. Labels and messages are available in Chinese, English and Spanish.*

| Page (menu) | Purpose | Typical roles |
|---|---|---|
| Dashboard | Overview of nodes, routes, transfers, objects and storage protection | All signed-in users |
| Nodes | Maintain destination PACS/SCP nodes, run C-ECHO, view status | Admin / operator |
| Routes | Maintain routing rules, priority and conditions | Admin / operator |
| Transfers | Inspect jobs; retry, pause, resume, cancel; handle Dead Letter | Admin / operator |
| Objects | Browse received objects, checksums, routing and archive state | Read-only and above |
| Storage | View capacity state, reject reasons, policies and dry-run | Read-only and above |
| Archive & Restore | Archive jobs, verified copies, restore by Study/Series, cleanup records | Admin / operator |
| Research Export | Filter, preview, create/cancel/retry exports, download manifest and reports | Admin, `research_exporter` |
| Audit logs | Query sign-in, configuration, task, export and authorization events | Admin / auditor |
| Settings | Create/enable/disable users, reset passwords, assign roles, issue/revoke API tokens | Admin |

- **Authentication** — browser username/password sessions (cookie); system integration uses API tokens via the `X-Api-Key` header.
- **Roles** — `admin`, `operator`, `readonly`, `auditor`, and `research_exporter` (assigned by implementation/admin through the API when needed). Unauthenticated requests return 401; forbidden actions return 403 and are audited.
- **Sign-in protection** — five consecutive failures lock the account for 15 minutes (reset on success); admins can disable accounts and reset passwords.
- **Audit** — records who did what and when with sensitive fields redacted; logs and diagnostic bundles contain no passwords, connection-string credentials, private keys, API keys or raw direct patient identifiers.

### 3.7 Security, health checks and offline licensing

- **Admin HTTPS** — TLS 1.2/1.3 with CA-issued certificates, optional HTTP-to-HTTPS redirect and HSTS; **there is no “skip certificate validation” option**. Certificate failures stop startup or fail explicitly instead of silently degrading.
- **DICOM TLS / mTLS** — optional peer certificate checks, trusted CA, protocol versions, allowed thumbprints and periodic rotation checks; failed rotation keeps the prior certificate and raises a critical alert.
- **Least privilege** — containers/processes run as a non-root user; sensitive configuration file permissions are restricted; logs and diagnostic bundles collect allow-listed content.
- **Health endpoints** — `/health/live` shows whether the process is alive; `/health/ready` checks database, Spool and DICOM listener readiness and reports degraded components.
- **Offline License** — Ed25519 offline signature verification; it only controls commercial features (batch export concurrency, UI branding, SLA support, etc.) and **never gates core safety or clinical reception/delivery**. Receiving, storage, capacity protection, routing/delivery, cleanup protection and de-identification fail-closed validation keep working when the license is missing, expired or invalid.
- **Diagnostics and alerts** — redacted diagnostic bundles support troubleshooting; alerts cover low capacity, delivery failures, archive failures, certificate problems and license problems.

### 3.8 Backup, upgrade and operations

- Backups include a PostgreSQL custom-format dump, a redacted configuration snapshot and a SHA-256 manifest. The DataProtection key ring and de-identification mapping data are excluded by design and must be protected separately under key-management procedures.
- Restore verifies manifest, file hashes, target database state and version compatibility. A **non-empty target is rejected by default (409 `RESTORE_TARGET_NOT_EMPTY`)** unless forced with explicit confirmation. The post-restore report lists missing, extra and mismatched Spool files and **never silently deletes files**.
- Back up before every upgrade; old release directories are retained for rollback. If a database migration is backward-incompatible, rollback requires restoring the pre-upgrade backup.

---

## 4. Typical Scenarios

| Scenario | How to use | Outcome |
|---|---|---|
| Occasional device-to-PACS failures | Point devices to the gateway and configure a route to PACS | Device success means the object is safely stored; later delivery retries automatically |
| Several devices routed to different PACS | Create multiple rules by source AE Title or modality | One controlled ingress with centralized routing and failure visibility |
| Disk space getting low | Watch Storage warnings/critical states and archive or expand early | Avoids full-disk corruption or silent data loss |
| Cross-segment hardening | Enable admin HTTPS and DICOM TLS/mTLS | Protected management and image transfer with explicit failures |
| Long-term retention and space release | Configure mounted archive, archive window and cleanup policy | Local files become eligible for cleanup only after remote verification |
| Research data preparation | Authorized users filter, preview and create de-identified exports | Packages with manifest and verification report; high-risk objects blocked by default |

---

## 5. Suggested Roles and Responsibilities

| Role | Suggested responsibility | Should not do |
|---|---|---|
| Project / business owner | Confirm scope, acceptance criteria, on-site test plan and data-use approval | Edit server files directly or share admin passwords |
| System administrator (`admin`) | Users and roles, tokens, nodes/routes, storage/archive policy, certificates and license | Lend a shared admin account |
| Operator (`operator`) | Day-to-day transfer handling, retries, restores, node C-ECHO | Delete Spool files or alter the database manually |
| Read-only user (`readonly`) | View dashboard, objects and storage state | Change configuration or process jobs |
| Auditor (`auditor`) | Review audit logs and change records | Perform operational changes in place of admins |
| Research exporter (`research_exporter`) | Filter, create, retry and download authorized de-identified exports | Override burned-in risk, access mapping tables or re-identification endpoints |
| Implementation / IT engineer | Host, PostgreSQL, disks, certificates, backup/restore, upgrades and investigation | Test with real patient data without approval |

---

## 6. Runtime Environment and Known Boundaries

| Item | V1.0 requirement / boundary |
|---|---|
| Server | Linux x64 with the self-contained native package + systemd, or Linux with Docker Compose |
| Database | PostgreSQL 16 or later; the only V1.0 task/metadata store, with no alternate-database fallback |
| DICOM peers | Standard C-ECHO/C-STORE devices and PACS/SCP; verified with DCMTK 3.6.6, customer devices require on-site integration and sign-off |
| Browser | Modern browser (recent Chrome/Edge/Firefox recommended); management UI over LAN/VPN only |
| Default ports | Management API binds loopback `127.0.0.1:5080` by default — LAN access must be configured explicitly and firewalled; DICOM defaults to `11112`; PostgreSQL `5432` must not be exposed to untrusted networks |
| Not yet covered / deferred | Customer-site PACS/device models, 24h/72h endurance, real power loss/host reboot, Windows native host, on-site compressed transfer syntax testing and customer approval are completed on site/pre-production per the project plan. Where a restricted host lacks systemd, a staged temporary-prefix rehearsal is used as an equivalent local drill. |
| Compliance wording | The product provides technical controls and audit capability but makes no certification-style or absolute guarantee; customers remain responsible for privacy, data governance and local regulatory assessment and sign-off. |

---

## 7. Document Navigation

- [Installation and Deployment Guide](Installation-and-Deployment-Guide.md): preparation, sizing, native/Compose install, certificates, license, backup and upgrade.
- [User Manual](User-Manual.md): non-IT daily checks, page usage, storage/certificate basics and troubleshooting.
- Other languages: `../zh-CN/功能说明书.md`, `../es/Manual-de-Funciones.md`.
- Technical references in the repository (`docs/`): `release-notes-1.0.md`, `deployment.md`, `operations.md`, `migration-guide.md`, `compliance-boundary.md`, `known-issues.md`.

---

## 8. Glossary

| Term | Plain-language meaning |
|---|---|
| DICOM | International standard for exchanging medical images and related information |
| AE Title | DICOM “name” used to identify an application entity; mismatched names prevent communication |
| C-ECHO | DICOM “are you there?” connectivity test without transferring an image |
| C-STORE | DICOM operation that sends an image object |
| PACS / SCP | Picture Archiving and Communication System / receiving DICOM service |
| Spool | Local protected “in-tray” on the gateway holding received files |
| PostgreSQL | Database storing object index, jobs, policies and audit records |
| TLS / mTLS | Transport encryption / mutual certificate authentication |
| Certificate | Electronic identity proving a server is who it claims to be; warnings must not be ignored |
| De-identification | Removing or replacing personal identifiers for research and similar uses |
| Fail-Closed | “When in doubt, refuse”: validation failure blocks output rather than letting it pass |
| License | Offline authorization file affecting commercial features only, never core safety or reception/delivery |
