# ImagingFlow Gateway V1.0 使用示例：DCMTK + 私有 CA + TLS 完整收发转发流程

| 项目 | 内容 |
|---|---|
| 适用版本 | ImagingFlow Gateway `1.0.0`（Linux x64 发布包） |
| 示例目标 | 用 **DCMTK + OpenSSL 私有 CA** 模拟“影像设备发送 → 网关接收/存储/路由 → 目标 PACS 接收”的完整流程，全程启用 DICOM TLS/mTLS 和管理 API HTTPS |
| 适用读者 | 实施工程师、运维工程师、集成测试人员；文档包含全部可复制命令与预期输出 |
| 实测环境 | Linux x86_64；DCMTK `3.6.6`（`storescu` / `storescp` / `echoscu` / `dump2dcm` / `dcmdump`）；OpenSSL 3.x；PostgreSQL 16（Docker）；ImagingFlow Gateway `1.0.0` 发布包 |
| 环境要求 | 仅在**隔离实验机**或临时测试环境执行；示例监听 `127.0.0.1` 的 `15432/15443/11112/11113`，请勿直接在生产网关主机执行或与现有服务端口冲突 |
| 配套文档 | [功能说明书](功能说明书.md) · [安装部署手册](安装部署手册.md) · [使用手册](使用手册.md) |

> **示例性质说明**
> - 本示例使用单项私有根 CA、自建演示密码、回环地址和 DCMTK 明文私钥文件，目的是把协议流程完整跑通，**不是生产安全配置模板**。
> - 所有实际运行输出（GUID、时间戳、令牌前缀、文件大小等）每次演练都会不同；本文给出的是实测时观察到的结构与关键值。
> - 示例中的患者/检查数据全部为合成数据（`DEMO^PATIENT`），不包含真实患者信息。

---

## 0. 流程总览

![DCMTK 与 ImagingFlow Gateway 私有 CA 和 TLS 端到端示例](../assets/dcmtk-tls-example-flow.svg)

*图 1：完整实验拓扑。OpenSSL 私有根 CA 签发 4 张证书；DCMTK `storescu` 以 mTLS 发送 C-STORE 到网关 `:11112`；网关落 Spool/PostgreSQL、按模态与来源 AE 匹配路由；Worker 以 TLS 出站投递到 DCMTK `storescp`（PACS 模拟端）`:11113`；匿名客户端会被拒绝。*

![网关内部接收、持久化、路由与投递流程](../assets/workflow-receive-route.svg)

*图 2：网关内部处理顺序。接收成功后先原子写 Spool 与索引，再匹配路由并异步投递；最终以对象/任务/审计记录验证结果。*

**本示例会完成以下动作：**

| 步骤 | 动作 | 关键验证结果 |
|---|---|---|
| 1 | 解压并安装 `1.0.0` 发布包，启动 PostgreSQL 16 | 安装脚本完成，数据库就绪 |
| 2 | 用 OpenSSL 建立演示私有 CA，签发 4 张叶子证书 | 4 张证书 `openssl verify` 均为 `OK`，SAN 含 `IP:127.0.0.1` |
| 3 | 写入 Gateway 环境配置，执行数据库迁移并启动 API/Worker | `/health/ready` 返回 `status=ready`，`database/spool/dicom_listener` 均 `healthy` |
| 4 | 启动 DCMTK `storescp`（TLS），用 `echoscu` 验证两端 | 网关 mTLS 回显 `exit=0`；目标 TLS 回显 `exit=0` |
| 5 | 通过 HTTPS 管理 API 登录、创建令牌、创建目标节点和路由 | 节点 `useTls=true`，路由条件为 `modality=CT` 且 `sourceAeTitle=CT_SCANNER_01` |
| 6 | 用 `dump2dcm` 生成合成 CT，`storescu` 以 mTLS 发送到网关 | `storescu` `exit=0`，返回 `Received Store Response (Success)` |
| 7 | 查询对象、任务、审计与 PACS 模拟端落盘文件 | 对象 `routingStatus=Routed`、`localStorageStatus=Persisted`；任务 `Delivered`、`attempts=1`；审计含 `C_STORE_RECEIVED` / `C_STORE_DELIVERED` |
| 8 | 反向验证：不带客户端证书的匿名 TLS 请求 | 关联被拒绝，`exit=1`；审计/告警记录 `TLS_CERTIFICATE_REJECTED` |

**端口与目录规划：**

| 组件 | 地址 | 用途 |
|---|---|---|
| PostgreSQL 16（Docker） | `127.0.0.1:15432` | Gateway 元数据、任务、审计、用户 |
| Gateway API（HTTPS） | `127.0.0.1:15443` | 管理 API、健康检查、审计查询 |
| Gateway DICOM SCP（mTLS） | `127.0.0.1:11112` | AE `IMAGINGFLOW`，接收 C-ECHO/C-STORE |
| DCMTK `storescp`（TLS） | `127.0.0.1:11113` | 模拟目标 PACS，AE `PACS_SCP` |
| `$DEMO/opt/current` | 安装目录 | `api/ImagingFlow.Gateway.ApiHost`、`worker/ImagingFlow.Gateway.WorkerHost` |
| `$DEMO/etc/imagingflow.env` | 配置文件（0600） | 连接串、HTTPS/TLS、存储与 bootstrap 配置 |
| `$DEMO/pki` / `$DEMO/certs` | 私有 CA/证书 | `ca.key` 仅留本地；`*.pfx` 给 Gateway；PEM 给 DCMTK |
| `$DEMO/data` / `$DEMO/sink` | 数据目录 | Spool/索引与 PACS 模拟端接收文件 |

**先准备终端变量（后续代码块假设当前 shell 已设置）：**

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

## 1. 准备：确认工具、安装发布包、启动 PostgreSQL

### 1.1 检查工具

```bash
for c in openssl storescu storescp echoscu dump2dcm dcmdump curl jq docker python3; do
  printf '%-10s ' "$c"; command -v "$c" || echo 'MISSING'
done
docker info >/dev/null && echo 'docker: OK'
```

要求：DCMTK 需支持 `+tls`、`+tla`、`+cf`、`+rs`（本示例在 DCMTK 3.6.6 验证）；OpenSSL 3.x；PostgreSQL 镜像 `postgres:16-alpine` 可拉取。

### 1.2 解压并安装 1.0.0 发布包

在仓库根目录执行（如只拿到发布包，将第一个路径替换为实际 `.tar.gz` 路径）：

```bash
tar -xzf artifacts/release/imagingflow-gateway-1.0.0-linux-x64.tar.gz -C "$DEMO/pkg"
bash "$DEMO/pkg/install.sh" \
  --prefix "$DEMO/opt" \
  --config-dir "$DEMO/etc" \
  --data-dir "$DEMO/data" \
  --backup-dir "$DEMO/backup" \
  --no-systemd --skip-user --skip-start
```

预期输出中可见：

```text
[install] 安装完成：1.0.0
```

> 实验使用 `--no-systemd --skip-user --skip-start`，由当前普通用户手工启动；生产安装请按[安装部署手册](安装部署手册.md)使用 systemd 与专用账号。

### 1.3 启动一次性 PostgreSQL 16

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

预期最后一行类似：`/var/run/postgresql:5432 - accepting connections`。

---

## 2. 私有 CA 签发证书（OpenSSL）

本示例不使用公共 CA，而是模拟医院内网私有 CA：一个根 CA 签发 4 张角色证书。

| 证书 | 用途 | 私钥/容器 | SAN/扩展 |
|---|---|---|---|
| `gateway-admin.pfx` | Gateway 管理 API HTTPS `:15443` | PFX（密码保护） | `DNS:localhost, IP:127.0.0.1`，`serverAuth` |
| `gateway-dicom.pfx` | Gateway DICOM TLS 服务端 `:11112` | PFX（密码保护） | 同上 |
| `pacs-destination.crt/.key` | DCMTK `storescp` 服务端 `:11113` | PEM | 同上 |
| `ct-scanner-01.crt/.key` | DCMTK `storescu` 客户端证书（mTLS） | PEM | `clientAuth` |

### 2.1 创建根 CA 与签发配置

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

### 2.2 签发根 CA 与 4 张叶子证书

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

> 生产环境把 `CN`/`server_alt` 换成真实主机名或 IP，并确保证书 SAN 与 Gateway/设备实际连接的地址完全一致；否则 TLS 校验会失败。根 CA 私钥 `private/ca.key` 不应放在 Gateway 可读目录，长期应离线或放入受控密钥设施。

### 2.3 验证并生成 PKCS#12 文件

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

预期关键输出：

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

> DCMTK `storescu`/`storescp` 在本示例使用 PEM 私钥文件，演示环境依靠文件权限（`0600`）保护；生产应使用加密私钥、受限服务账号和密钥管理系统，并只拷贝到对应角色的主机。

---

## 3. 配置并启动 ImagingFlow Gateway（HTTPS + DICOM TLS/mTLS）

### 3.1 生成管理员密码哈希

`Auth__BootstrapAdminUser` / `Auth__BootstrapAdminPasswordHash` 只在数据库首次没有用户时创建管理员；哈希格式为 `PBKDF2$SHA256$210000$<saltBase64>$<hashBase64>`。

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

### 3.2 写入演示环境配置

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

**关键配置说明：**

| 配置项 | 本示例值 | 作用 |
|---|---|---|
| `Api__ListenUrl` | `https://127.0.0.1:15443` | 管理 API 启用 HTTPS |
| `Security__Https__CertificatePath` / `CertificatePassword` | `gateway-admin.pfx` / 演示密码 | HTTPS 服务端证书与私钥容器 |
| `Security__Https__RequireHttps` | `false` | 实验只监听 HTTPS，无并行 HTTP 端口；生产如同时开 HTTP，应设为 `true` 并配置跳转端口/HSTS |
| `Dicom__AeTitle` / `Dicom__ListenIpAddress` / `Dicom__ListenPort` | `IMAGINGFLOW` / `127.0.0.1` / `11112` | 网关接收 AE 与监听地址 |
| `Security__Tls__Enabled` | `true` | 启用 DICOM TLS |
| `Security__Tls__CertificatePath` / `CertificatePassword` | `gateway-dicom.pfx` / 演示密码 | DICOM TLS 服务端证书；出站到 PACS 也使用该运行的 TLS 信任配置 |
| `Security__Tls__TrustedCaPath` | `ca.crt` | 校验入站客户端证书与出站目标服务器证书的信任根 |
| `Security__Tls__RequireClientCertificate` | `true` | 入站 mTLS：要求并校验证书，匿名客户端被拒绝 |
| `Security__Tls__Protocols__0/1` | `Tls12` / `Tls13` | 仅允许 TLS 1.2/1.3 |
| `Security__Tls__CheckCertificateRevocation` | `false` | 演示自签 CA 无 CRL/OCSP；生产按 PKI 能力设为 `true` |
| `Security__Tls__CertificateRotationCheckIntervalSeconds` | `30` | 周期检查证书热轮换；演示缩短便于验证，生产可保持默认 |
| `Storage__CleanupEnabled` | `false` | 自动清理默认关闭，示例不启用归档/清理 |

### 3.3 执行数据库迁移

```bash
(
  set -a
  source "$DEMO/etc/imagingflow.env"
  set +a
  "$DEMO/opt/current/api/ImagingFlow.Gateway.ApiHost" --migrate
)
echo "migrate_exit=$?"
```

预期 `migrate_exit=0`。V1.0.0 迁移链共 9 项，末项为 `20261225053759_M6ResearchSchema`。

### 3.4 启动 API Host、Worker Host 与 DCMTK 目标 SCP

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

预期健康响应：

```json
{"status":"ready","service":"ImagingFlow Gateway API","checks":{"database":"healthy","spool":"healthy","dicom_listener":"healthy"}}
```

同时启动 DCMTK 目标 SCP（TLS 服务端，模拟 PACS）：

```bash
head -c 512 /dev/urandom > "$DEMO/dcmtk-seed.bin"
nohup storescp +tls "$PKI/pacs-destination.key" "$PKI/pacs-destination.crt" \
  +cf "$PKI/ca.crt" +rs "$DEMO/dcmtk-seed.bin" -vc -v \
  -aet PACS_SCP -od "$DEMO/sink" -p 11113 \
  > "$DEMO/logs/storescp.log" 2>&1 &
echo $! > "$DEMO/logs/storescp.log.pid"
sleep 1
```

参数解释：

- `+tls <key> <cert>`：`storescp` 作为 TLS 服务端提供证书和私钥；
- `+cf ca.crt`：信任私有 CA，用于校验可能出现的客户端证书；
- `-vc`：如果对端提供证书则校验，但不强制要求客户端证书。**这是为了匹配 V1.0.0 网关出站 DICOM TLS 不携带客户端证书的行为**；
- `+rs seed.bin`：DCMTK TLS 随机数种子文件；
- `-od sink`：收到的 C-STORE 对象写入该目录。

---

## 4. TLS 连通性验证（DCMTK `echoscu`）

### 4.1 客户端 mTLS 验证网关 DICOM 入口

```bash
echoscu +tls "$PKI/ct-scanner-01.key" "$PKI/ct-scanner-01.crt" \
  +cf "$PKI/ca.crt" +rs "$DEMO/dcmtk-seed.bin" \
  -aet CT_SCANNER_01 -aec IMAGINGFLOW 127.0.0.1 11112
echo "gateway_mtls_echo_exit=$?"
```

预期 `gateway_mtls_echo_exit=0`。这里客户端提供了 `ct-scanner-01` 证书与私钥，并通过 `ca.crt` 校验网关服务端证书；网关同时验证客户端证书链。

### 4.2 匿名 TLS（服务端认证）验证目标 `storescp`

```bash
echoscu +tla +cf "$PKI/ca.crt" +rs "$DEMO/dcmtk-seed.bin" \
  -aet DEMO_VERIFY -aec PACS_SCP 127.0.0.1 11113
echo "destination_tls_echo_exit=$?"
```

预期 `destination_tls_echo_exit=0`。`+tla` 表示使用 TLS 但不提供客户端证书，`+cf` 仍然校验目标服务端证书；`storescp -vc` 接受该连接。

> **为什么不用管理 API 的 C-ECHO 验证 TLS 节点？** 实测 V1.0.0 中 `POST /api/v1/nodes/{id}/echo`（以及控制台同名按钮）当前按明文 DICOM 发起探测；对 `useTls=true` 的目标会返回 `502 ECHO_ERROR`，同时 `storescp` 日志出现 `wrong version number`。对 TLS 目标请使用本节的 DCMTK `echoscu` 验证，并以实际投递任务状态为准。详见第 8 节边界说明。

---

## 5. 通过 HTTPS 管理 API 创建令牌、节点与路由

### 5.1 登录并创建 API 令牌

```bash
CURL=(curl --noproxy '*' --cacert "$PKI/ca.crt" -sS)
COOKIE="$DEMO/cookies.txt"
rm -f "$DEMO/cookies.txt"

"${CURL[@]}" -c "$COOKIE" -o /dev/null -w 'login_http=%{http_code}\n' \
  -X POST "$API_URL/login" \
  --data-urlencode username=admin \
  --data-urlencode "password=$ADMIN_PASSWORD"
```

预期 `login_http=302`（登录成功后重定向到 `/`）。

```bash
TOKEN_JSON=$("${CURL[@]}" -b "$COOKIE" -H 'Content-Type: application/json' \
  -X POST "$API_URL/api/v1/auth/tokens" \
  -d '{"name":"dcmtk-demo","role":"admin"}')
TOKEN=$(echo "$TOKEN_JSON" | jq -r .token)
echo "token_prefix=$(echo "$TOKEN_JSON" | jq -r .prefix) token_len=${#TOKEN}"
AUTH=(-H "X-Api-Key: $TOKEN")
```

预期 `token_prefix=XXXXXXXX token_len=77`（前缀与令牌每次不同；原始令牌只在创建响应中出现一次，请勿打印或保存到日志）。

### 5.2 创建 TLS 目标节点

```bash
NODE_JSON=$("${CURL[@]}" "${AUTH[@]}" -H 'Content-Type: application/json' \
  -X POST "$API_URL/api/v1/nodes" \
  -d '{"name":"PACS Demo TLS","aeTitle":"PACS_SCP","host":"127.0.0.1","port":11113,"role":"Remote","enabled":true,"useTls":true}')
echo "$NODE_JSON" | jq .
NODE_ID=$(echo "$NODE_JSON" | jq -r .id)
```

预期响应（ID 每次不同）：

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

### 5.3 创建路由规则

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

预期响应：

```json
{
  "id": "ae669a49-32c3-4e06-a41d-9a785c8e7f60",
  "priority": 10,
  "conditions": "{\"modality\":\"CT\",\"sourceAeTitle\":\"CT_SCANNER_01\"}",
  "destinationIds": ["68cffd13-3a6e-4e83-a775-1eed888aeff3"],
  "enabled": true
}
```

规则含义：仅当对象模态为 `CT` 且来源 Calling AE Title 为 `CT_SCANNER_01` 时，投递到刚创建的 TLS 目标节点；其他对象不命中该规则。

---

## 6. 生成合成 DICOM 并 mTLS 发送

### 6.1 用 `dump2dcm` 生成最小 CT 对象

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

预期生成约 686 字节的 Explicit VR Little Endian DICOM 文件。固定 UID 仅用于演示；重复演练请使用全新数据库/空 sink 目录，或修改 Study/Series/SOP UID，避免与已有对象冲突。

### 6.2 用 `storescu` 以 mTLS 发送到网关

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

预期关键输出（`storescu_exit=0`）：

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

此时网关已完成：TLS 握手 → `C-STORE` 接收 → 原子写 Spool 与对象索引 → 路由规则匹配 → 创建投递任务；Worker 随后以 TLS 出站发送到 `PACS_SCP`。

---

## 7. 验证完整链路：对象、任务、落盘与审计

### 7.1 查询对象状态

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

预期：

```json
{"id":"<object-guid>","modality":"CT","sourceAeTitle":"CT_SCANNER_01","routingStatus":"Routed","localStorageStatus":"Persisted","jobCount":1,"routeRuleId":"<route-guid>"}
```

### 7.2 查询投递任务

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

预期状态为 `Delivered`、`attempts=1`，任务详情类似：

```json
{"status":"Delivered","attempts":1,"destination":{"name":"PACS Demo TLS","aeTitle":"PACS_SCP","port":11113},"attemptHistory":[{"result":"Success","errorCode":null}]}
```

### 7.3 验证 PACS 模拟端落盘文件

```bash
find "$DEMO/sink" -maxdepth 1 -type f -print
SINK_FILE=$(find "$DEMO/sink" -maxdepth 1 -type f | head -1)
dcmdump +P 0008,0018 +P 0008,0060 +P 0020,000D "$SINK_FILE"
```

预期 sink 目录出现一个文件（名称由 `storescp` 按模态与 SOP UID 生成）：

```text
.../ifgw-dcmtk-demo/sink/CT.1.2.826.0.1.3680043.10.9999.20261227003
(0008,0018) UI [1.2.826.0.1.3680043.10.9999.20261227003] #  49, 1 SOPInstanceUID
(0008,0060) CS [CT]                                     #   2, 1 Modality
(0020,000d) UI [1.2.826.0.1.3680043.10.9999.20261227001] #  49, 1 StudyInstanceUID
```

说明：`storescp` 日志中应出现 `Received Store Request (MsgID 1, CT)`、`storing DICOM file: .../sink/CT...` 和 `Association Release`；文件大小约 700 字节（实测 706 字节）。

### 7.4 查询审计记录

```bash
"${CURL[@]}" "${AUTH[@]}" "$API_URL/api/v1/audit-events?page=1&pageSize=50" \
  | jq -r '.items[] | select(.action=="C_STORE_RECEIVED" or .action=="C_STORE_DELIVERED" or .action=="TRANSFER_JOB_CLAIMED") | [.timestamp,.action,.outcome,.actor] | @tsv'
```

预期包含（接口默认按时间倒序，最新在前）：

```text
2026-12-27T05:15:10.451538+00:00	C_STORE_DELIVERED	Success	WORKER
2026-12-27T05:15:10.181545+00:00	TRANSFER_JOB_CLAIMED	Success	<worker-host>:<pid>:<lease>:w0
2026-12-27T05:15:09.427190+00:00	C_STORE_RECEIVED	Success	CT_SCANNER_01
```

| 审计动作 | 含义 | 本示例结果 |
|---|---|---|
| `C_STORE_RECEIVED` | 网关接收并持久化一个 C-STORE 对象 | `Success`，操作者为发送端 AE `CT_SCANNER_01` |
| `TRANSFER_JOB_CLAIMED` | Worker 获取一个投递任务租约 | `Success`，操作者为 Worker 实例/租约标识 |
| `C_STORE_DELIVERED` | 网关向目标节点完成 C-STORE 投递 | `Success`，操作者为 `WORKER` |

### 7.5 实测验收摘要

| 验证点 | 实测结果 |
|---|---|
| API HTTPS 证书校验（`curl --cacert ca.crt`） | 成功，`/health/ready` 返回 `200` + `status=ready` |
| 网关入站 mTLS `echoscu` | `exit=0` |
| 目标端 TLS `echoscu` | `exit=0` |
| DCMTK `storescu` 经 mTLS 发送 | `exit=0`，`Received Store Response (Success)` |
| 对象状态 | `modality=CT`、`sourceAeTitle=CT_SCANNER_01`、`routingStatus=Routed`、`localStorageStatus=Persisted`、`jobCount=1` |
| 投递任务 | `status=Delivered`、`attempts=1`，无错误码 |
| PACS 模拟端 | `sink/` 生成 DICOM 文件，`dcmdump` 读到一致的 SOP/Study UID 与模态 `CT` |
| 审计 | 存在 `C_STORE_RECEIVED`、`TRANSFER_JOB_CLAIMED`、`C_STORE_DELIVERED` |
| 匿名 TLS 客户端（无客户端证书） | 关联失败 `exit=1`，`TLS_CERTIFICATE_REJECTED` 告警/审计 |

---

## 8. 反向验证：mTLS 拒绝匿名客户端

不带客户端证书连接要求 mTLS 的网关入口，应被拒绝：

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

预期：

```text
anonymous_client_cert_exit=1
F: Association Request Failed: 0006:0317 Peer aborted Association (or never connected)
```

随后查询 TLS 相关审计/告警：

```bash
"${CURL[@]}" "${AUTH[@]}" "$API_URL/api/v1/audit-events?page=1&pageSize=50" \
  | jq -r '.items[] | select(.action|test("^TLS_")) | [.timestamp,.action,.outcome,.actor] | @tsv'
```

预期可见类似：

```text
...	TLS_HANDSHAKE_FAILED	Failure	system
...	TLS_CERTIFICATE_REJECTED	Denied	system
```

这证明 `Security__Tls__RequireClientCertificate=true` 与 `TrustedCaPath` 真正生效，不是仅开启端口加密。

---

## 9. 清理演示环境

```bash
for f in "$DEMO"/logs/*.pid; do
  [ -f "$f" ] && kill "$(cat "$f")" 2>/dev/null || true
done
docker rm -f ifgw-demo-postgres >/dev/null 2>&1 || true
```

> 演示结束后如不再需要 `$DEMO`，可自行确认后删除该临时目录；**不要**把示例的清理命令套用到生产数据目录。生产环境证书私钥与 CA 私钥的归档/销毁应遵循医院密钥与介质管理制度。

---

## 10. V1.0.0 边界与生产注意事项

### 10.1 本示例已验证的产品边界

1. **管理 API 节点 C-ECHO 与 TLS：** V1.0.0 的 `POST /api/v1/nodes/{id}/echo`（以及控制台同名按钮）当前按明文 DICOM 探测；对 `useTls=true` 的节点会返回 `502 ECHO_ERROR`（`Connection was lost before an association could be established`），目标 `storescp` 日志为 `wrong version number`。验证 TLS 目标请使用 DCMTK `echoscu +tla/+tls`；不要据此判断证书或 TLS 配置错误，实际投递按节点 `useTls` 使用 TLS。
2. **出站 DICOM TLS 不携带客户端证书：** Gateway 作为 SCU 出站到目标 PACS 时只校验证书目标服务端，不发送客户端证书；因此本示例目标端使用 `storescp ... -vc`。如果目标 PACS 强制要求 mTLS 客户端认证，当前版本无法直接满足，需要提前与交付团队确认方案。
3. **演示用 `CheckCertificateRevocation=false`：** 私有实验 CA 没有 CRL/OCSP。生产环境如有吊销设施，应启用吊销检查并保证网络可达。
4. **演示用 PEM 私钥与明文环境文件密码：** 仅用于隔离实验；生产必须使用专用服务账号（`0600`）、受控密钥存储、最小权限和秘密注入；不要把 `ca.key`、PFX 密码、API 令牌写入命令历史、文档或工单。

### 10.2 迁移到生产时应替换的内容

| 项目 | 演示做法 | 生产建议 |
|---|---|---|
| PKI | 单根自签 CA + 固定 SAN `127.0.0.1` | 医院受控 CA/中间 CA；SAN 使用真实 DNS/IP；建立到期前 30 天续期流程 |
| 管理入口 | 仅回环 HTTPS `15443`，`RequireHttps=false` | 仅内网/VPN 可达；按需启用 `RequireHttps=true`、跳转端口、HSTS；限制来源网段 |
| DICOM 入站 | mTLS + `RequireClientCertificate=true` | 保持 TLS，按设备能力逐步开启 mTLS；维护允许的客户端 CA/指纹与 AE 白名单 |
| 出站目标 | DCMTK `storescp -vc`，`useTls=true` | 目标 PACS 只做服务端 TLS 校验；明确记录 V1.0.0 出站无客户端证书的限制 |
| 存储与备份 | 本地临时目录，自动清理关闭 | 按[安装部署手册](安装部署手册.md)规划容量、阈值、备份与定期恢复演练 |
| 令牌 | `admin` 角色、临时内存变量 | 使用最小角色令牌、设置过期时间、用完即撤销；管理员登录另行加强保护 |
| 审计/日志 | 本地 `logs/`，仅供演示 | 集中收集、限制访问、按制度保留；不要把令牌/密码/私钥写入截图或工单 |

### 10.3 常见故障定位（本示例环境）

| 现象 | 排查要点 |
|---|---|
| `curl: (60) SSL certificate problem` | 是否带了 `--cacert "$PKI/ca.crt"`；证书 SAN 是否包含访问地址 `127.0.0.1`；本机时间是否正确 |
| `echoscu`/`storescu` 报 `Peer aborted Association` | 客户端未带 `+tls key cert`，或证书不是由 `TrustedCaPath` 的 CA 签发，或证书过期 |
| 目标 `storescp` 报 `wrong version number` | 用明文客户端连接了 TLS 端口，或误用了管理 API 的 C-ECHO 测试 TLS 节点；改用 `echoscu +tla +cf ...` |
| `storescu` 成功但对象查不到 | 检查来源 AE 是否为 `CT_SCANNER_01`、模态是否为 `CT`；查看 `/health/ready` 与 Worker 日志 |
| 任务为 `RetryWait` / `Failed` / `DeadLetter` | 查看 `GET /api/v1/jobs/{id}` 的 `lastErrorCode`、`lastErrorMessage`；检查目标 `storescp` 是否监听、目标证书 SAN 与 CA 是否匹配、节点 `useTls=true` |
| 服务启动失败提示证书/配置错误 | 查看 `$DEMO/logs/api.log`、`$DEMO/logs/worker.log`；检查 PFX 密码、PFX 路径、`ca.crt` 权限及 env 文件格式 |
| 环境变量含分号或 `$` 导致启动异常 | 演示 env 文件使用双引号/单引号包裹连接串与哈希；确认用 `set -a; source ...; set +a` 加载 |

---

## 11. 相关文档

- [功能说明书](功能说明书.md)
- [安装部署手册](安装部署手册.md)
- [使用手册](使用手册.md)
- English: [DCMTK TLS End-to-End Example](../en/DCMTK-TLS-End-to-End-Example.md)
- Español: [Ejemplo Completo DCMTK y TLS](../es/Ejemplo-Completo-DCMTK-TLS.md)
