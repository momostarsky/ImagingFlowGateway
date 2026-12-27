# ImagingFlow Gateway V1.0 Example: DCMTK + Private CA + TLS End-to-End Receive, Route and Forward

| Item | Detail |
|---|---|
| Product version | ImagingFlow Gateway `1.0.0` (Linux x64 release package) |
| Example goal | Use **DCMTK + an OpenSSL private CA** to simulate the full flow “modality sends → gateway receives/stores/routes → destination PACS receives”, with DICOM TLS/mTLS and management API HTTPS enabled throughout |
| Intended readers | Implementation engineers, operations engineers, integration testers; all commands and observed outputs are included |
| Validated environment | Linux x86_64; DCMTK `3.6.6` (`storescu` / `storescp` / `echoscu` / `dump2dcm` / `dcmdump`); OpenSSL 3.x; PostgreSQL 16 (Docker); ImagingFlow Gateway `1.0.0` release package |
| Environment constraint | Run only on an **isolated lab machine** or temporary test environment. The example listens on `127.0.0.1` ports `15432/15443/11112/11113`; do not run it directly on a production gateway host or collide with existing service ports |
| Companion documents | [Function Manual](Function-Manual.md) · [Installation and Deployment Guide](Installation-and-Deployment-Guide.md) · [User Manual](User-Manual.md) |

> **About this example**
> - The demo uses a single private root CA, demo passwords, loopback addresses and plaintext DCMTK private key files. Its purpose is to exercise the protocol flow end to end; it is **not a production security template**.
> - Runtime values (GUIDs, timestamps, token prefixes, file sizes) differ on every run; this document shows the structures and key values observed during validation.
> - All patient/study data in the example is synthetic (`DEMO^PATIENT`); no real patient information is involved.

---

## 0. Flow Overview

![DCMTK and ImagingFlow Gateway private CA and end-to-end TLS example](../assets/dcmtk-tls-example-flow.svg)

*Figure 1: Complete lab topology. A private OpenSSL root CA signs four certificates. DCMTK `storescu` sends a C-STORE over mTLS to gateway `:11112`; the gateway stores Spool/PostgreSQL data and matches a route by modality and source AE; the worker delivers over outbound TLS to DCMTK `storescp` (simulated PACS) on `:11113`; an anonymous client is rejected.*

![Gateway internal receive, persist, route and delivery flow](../assets/workflow-receive-route.svg)

*Figure 2: Internal order. After a successful receive, the image is atomically written to Spool and indexed, then routing/delivery proceeds asynchronously; results are verified through object, job and audit records.*

**What this example accomplishes:**

| Step | Action | Key verification result |
|---|---|---|
| 1 | Extract/install release `1.0.0` and start PostgreSQL 16 | Install script completes, database is ready |
| 2 | Build a demo private CA with OpenSSL and issue four leaf certificates | All four certificates pass `openssl verify` as `OK`, SAN contains `IP:127.0.0.1` |
| 3 | Write Gateway environment configuration, migrate database, start API/Worker | `/health/ready` returns `status=ready` with `database/spool/dicom_listener` all `healthy` |
| 4 | Start DCMTK `storescp` with TLS and test both ends with `echoscu` | Gateway mTLS echo `exit=0`; destination TLS echo `exit=0` |
| 5 | Log in through HTTPS management API; create token, destination node and route | Node has `useTls=true`; route condition is `modality=CT` and `sourceAeTitle=CT_SCANNER_01` |
| 6 | Generate a synthetic CT with `dump2dcm`; send via `storescu` over mTLS | `storescu` `exit=0`, returns `Received Store Response (Success)` |
| 7 | Query object, job, audit and delivered file on simulated PACS | Object `routingStatus=Routed`, `localStorageStatus=Persisted`; job `Delivered`, `attempts=1`; audit has `C_STORE_RECEIVED` and `C_STORE_DELIVERED` |
| 8 | Negative check: anonymous TLS without client certificate | Association rejected, `exit=1`; audit/alert records `TLS_CERTIFICATE_REJECTED` |

**Port and directory plan:**

| Component | Address | Purpose |
|---|---|---|
| PostgreSQL 16 (Docker) | `127.0.0.1:15432` | Gateway metadata, jobs, audit, users |
| Gateway API (HTTPS) | `127.0.0.1:15443` | Management API, health checks, audit queries |
| Gateway DICOM SCP (mTLS) | `127.0.0.1:11112` | AE `IMAGINGFLOW`; receives C-ECHO/C-STORE |
| DCMTK `storescp` (TLS) | `127.0.0.1:11113` | Simulated destination PACS, AE `PACS_SCP` |
| `$DEMO/opt/current` | Install prefix | `api/ImagingFlow.Gateway.ApiHost`, `worker/ImagingFlow.Gateway.WorkerHost` |
| `$DEMO/etc/imagingflow.env` | Configuration (`0600`) | Connection string, HTTPS/TLS, storage and bootstrap settings |
| `$DEMO/pki` / `$DEMO/certs` | Private CA / certificates | `ca.key` remains local only; `*.pfx` for Gateway; PEM for DCMTK |
| `$DEMO/data` / `$DEMO/sink` | Data directories | Spool/index and destination PACS sink |

**Prepare terminal variables first (all later blocks assume they are exported):**

```bash
export DEMO="$HOME/ifgw-dcmtk-demo"
export PKI="$DEMO/pki"
export CERTS="$DEMO/certs"
export API_URL="https://127.0.0.1:15443"
export POSTGRES_PASSWORD='ChangeMe-Demo-Pg-2026'
export DEMO_PFX_PASSWORD='ChangeMe-Demo-Pfx-2026!'
export ADMIN_PASSWORD='ChangeMe-Demo-Admin-2026!'
mkdir -p "$DEMO"/{pkg,opt,etc,data,backup,logs,src,sink,certs,pki}
```

---

## 1. Preparation: Verify Tools, Install Package, Start PostgreSQL

### 1.1 Check available tools

```bash
for c in openssl storescu storescp echoscu dump2dcm dcmdump curl jq docker python3; do
  printf '%-10s ' "$c"; command -v "$c" || echo 'MISSING'
done
docker info >/dev/null && echo 'docker: OK'
```

Requirements: DCMTK must support `+tls`, `+tla`, `+cf`, `+rs` (validated with DCMTK 3.6.6); OpenSSL 3.x; image `postgres:16-alpine` pullable by Docker.

### 1.2 Extract and install the 1.0.0 release package

Run from the repository root (if you only received the release package, replace the path with your `.tar.gz` location):

```bash
tar -xzf artifacts/release/imagingflow-gateway-1.0.0-linux-x64.tar.gz -C "$DEMO/pkg"
bash "$DEMO/pkg/install.sh" \
  --prefix "$DEMO/opt" \
  --config-dir "$DEMO/etc" \
  --data-dir "$DEMO/data" \
  --backup-dir "$DEMO/backup" \
  --no-systemd --skip-user --skip-start
```

Expected output includes:

```text
[install] 安装完成：1.0.0
```

(The installer prints its status messages in Chinese; the line above means installation of version 1.0.0 completed.)

> The lab uses `--no-systemd --skip-user --skip-start` and starts processes manually as the current non-root user. For production, follow the [Installation and Deployment Guide](Installation-and-Deployment-Guide.md) to use systemd and a dedicated account.

### 1.3 Start a disposable PostgreSQL 16

```bash
docker rm -f ifgw-demo-postgres >/dev/null 2>&1 || true
docker run -d --name ifgw-demo-postgres \
  -e POSTGRES_DB=imagingflow_demo \
  -e POSTGRES_USER=imagingflow \
  -e POSTGRES_PASSWORD="$POSTGRES_PASSWORD" \
  -p 127.0.0.1:15432:5432 \
  postgres:16-alpine
for i in $(seq 1 30); do
  docker exec ifgw-demo-postgres pg_isready -U imagingflow -d imagingflow_demo >/dev/null 2>&1 && break
  sleep 1
done
docker exec ifgw-demo-postgres pg_isready -U imagingflow -d imagingflow_demo
```

The last line should look like `/var/run/postgresql:5432 - accepting connections`.

---

## 2. Issue Certificates from a Private CA (OpenSSL)

Instead of a public CA, the example simulates a hospital private CA: one root CA signs four role certificates.

| Certificate | Purpose | Key/container | SAN/extensions |
|---|---|---|---|
| `gateway-admin.pfx` | Gateway management API HTTPS `:15443` | PFX (password protected) | `DNS:localhost, IP:127.0.0.1`, `serverAuth` |
| `gateway-dicom.pfx` | Gateway DICOM TLS server `:11112` | PFX (password protected) | Same as above |
| `pacs-destination.crt/.key` | DCMTK `storescp` server `:11113` | PEM | Same as above |
| `ct-scanner-01.crt/.key` | DCMTK `storescu` client certificate (mTLS) | PEM | `clientAuth` |

### 2.1 Create the root CA and issuance configuration

```bash
mkdir -p "$PKI/newcerts" "$PKI/private" "$PKI/csr"
chmod 700 "$PKI/private"
: > "$PKI/index.txt"
echo 1000 > "$PKI/serial"
cat > "$PKI/openssl.cnf" <<'EOF'
[ ca ]
default_ca = CA_default
[ CA_default ]
dir               = .
database          = $dir/index.txt
new_certs_dir     = $dir/newcerts
certificate       = $dir/ca.crt
private_key       = $dir/private/ca.key
serial            = $dir/serial
default_md        = sha256
default_days      = 365
default_crl_days  = 30
policy            = policy_loose
unique_subject    = no
copy_extensions   = copy
[ policy_loose ]
commonName = supplied
[ v3_ca ]
basicConstraints = critical, CA:true, pathlen:0
keyUsage = critical, keyCertSign, cRLSign
subjectKeyIdentifier = hash
authorityKeyIdentifier = keyid:always
[ v3_server ]
basicConstraints = critical, CA:false
keyUsage = critical, digitalSignature, keyEncipherment
extendedKeyUsage = serverAuth
subjectAltName = @server_alt
[ server_alt ]
DNS.1 = localhost
IP.1 = 127.0.0.1
[ v3_client ]
basicConstraints = critical, CA:false
keyUsage = critical, digitalSignature
extendedKeyUsage = clientAuth
subjectKeyIdentifier = hash
authorityKeyIdentifier = keyid,issuer
EOF
```

### 2.2 Issue the root CA and four leaf certificates

```bash
cd "$PKI"
openssl req -x509 -newkey rsa:3072 -sha256 -days 3650 -nodes \
  -keyout private/ca.key -out ca.crt \
  -subj "/CN=ImagingFlow Demo Root CA/O=ImagingFlow Demo" \
  -addext "basicConstraints=critical,CA:TRUE,pathlen:0" \
  -addext "keyUsage=critical,keyCertSign,cRLSign" \
  -addext "subjectKeyIdentifier=hash"

issue_cert() {
  local name="$1" cn="$2" ext="$3"
  openssl req -new -newkey rsa:2048 -sha256 -nodes \
    -keyout "$name.key" -out "csr/$name.csr" \
    -subj "/CN=$cn/O=ImagingFlow Demo"
  openssl ca -batch -config openssl.cnf -extensions "$ext" -days 365 \
    -in "csr/$name.csr" -out "$name.crt" -notext
}

issue_cert gateway-dicom     localhost     v3_server
issue_cert gateway-admin     localhost     v3_server
issue_cert pacs-destination  localhost     v3_server
issue_cert ct-scanner-01     ct-scanner-01 v3_client
```

> In production, replace `CN`/`server_alt` with real hostnames or IP addresses and make sure certificate SANs exactly match the address used by the Gateway or device, otherwise TLS validation will fail. The root CA private key `private/ca.key` should not be readable by the Gateway service and should be kept offline or in controlled key infrastructure.

### 2.3 Verify and build PKCS#12 files

```bash
export DEMO_PFX_PASSWORD='ChangeMe-Demo-Pfx-2026!'
for n in gateway-dicom gateway-admin pacs-destination ct-scanner-01; do
  printf '%-20s ' "$n"
  openssl verify -CAfile ca.crt "$n.crt"
done
openssl x509 -in gateway-dicom.crt -noout -subject -issuer -dates -ext subjectAltName
openssl x509 -in ct-scanner-01.crt -noout -subject -issuer -dates -ext extendedKeyUsage

openssl pkcs12 -export -name gateway-dicom \
  -inkey gateway-dicom.key -in gateway-dicom.crt -certfile ca.crt \
  -out "$CERTS/gateway-dicom.pfx" -passout env:DEMO_PFX_PASSWORD
openssl pkcs12 -export -name gateway-admin \
  -inkey gateway-admin.key -in gateway-admin.crt -certfile ca.crt \
  -out "$CERTS/gateway-admin.pfx" -passout env:DEMO_PFX_PASSWORD
chmod 600 ca.crt private/ca.key *.key "$CERTS"/*.pfx
chmod 644 *.crt
```

Expected key output:

```text
gateway-dicom        gateway-dicom.crt: OK
gateway-admin        gateway-admin.crt: OK
pacs-destination     pacs-destination.crt: OK
ct-scanner-01        ct-scanner-01.crt: OK
subject=CN = localhost
issuer=CN = ImagingFlow Demo Root CA, O = ImagingFlow Demo
X509v3 Subject Alternative Name:
    DNS:localhost, IP Address:127.0.0.1
```

> In this example, DCMTK `storescu`/`storescp` use PEM private key files protected by file permissions (`0600`). Production should use encrypted private keys, restricted service accounts and a key management system, and copy each key only to its role's host.

---

## 3. Configure and Start ImagingFlow Gateway (HTTPS + DICOM TLS/mTLS)

### 3.1 Generate the administrator password hash

`Auth__BootstrapAdminUser` / `Auth__BootstrapAdminPasswordHash` create the administrator only when the database has no user initially. Hash format: `PBKDF2$SHA256$210000$<saltBase64>$<hashBase64>`.

```bash
ADMIN_HASH=$(ADMIN_PASSWORD="$ADMIN_PASSWORD" python3 - <<'PY'
import base64, hashlib, os
password = os.environ['ADMIN_PASSWORD'].encode()
salt = os.urandom(16)
digest = hashlib.pbkdf2_hmac('sha256', password, salt, 210000, dklen=32)
print(f"PBKDF2$SHA256$210000${base64.b64encode(salt).decode()}${base64.b64encode(digest).decode()}")
PY
)
```

### 3.2 Write the demo environment file

```bash
cat > "$DEMO/etc/imagingflow.env" <<EOF
Database__ConnectionString="Host=127.0.0.1;Port=15432;Database=imagingflow_demo;Username=imagingflow;Password=$POSTGRES_PASSWORD"
Gateway__InstanceName="ImagingFlow Gateway Demo"
Gateway__EnvironmentName="Production"
Gateway__DataRootPath="$DEMO/data"
Api__ListenUrl="https://127.0.0.1:15443"
Security__Https__CertificatePath="$DEMO/certs/gateway-admin.pfx"
Security__Https__CertificatePassword="$DEMO_PFX_PASSWORD"
Security__Https__RequireHttps=false
Security__Https__HstsEnabled=true
Storage__WarningFreePercent=20
Storage__CriticalFreePercent=10
Storage__RetentionDays=90
Storage__CleanupEnabled=false
Backup__BackupRootPath="$DEMO/backup"
Backup__PgDumpExecutablePath="pg_dump"
Backup__PgRestoreExecutablePath="pg_restore"
Auth__BootstrapAdminUser="admin"
Auth__BootstrapAdminPasswordHash='$ADMIN_HASH'
Dicom__ListenIpAddress="127.0.0.1"
Dicom__ListenPort=11112
Dicom__AeTitle="IMAGINGFLOW"
Dicom__DeliveryPollIntervalSeconds=1
Dicom__DeliveryMaxAttempts=3
Dicom__DeliveryRequestTimeoutSeconds=10
Security__Tls__Enabled=true
Security__Tls__CertificatePath="$DEMO/certs/gateway-dicom.pfx"
Security__Tls__CertificatePassword="$DEMO_PFX_PASSWORD"
Security__Tls__TrustedCaPath="$DEMO/pki/ca.crt"
Security__Tls__RequireClientCertificate=true
Security__Tls__Protocols__0="Tls12"
Security__Tls__Protocols__1="Tls13"
Security__Tls__CheckCertificateRevocation=false
Security__Tls__CertificateRotationCheckIntervalSeconds=30
EOF
chmod 600 "$DEMO/etc/imagingflow.env"
```

**Key configuration notes:**

| Setting | Value in demo | Effect |
|---|---|---|
| `Api__ListenUrl` | `https://127.0.0.1:15443` | Enables HTTPS for the management API |
| `Security__Https__CertificatePath` / `CertificatePassword` | `gateway-admin.pfx` / demo password | HTTPS server certificate and key container |
| `Security__Https__RequireHttps` | `false` | Lab listens on HTTPS only; no parallel HTTP port. In production, if HTTP is also exposed, set `true` and configure redirect port/HSTS |
| `Dicom__AeTitle` / `Dicom__ListenIpAddress` / `Dicom__ListenPort` | `IMAGINGFLOW` / `127.0.0.1` / `11112` | Gateway receive AE and listen address |
| `Security__Tls__Enabled` | `true` | Enables DICOM TLS |
| `Security__Tls__CertificatePath` / `CertificatePassword` | `gateway-dicom.pfx` / demo password | DICOM TLS server certificate; outbound PACS TLS also uses this runtime TLS trust configuration |
| `Security__Tls__TrustedCaPath` | `ca.crt` | Trust anchor for validating inbound client certificates and outbound destination server certificates |
| `Security__Tls__RequireClientCertificate` | `true` | Inbound mTLS: requires and validates a client certificate; anonymous clients are rejected |
| `Security__Tls__Protocols__0/1` | `Tls12` / `Tls13` | Allows TLS 1.2/1.3 only |
| `Security__Tls__CheckCertificateRevocation` | `false` | Demo self-signed CA has no CRL/OCSP; set `true` in production according to PKI capability |
| `Security__Tls__CertificateRotationCheckIntervalSeconds` | `30` | Periodic hot certificate rotation check; shortened for demo, production can keep default |
| `Storage__CleanupEnabled` | `false` | Automatic cleanup is off by default; the example does not enable archive/cleanup |

### 3.3 Run database migrations

```bash
(
  set -a
  source "$DEMO/etc/imagingflow.env"
  set +a
  "$DEMO/opt/current/api/ImagingFlow.Gateway.ApiHost" --migrate
)
echo "migrate_exit=$?"
```

Expected `migrate_exit=0`. V1.0.0 has a 9-item migration chain ending with `20261225053759_M6ResearchSchema`.

### 3.4 Start API Host, Worker Host and DCMTK destination SCP

```bash
mkdir -p "$DEMO/logs" "$DEMO/sink" "$DEMO/src"

start_gw() {
  local bin="$1" log="$2"
  nohup bash -c 'set -a; source "$1"; set +a; exec "$2"' \
    _ "$DEMO/etc/imagingflow.env" "$bin" > "$log" 2>&1 &
  echo $! > "$log.pid"
}

start_gw "$DEMO/opt/current/api/ImagingFlow.Gateway.ApiHost" "$DEMO/logs/api.log"
for i in $(seq 1 40); do
  curl --noproxy '*' --cacert "$PKI/ca.crt" -fsS "$API_URL/health/live" >/dev/null 2>&1 && break
  sleep 1
done

start_gw "$DEMO/opt/current/worker/ImagingFlow.Gateway.WorkerHost" "$DEMO/logs/worker.log"
for i in $(seq 1 40); do
  curl --noproxy '*' --cacert "$PKI/ca.crt" -fsS "$API_URL/health/ready" 2>/dev/null \
    | grep -q '"status":"ready"' && break
  sleep 1
done
curl --noproxy '*' --cacert "$PKI/ca.crt" -sS "$API_URL/health/ready"; echo
```

Expected health response:

```json
{"status":"ready","service":"ImagingFlow Gateway API","checks":{"database":"healthy","spool":"healthy","dicom_listener":"healthy"}}
```

Start the DCMTK destination SCP (TLS server simulating PACS) as well:

```bash
head -c 512 /dev/urandom > "$DEMO/dcmtk-seed.bin"
nohup storescp +tls "$PKI/pacs-destination.key" "$PKI/pacs-destination.crt" \
  +cf "$PKI/ca.crt" +rs "$DEMO/dcmtk-seed.bin" -vc -v \
  -aet PACS_SCP -od "$DEMO/sink" -p 11113 \
  > "$DEMO/logs/storescp.log" 2>&1 &
echo $! > "$DEMO/logs/storescp.log.pid"
sleep 1
```

Parameter notes:

- `+tls <key> <cert>`: `storescp` acts as TLS server with this certificate and private key;
- `+cf ca.crt`: trusts the private CA for any client certificate presented;
- `-vc`: validates a peer certificate if presented, but does not require a client certificate. **This matches V1.0.0 gateway outbound DICOM TLS behavior, which does not present a client certificate**;
- `+rs seed.bin`: DCMTK TLS random seed file;
- `-od sink`: directory where received C-STORE objects are written.

---

## 4. TLS Connectivity Checks (DCMTK `echoscu`)

### 4.1 Client mTLS to the Gateway DICOM listener

```bash
echoscu +tls "$PKI/ct-scanner-01.key" "$PKI/ct-scanner-01.crt" \
  +cf "$PKI/ca.crt" +rs "$DEMO/dcmtk-seed.bin" \
  -aet CT_SCANNER_01 -aec IMAGINGFLOW 127.0.0.1 11112
echo "gateway_mtls_echo_exit=$?"
```

Expected `gateway_mtls_echo_exit=0`. The client presents the `ct-scanner-01` certificate/key and validates the gateway server certificate through `ca.crt`; the gateway also validates the client certificate chain.

### 4.2 Anonymous TLS (server authentication) to the destination `storescp`

```bash
echoscu +tla +cf "$PKI/ca.crt" +rs "$DEMO/dcmtk-seed.bin" \
  -aet DEMO_VERIFY -aec PACS_SCP 127.0.0.1 11113
echo "destination_tls_echo_exit=$?"
```

Expected `destination_tls_echo_exit=0`. `+tla` uses TLS without a client certificate, while `+cf` still validates the destination server certificate; `storescp -vc` accepts this connection.

> **Why not use the management API C-ECHO to validate TLS nodes?** In V1.0.0, `POST /api/v1/nodes/{id}/echo` (and the same console button) currently probes with plaintext DICOM; against a target with `useTls=true` it returns `502 ECHO_ERROR` and the destination `storescp` logs `wrong version number`. For TLS targets, use DCMTK `echoscu` as shown here and rely on the actual delivery job status. See Section 8 for product boundaries.

---

## 5. Create Token, Node and Route Through the HTTPS Management API

### 5.1 Log in and create an API token

```bash
CURL=(curl --noproxy '*' --cacert "$PKI/ca.crt" -sS)
COOKIE="$DEMO/cookies.txt"
rm -f "$DEMO/cookies.txt"

"${CURL[@]}" -c "$COOKIE" -o /dev/null -w 'login_http=%{http_code}\n' \
  -X POST "$API_URL/login" \
  --data-urlencode username=admin \
  --data-urlencode "password=$ADMIN_PASSWORD"
```

Expected `login_http=302` (redirect to `/` after successful login).

```bash
TOKEN_JSON=$("${CURL[@]}" -b "$COOKIE" -H 'Content-Type: application/json' \
  -X POST "$API_URL/api/v1/auth/tokens" \
  -d '{"name":"dcmtk-demo","role":"admin"}')
TOKEN=$(echo "$TOKEN_JSON" | jq -r .token)
echo "token_prefix=$(echo "$TOKEN_JSON" | jq -r .prefix) token_len=${#TOKEN}"
AUTH=(-H "X-Api-Key: $TOKEN")
```

Expected `token_prefix=XXXXXXXX token_len=77` (prefix/token differ each run; the raw token appears only once in the creation response—do not print or log it).

### 5.2 Create the TLS destination node

```bash
NODE_JSON=$("${CURL[@]}" "${AUTH[@]}" -H 'Content-Type: application/json' \
  -X POST "$API_URL/api/v1/nodes" \
  -d '{"name":"PACS Demo TLS","aeTitle":"PACS_SCP","host":"127.0.0.1","port":11113,"role":"Remote","enabled":true,"useTls":true}')
echo "$NODE_JSON" | jq .
NODE_ID=$(echo "$NODE_JSON" | jq -r .id)
```

Expected response (IDs vary):

```json
{
  "id": "68cffd13-3a6e-4e83-a775-1eed888aeff3",
  "name": "PACS Demo TLS",
  "aeTitle": "PACS_SCP",
  "host": "127.0.0.1",
  "port": 11113,
  "role": "Remote",
  "enabled": true,
  "useTls": true
}
```

### 5.3 Create the routing rule

```bash
ROUTE_BODY=$(jq -n --arg n "$NODE_ID" '{
  priority: 10,
  conditions: "{\"modality\":\"CT\",\"sourceAeTitle\":\"CT_SCANNER_01\"}",
  destinationIds: [$n],
  enabled: true
}')
ROUTE_JSON=$("${CURL[@]}" "${AUTH[@]}" -H 'Content-Type: application/json' \
  -X POST "$API_URL/api/v1/routes" -d "$ROUTE_BODY")
echo "$ROUTE_JSON" | jq .
```

Expected response:

```json
{
  "id": "ae669a49-32c3-4e06-a41d-9a785c8e7f60",
  "priority": 10,
  "conditions": "{\"modality\":\"CT\",\"sourceAeTitle\":\"CT_SCANNER_01\"}",
  "destinationIds": ["68cffd13-3a6e-4e83-a775-1eed888aeff3"],
  "enabled": true
}
```

Rule meaning: only objects with modality `CT` and source Calling AE Title `CT_SCANNER_01` are delivered to the newly created TLS destination node; other objects do not match this rule.

---

## 6. Generate a Synthetic DICOM and Send It over mTLS

### 6.1 Create a minimal CT object with `dump2dcm`

```bash
cat > "$DEMO/src/ct-demo.dump" <<'EOF'
(0008,0016) UI 1.2.840.10008.5.1.4.1.1.2
(0008,0018) UI 1.2.826.0.1.3680043.10.9999.20261227003
(0008,0060) CS CT
(0008,1030) LO DCMTK TLS Demo CT
(0010,0010) PN DEMO^PATIENT
(0010,0020) LO DEMO-0001
(0020,000D) UI 1.2.826.0.1.3680043.10.9999.20261227001
(0020,000E) UI 1.2.826.0.1.3680043.10.9999.20261227002
(0028,0002) US 1
(0028,0004) CS MONOCHROME2
(0028,0010) US 2
(0028,0011) US 2
(0028,0100) US 8
(0028,0101) US 8
(0028,0102) US 7
(0028,0103) US 0
(7FE0,0010) OB 1\2\3\4
EOF
dump2dcm +te "$DEMO/src/ct-demo.dump" "$DEMO/src/ct-demo.dcm"
ls -l "$DEMO/src/ct-demo.dcm"
```

Expected: an Explicit VR Little Endian DICOM file of about 686 bytes. Fixed UIDs are only for the demo; for a repeat run use a fresh database/empty sink directory or modify the Study/Series/SOP UIDs to avoid conflicts with existing objects.

### 6.2 Send with `storescu` over mTLS

```bash
STORESCU_OUT=$(storescu -v \
  +tls "$PKI/ct-scanner-01.key" "$PKI/ct-scanner-01.crt" \
  +cf "$PKI/ca.crt" +rs "$DEMO/dcmtk-seed.bin" \
  -aet CT_SCANNER_01 -aec IMAGINGFLOW \
  127.0.0.1 11112 "$DEMO/src/ct-demo.dcm" 2>&1)
STORESCU_RC=$?
echo "storescu_exit=$STORESCU_RC"
echo "$STORESCU_OUT" | tail -12
```

Expected key output (`storescu_exit=0`):

```text
I: Requesting Association
I: Association Accepted (Max Send PDV: 131060)
I: Sending file: /home/<user>/ifgw-dcmtk-demo/src/ct-demo.dcm
I: Converting transfer syntax: Little Endian Explicit -> Little Endian Explicit
I: Sending Store Request (MsgID 1, CT)
XMIT: .
I: Received Store Response (Success)
I: Releasing Association
```

At this point the gateway has completed: TLS handshake → C-STORE receive → atomic Spool and object index write → route match → transfer job creation; the worker then delivers to `PACS_SCP` over outbound TLS.

---

## 7. Verify the Complete Path: Object, Job, File and Audit

### 7.1 Query object status

```bash
SOP_UID='1.2.826.0.1.3680043.10.9999.20261227003'
OBJECT_ID=""
for i in $(seq 1 40); do
  OBJ_JSON=$("${CURL[@]}" "${AUTH[@]}" "$API_URL/api/v1/objects?page=1&pageSize=50")
  OBJECT_ID=$(echo "$OBJ_JSON" | jq -r --arg sop "$SOP_UID" \
    '.items[] | select(.sopInstanceUid==$sop) | .id' | head -1)
  [ -n "$OBJECT_ID" ] && break
  sleep 1
done
echo "object_id=$OBJECT_ID"
echo "$OBJ_JSON" | jq -c --arg sop "$SOP_UID" \
  '.items[] | select(.sopInstanceUid==$sop) | {id,modality,sourceAeTitle,routingStatus,localStorageStatus,jobCount,routeRuleId}'
```

Expected:

```json
{"id":"<object-guid>","modality":"CT","sourceAeTitle":"CT_SCANNER_01","routingStatus":"Routed","localStorageStatus":"Persisted","jobCount":1,"routeRuleId":"<route-guid>"}
```

### 7.2 Query the transfer job

```bash
JOBS_JSON=""
for i in $(seq 1 60); do
  JOBS_JSON=$("${CURL[@]}" "${AUTH[@]}" \
    "$API_URL/api/v1/jobs?objectId=$OBJECT_ID&page=1&pageSize=20")
  JOB_STATUS=$(echo "$JOBS_JSON" | jq -r '.items[0].status // empty')
  [ "$JOB_STATUS" = "Delivered" ] && break
  sleep 1
done
echo "job_status=$JOB_STATUS"
echo "$JOBS_JSON" | jq -c '.items[0] | {id,objectId,destinationId,status,attempts,lastErrorCode,paused}'
JOB_ID=$(echo "$JOBS_JSON" | jq -r '.items[0].id')
"${CURL[@]}" "${AUTH[@]}" "$API_URL/api/v1/jobs/$JOB_ID" \
  | jq -c '{status,attempts,destination:{name:.destination.name,aeTitle:.destination.aeTitle,port:.destination.port},attemptHistory:[.attemptHistory[]|{result,errorCode}]}'
```

Expected `Delivered` with `attempts=1`; job detail similar to:

```json
{"status":"Delivered","attempts":1,"destination":{"name":"PACS Demo TLS","aeTitle":"PACS_SCP","port":11113},"attemptHistory":[{"result":"Success","errorCode":null}]}
```

### 7.3 Check the file received by the simulated PACS

```bash
find "$DEMO/sink" -maxdepth 1 -type f -print
SINK_FILE=$(find "$DEMO/sink" -maxdepth 1 -type f | head -1)
dcmdump +P 0008,0018 +P 0008,0060 +P 0020,000D "$SINK_FILE"
```

Expected: one file in the sink directory (named by `storescp` from modality and SOP UID):

```text
.../ifgw-dcmtk-demo/sink/CT.1.2.826.0.1.3680043.10.9999.20261227003
(0008,0018) UI [1.2.826.0.1.3680043.10.9999.20261227003] #  49, 1 SOPInstanceUID
(0008,0060) CS [CT]                                     #   2, 1 Modality
(0020,000d) UI [1.2.826.0.1.3680043.10.9999.20261227001] #  49, 1 StudyInstanceUID
```

Note: `storescp` log should show `Received Store Request (MsgID 1, CT)`, `storing DICOM file: .../sink/CT...` and `Association Release`; the file size is about 700 bytes (706 bytes observed).

### 7.4 Query audit records

```bash
"${CURL[@]}" "${AUTH[@]}" "$API_URL/api/v1/audit-events?page=1&pageSize=50" \
  | jq -r '.items[] | select(.action=="C_STORE_RECEIVED" or .action=="C_STORE_DELIVERED" or .action=="TRANSFER_JOB_CLAIMED") | [.timestamp,.action,.outcome,.actor] | @tsv'
```

Expected to include (the API returns newest first by default):

```text
2026-12-27T05:15:10.451538+00:00	C_STORE_DELIVERED	Success	WORKER
2026-12-27T05:15:10.181545+00:00	TRANSFER_JOB_CLAIMED	Success	<worker-host>:<pid>:<lease>:w0
2026-12-27T05:15:09.427190+00:00	C_STORE_RECEIVED	Success	CT_SCANNER_01
```

| Audit action | Meaning | Result in this example |
|---|---|---|
| `C_STORE_RECEIVED` | Gateway received and persisted a C-STORE object | `Success`, actor is sender AE `CT_SCANNER_01` |
| `TRANSFER_JOB_CLAIMED` | Worker claimed a delivery job lease | `Success`, actor is worker instance/lease identifier |
| `C_STORE_DELIVERED` | Gateway finished C-STORE delivery to the destination node | `Success`, actor `WORKER` |

### 7.5 Validation summary observed in the lab

| Check | Observed result |
|---|---|
| API HTTPS validation (`curl --cacert ca.crt`) | Passed; `/health/ready` returned `200` + `status=ready` |
| Gateway inbound mTLS `echoscu` | `exit=0` |
| Destination TLS `echoscu` | `exit=0` |
| DCMTK `storescu` over mTLS | `exit=0`, `Received Store Response (Success)` |
| Object state | `modality=CT`, `sourceAeTitle=CT_SCANNER_01`, `routingStatus=Routed`, `localStorageStatus=Persisted`, `jobCount=1` |
| Transfer job | `status=Delivered`, `attempts=1`, no error code |
| Simulated PACS | DICOM file created in `sink/`; `dcmdump` shows matching SOP/Study UID and modality `CT` |
| Audit | `C_STORE_RECEIVED`, `TRANSFER_JOB_CLAIMED`, `C_STORE_DELIVERED` present |
| Anonymous TLS client (no client certificate) | Association failed `exit=1`, `TLS_CERTIFICATE_REJECTED` alert/audit |

---

## 8. Negative Check: mTLS Rejects an Anonymous Client

Connecting to the mTLS-protected gateway listener without a client certificate must be rejected:

```bash
set +e
echoscu +tla +cf "$PKI/ca.crt" +rs "$DEMO/dcmtk-seed.bin" \
  -aet ROGUE_SCU -aec IMAGINGFLOW 127.0.0.1 11112 \
  > "$DEMO/logs/negative-echo.log" 2>&1
NEG_RC=$?
set -e
echo "anonymous_client_cert_exit=$NEG_RC"
cat "$DEMO/logs/negative-echo.log"
```

Expected:

```text
anonymous_client_cert_exit=1
F: Association Request Failed: 0006:0317 Peer aborted Association (or never connected)
```

Then query TLS-related audit/alerts:

```bash
"${CURL[@]}" "${AUTH[@]}" "$API_URL/api/v1/audit-events?page=1&pageSize=50" \
  | jq -r '.items[] | select(.action|test("^TLS_")) | [.timestamp,.action,.outcome,.actor] | @tsv'
```

Expected to show something like:

```text
...	TLS_HANDSHAKE_FAILED	Failure	system
...	TLS_CERTIFICATE_REJECTED	Denied	system
```

This proves `Security__Tls__RequireClientCertificate=true` and `TrustedCaPath` are actually enforced, not just port encryption.

---

## 9. Clean Up the Lab Environment

```bash
for f in "$DEMO"/logs/*.pid; do
  [ -f "$f" ] && kill "$(cat "$f")" 2>/dev/null || true
done
docker rm -f ifgw-demo-postgres >/dev/null 2>&1 || true
```

> If you no longer need `$DEMO`, remove that temporary directory after confirming. **Do not** apply demo cleanup commands to production data directories. Archive/destroy production certificate private keys and CA keys according to your hospital key and media handling policy.

---

## 10. V1.0.0 Boundaries and Production Notes

### 10.1 Product boundaries verified in this example

1. **Management API node C-ECHO and TLS:** In V1.0.0, `POST /api/v1/nodes/{id}/echo` (and the console button) currently probes with plaintext DICOM; against a target with `useTls=true` it returns `502 ECHO_ERROR` (`Connection was lost before an association could be established`), and the destination `storescp` logs `wrong version number`. Use DCMTK `echoscu +tla/+tls` to validate TLS targets; do not treat this as a certificate/TLS misconfiguration. Actual delivery uses TLS according to the node's `useTls` setting.
2. **Outbound DICOM TLS presents no client certificate:** As an SCU delivering to the destination PACS, the Gateway validates the destination server certificate but does not send a client certificate; that is why the destination in this example uses `storescp ... -vc`. If the destination PACS mandates mTLS client authentication, this version cannot satisfy it directly—confirm a solution with the delivery team in advance.
3. **Demo uses `CheckCertificateRevocation=false`:** The private lab CA has no CRL/OCSP. In production with revocation infrastructure, enable revocation checking and ensure network reachability.
4. **Demo uses PEM private keys and plaintext env passwords:** For isolated labs only. Production must use a dedicated service account (`0600`), controlled secret storage, least privilege and secret injection. Never write `ca.key`, PFX passwords or API tokens into shell history, documents or tickets.

### 10.2 What to replace when moving to production

| Area | Demo approach | Production guidance |
|---|---|---|
| PKI | Single self-signed root CA + fixed SAN `127.0.0.1` | Hospital-controlled CA/intermediate CA; SAN uses real DNS/IP; renewal process 30 days before expiry |
| Management entry | Loopback HTTPS `15443` only, `RequireHttps=false` | Reachable only from LAN/VPN; enable `RequireHttps=true`, redirect port and HSTS as appropriate; restrict source networks |
| DICOM inbound | mTLS + `RequireClientCertificate=true` | Keep TLS; roll out mTLS by device capability; maintain allowed client CA/thumbprints and AE allowlist |
| Outbound destination | DCMTK `storescp -vc`, `useTls=true` | Destination PACS authenticates the server certificate only; explicitly document the V1.0.0 no-outbound-client-certificate boundary |
| Storage/backup | Local temp directories, cleanup off | Plan capacity, thresholds, backup and periodic restore drills per the [Installation and Deployment Guide](Installation-and-Deployment-Guide.md) |
| Token | `admin` role, temporary in-memory variable | Use least-privilege role tokens with expiry and revoke immediately after use; protect administrator login separately |
| Audit/logs | Local `logs/`, demo only | Central collection, access restriction, retention per policy; never put tokens/passwords/private keys into screenshots or tickets |

### 10.3 Troubleshooting in this example

| Symptom | What to check |
|---|---|
| `curl: (60) SSL certificate problem` | Did you pass `--cacert "$PKI/ca.crt"`? Does the certificate SAN include `127.0.0.1`? Is the host clock correct? |
| `echoscu`/`storescu` reports `Peer aborted Association` | Client missing `+tls key cert`, or certificate not issued by the CA in `TrustedCaPath`, or certificate expired |
| Destination `storescp` logs `wrong version number` | A plaintext client connected to a TLS port, or the management API C-ECHO was used to test a TLS node; use `echoscu +tla +cf ...` |
| `storescu` succeeds but object cannot be found | Check source AE is `CT_SCANNER_01`, modality is `CT`; check `/health/ready` and worker logs |
| Job is `RetryWait` / `Failed` / `DeadLetter` | Check `lastErrorCode` / `lastErrorMessage` from `GET /api/v1/jobs/{id}`; verify destination `storescp` is listening, destination cert SAN matches CA/address, and node `useTls=true` |
| Service fails to start with certificate/config error | Check `$DEMO/logs/api.log` and `$DEMO/logs/worker.log`; verify PFX password, PFX path, `ca.crt` permissions and env file format |
| Semicolon or `$` in env values causes startup trouble | Demo env file quotes the connection string and hash; load it with `set -a; source ...; set +a` |

---

## 11. Related Documents

- [Function Manual](Function-Manual.md)
- [Installation and Deployment Guide](Installation-and-Deployment-Guide.md)
- [User Manual](User-Manual.md)
- 中文: [DCMTK + TLS 完整收发转发示例](../zh-CN/使用示例-DCMTK-TLS完整流程.md)
- Español: [Ejemplo Completo DCMTK y TLS](../es/Ejemplo-Completo-DCMTK-TLS.md)
