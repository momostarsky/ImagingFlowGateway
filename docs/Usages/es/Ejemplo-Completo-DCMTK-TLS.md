# ImagingFlow Gateway V1.0 — Ejemplo de uso: DCMTK + CA privada + TLS, recepción, enrutamiento y reenvío completos

| Elemento | Detalle |
|---|---|
| Versión del producto | ImagingFlow Gateway `1.0.0` (paquete Linux x64) |
| Objetivo del ejemplo | Simular con **DCMTK + una CA privada de OpenSSL** el flujo completo «equipo envía → pasarela recibe/almacena/enruta → PACS destino recibe», con DICOM TLS/mTLS y HTTPS en la API de administración durante todo el proceso |
| Lectores previstos | Ingenieros de implantación, operaciones y pruebas de integración; se incluyen todos los comandos y las salidas observadas |
| Entorno validado | Linux x86_64; DCMTK `3.6.6` (`storescu` / `storescp` / `echoscu` / `dump2dcm` / `dcmdump`); OpenSSL 3.x; PostgreSQL 16 (Docker); paquete de ImagingFlow Gateway `1.0.0` |
| Restricción de entorno | Ejecutar solo en una **máquina de laboratorio aislada** o entorno temporal. El ejemplo escucha en `127.0.0.1` los puertos `15432/15443/11112/11113`; no lo ejecute directamente en el servidor de producción ni choque con puertos de servicios existentes |
| Documentos relacionados | [Manual de Funciones](Manual-de-Funciones.md) · [Manual de Instalación y Despliegue](Manual-de-Instalación-y-Despliegue.md) · [Manual de Usuario](Manual-de-Usuario.md) |

> **Naturaleza de este ejemplo**
> - El ejemplo usa una única CA raíz privada, contraseñas de demostración, direcciones de loopback y claves privadas PEM para DCMTK. Su fin es recorrer el flujo de protocolo de principio a fin; **no es una plantilla de seguridad de producción**.
> - Los valores de ejecución (GUID, marcas de tiempo, prefijos de token, tamaños de archivo) cambian en cada ejecución; aquí se muestran las estructuras y los valores clave observados durante la validación.
> - Todos los datos de paciente/estudio son sintéticos (`DEMO^PATIENT`); no intervienen datos reales de pacientes.

---

## 0. Visión general del flujo

![Ejemplo completo de CA privada, TLS y DCMTK con ImagingFlow Gateway](../assets/dcmtk-tls-example-flow.svg)

*Figura 1: Topología completa del laboratorio. Una CA raíz privada de OpenSSL firma cuatro certificados. DCMTK `storescu` envía un C-STORE por mTLS a la pasarela `:11112`; la pasarela persiste en Spool/PostgreSQL y aplica una ruta por modalidad y AE de origen; el worker entrega por TLS de salida a DCMTK `storescp` (PACS simulado) `:11113`; un cliente anónimo es rechazado.*

![Flujo interno de recepción, persistencia, enrutamiento y entrega](../assets/workflow-receive-route.svg)

*Figura 2: Orden interno. Tras recibir con éxito, la imagen se escribe atómicamente en Spool y se indexa; después se aplica la ruta y se entrega de forma asíncrona. El resultado se verifica con objeto, tarea y registros de auditoría.*

**Qué se consigue en este ejemplo:**

| Paso | Acción | Resultado clave que se verifica |
|---|---|---|
| 1 | Descomprimir e instalar el paquete `1.0.0`; iniciar PostgreSQL 16 | Instalador completado y base de datos lista |
| 2 | Crear una CA privada de demostración con OpenSSL y emitir cuatro certificados hoja | Los cuatro pasan `openssl verify` como `OK` y la SAN contiene `IP:127.0.0.1` |
| 3 | Escribir la configuración del entorno, migrar la base y arrancar API/Worker | `/health/ready` devuelve `status=ready` con `database/spool/dicom_listener` en `healthy` |
| 4 | Arrancar DCMTK `storescp` con TLS y probar ambos extremos con `echoscu` | Eco mTLS de la pasarela `exit=0`; eco TLS del destino `exit=0` |
| 5 | Iniciar sesión por la API HTTPS; crear token, nodo destino y ruta | Nodo `useTls=true`; condición de ruta `modality=CT` y `sourceAeTitle=CT_SCANNER_01` |
| 6 | Generar una TC sintética con `dump2dcm` y enviarla con `storescu` por mTLS | `storescu` `exit=0`; recibe `Received Store Response (Success)` |
| 7 | Consultar objeto, tarea, auditoría y archivo en el PACS simulado | Objeto `routingStatus=Routed`, `localStorageStatus=Persisted`; tarea `Delivered`, `attempts=1`; auditoría con `C_STORE_RECEIVED` y `C_STORE_DELIVERED` |
| 8 | Prueba negativa: TLS anónimo sin certificado de cliente | Asociación rechazada, `exit=1`; auditoría/alerta `TLS_CERTIFICATE_REJECTED` |

**Plan de puertos y directorios:**

| Componente | Dirección | Uso |
|---|---|---|
| PostgreSQL 16 (Docker) | `127.0.0.1:15432` | Metadatos, tareas, auditoría y usuarios de la pasarela |
| API de la pasarela (HTTPS) | `127.0.0.1:15443` | API de administración, comprobaciones de salud, consulta de auditoría |
| SCP DICOM de la pasarela (mTLS) | `127.0.0.1:11112` | AE `IMAGINGFLOW`; recibe C-ECHO/C-STORE |
| DCMTK `storescp` (TLS) | `127.0.0.1:11113` | PACS destino simulado, AE `PACS_SCP` |
| `$DEMO/opt/current` | Prefijo de instalación | `api/ImagingFlow.Gateway.ApiHost`, `worker/ImagingFlow.Gateway.WorkerHost` |
| `$DEMO/etc/imagingflow.env` | Configuración (`0600`) | Cadena de conexión, HTTPS/TLS, almacenamiento y bootstrap |
| `$DEMO/pki` / `$DEMO/certs` | CA privada / certificados | `ca.key` queda solo en local; `*.pfx` para la pasarela; PEM para DCMTK |
| `$DEMO/data` / `$DEMO/sink` | Directorios de datos | Spool/índice y archivos recibidos por el PACS simulado |

**Prepare primero las variables de terminal (los bloques siguientes suponen que están exportadas):**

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

## 1. Preparación: comprobar herramientas, instalar el paquete y arrancar PostgreSQL

### 1.1 Comprobar herramientas disponibles

```bash
for c in openssl storescu storescp echoscu dump2dcm dcmdump curl jq docker python3; do
  printf '%-10s ' "$c"; command -v "$c" || echo 'MISSING'
done
docker info >/dev/null && echo 'docker: OK'
```

Requisitos: DCMTK con soporte de `+tls`, `+tla`, `+cf`, `+rs` (validado con DCMTK 3.6.6); OpenSSL 3.x; la imagen `postgres:16-alpine` descargable por Docker.

### 1.2 Descomprimir e instalar el paquete 1.0.0

Ejecutar desde la raíz del repositorio (si solo dispone del paquete `.tar.gz`, sustituya la primera ruta por la ubicación real):

```bash
tar -xzf artifacts/release/imagingflow-gateway-1.0.0-linux-x64.tar.gz -C "$DEMO/pkg"
bash "$DEMO/pkg/install.sh" \
  --prefix "$DEMO/opt" \
  --config-dir "$DEMO/etc" \
  --data-dir "$DEMO/data" \
  --backup-dir "$DEMO/backup" \
  --no-systemd --skip-user --skip-start
```

La salida esperada incluye:

```text
[install] 安装完成：1.0.0
```

(El instalador imprime sus mensajes de estado en chino; la línea anterior significa que se completó la instalación de la versión 1.0.0.)

> El laboratorio usa `--no-systemd --skip-user --skip-start` y arranca los procesos manualmente con el usuario normal actual. Para producción, siga el [Manual de Instalación y Despliegue](Manual-de-Instalación-y-Despliegue.md) y use systemd y una cuenta dedicada.

### 1.3 Arrancar un PostgreSQL 16 desechable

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

La última línea debe ser similar a `/var/run/postgresql:5432 - accepting connections`.

---

## 2. Emitir certificados desde una CA privada (OpenSSL)

En lugar de una CA pública, el ejemplo simula una CA interna del hospital: una CA raíz firma cuatro certificados de rol.

| Certificado | Uso | Clave/contenedor | SAN/extensiones |
|---|---|---|---|
| `gateway-admin.pfx` | HTTPS de la API de administración `:15443` | PFX (protegido con contraseña) | `DNS:localhost, IP:127.0.0.1`, `serverAuth` |
| `gateway-dicom.pfx` | Servidor DICOM TLS de la pasarela `:11112` | PFX (protegido con contraseña) | Igual que el anterior |
| `pacs-destination.crt/.key` | Servidor DCMTK `storescp` `:11113` | PEM | Igual que el anterior |
| `ct-scanner-01.crt/.key` | Certificado de cliente DCMTK `storescu` (mTLS) | PEM | `clientAuth` |

### 2.1 Crear la CA raíz y la configuración de emisión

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

### 2.2 Emitir la CA raíz y los cuatro certificados hoja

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

> En producción, sustituya `CN`/`server_alt` por los nombres DNS o IP reales y asegúrese de que la SAN del certificado coincide exactamente con la dirección que usan la pasarela o el equipo; si no, fallará la validación TLS. La clave privada de la CA raíz `private/ca.key` no debe quedar accesible al servicio de la pasarela y debe conservarse offline o en instalaciones de clave controladas.

### 2.3 Verificar y preparar archivos PKCS#12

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

Salida clave esperada:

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

> En este ejemplo, DCMTK `storescu`/`storescp` usan archivos PEM de clave privada protegidos con permisos (`0600`). En producción use claves cifradas, cuentas de servicio restringidas y un sistema de gestión de claves, y copie cada clave solo al host de su rol.

---

## 3. Configurar y arrancar ImagingFlow Gateway (HTTPS + DICOM TLS/mTLS)

### 3.1 Generar el hash de contraseña del administrador

`Auth__BootstrapAdminUser` / `Auth__BootstrapAdminPasswordHash` crean el administrador solo cuando la base de datos no contiene usuarios inicialmente. Formato del hash: `PBKDF2$SHA256$210000$<saltBase64>$<hashBase64>`.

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

### 3.2 Escribir el archivo de entorno de demostración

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

**Notas de configuración clave:**

| Ajuste | Valor en el ejemplo | Efecto |
|---|---|---|
| `Api__ListenUrl` | `https://127.0.0.1:15443` | Activa HTTPS en la API de administración |
| `Security__Https__CertificatePath` / `CertificatePassword` | `gateway-admin.pfx` / contraseña demo | Certificado y contenedor de clave del servidor HTTPS |
| `Security__Https__RequireHttps` | `false` | El laboratorio solo escucha HTTPS; no hay puerto HTTP paralelo. En producción, si se expone HTTP, poner `true` y configurar puerto de redirección/HSTS |
| `Dicom__AeTitle` / `Dicom__ListenIpAddress` / `Dicom__ListenPort` | `IMAGINGFLOW` / `127.0.0.1` / `11112` | AE de recepción y dirección de escucha de la pasarela |
| `Security__Tls__Enabled` | `true` | Activa DICOM TLS |
| `Security__Tls__CertificatePath` / `CertificatePassword` | `gateway-dicom.pfx` / contraseña demo | Certificado servidor DICOM TLS; el TLS saliente al PACS también usa esta configuración de confianza TLS |
| `Security__Tls__TrustedCaPath` | `ca.crt` | Anclas de confianza para validar certificados de cliente entrantes y servidores destino salientes |
| `Security__Tls__RequireClientCertificate` | `true` | mTLS entrante: exige y valida certificado de cliente; los clientes anónimos se rechazan |
| `Security__Tls__Protocols__0/1` | `Tls12` / `Tls13` | Solo permite TLS 1.2/1.3 |
| `Security__Tls__CheckCertificateRevocation` | `false` | La CA autofirmada de demostración no tiene CRL/OCSP; en producción poner `true` según la PKI |
| `Security__Tls__CertificateRotationCheckIntervalSeconds` | `30` | Comprobación periódica de rotación en caliente; acortado para la demo, en producción puede dejarse el valor por defecto |
| `Storage__CleanupEnabled` | `false` | La limpieza automática está desactivada por defecto; el ejemplo no activa archivado/limpieza |

### 3.3 Ejecutar las migraciones de base de datos

```bash
(
  set -a
  source "$DEMO/etc/imagingflow.env"
  set +a
  "$DEMO/opt/current/api/ImagingFlow.Gateway.ApiHost" --migrate
)
echo "migrate_exit=$?"
```

Se espera `migrate_exit=0`. V1.0.0 tiene una cadena de 9 migraciones que termina en `20261225053759_M6ResearchSchema`.

### 3.4 Arrancar API Host, Worker Host y el SCP DCMTK destino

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

Respuesta de salud esperada:

```json
{"status":"ready","service":"ImagingFlow Gateway API","checks":{"database":"healthy","spool":"healthy","dicom_listener":"healthy"}}
```

Arrancar también el `storescp` DCMTK destino (servidor TLS que simula el PACS):

```bash
head -c 512 /dev/urandom > "$DEMO/dcmtk-seed.bin"
nohup storescp +tls "$PKI/pacs-destination.key" "$PKI/pacs-destination.crt" \
  +cf "$PKI/ca.crt" +rs "$DEMO/dcmtk-seed.bin" -vc -v \
  -aet PACS_SCP -od "$DEMO/sink" -p 11113 \
  > "$DEMO/logs/storescp.log" 2>&1 &
echo $! > "$DEMO/logs/storescp.log.pid"
sleep 1
```

Notas de parámetros:

- `+tls <key> <cert>`: `storescp` actúa como servidor TLS con este certificado y clave privada;
- `+cf ca.crt`: confía en la CA privada para validar cualquier certificado de cliente que se presente;
- `-vc`: valida el certificado del par si se presenta, pero no exige certificado de cliente. **Esto encaja con el comportamiento de DICOM TLS saliente de la pasarela V1.0.0, que no presenta certificado de cliente**;
- `+rs seed.bin`: archivo de semilla aleatoria TLS de DCMTK;
- `-od sink`: directorio donde se escriben los objetos C-STORE recibidos.

---

## 4. Comprobaciones de conectividad TLS (DCMTK `echoscu`)

### 4.1 mTLS de cliente al listener DICOM de la pasarela

```bash
echoscu +tls "$PKI/ct-scanner-01.key" "$PKI/ct-scanner-01.crt" \
  +cf "$PKI/ca.crt" +rs "$DEMO/dcmtk-seed.bin" \
  -aet CT_SCANNER_01 -aec IMAGINGFLOW 127.0.0.1 11112
echo "gateway_mtls_echo_exit=$?"
```

Se espera `gateway_mtls_echo_exit=0`. El cliente presenta el certificado/clave `ct-scanner-01` y valida el certificado del servidor de la pasarela mediante `ca.crt`; la pasarela también valida la cadena del certificado de cliente.

### 4.2 TLS anónimo (autenticación de servidor) al `storescp` destino

```bash
echoscu +tla +cf "$PKI/ca.crt" +rs "$DEMO/dcmtk-seed.bin" \
  -aet DEMO_VERIFY -aec PACS_SCP 127.0.0.1 11113
echo "destination_tls_echo_exit=$?"
```

Se espera `destination_tls_echo_exit=0`. `+tla` usa TLS sin certificado de cliente, mientras `+cf` sigue validando el certificado del servidor destino; `storescp -vc` acepta esta conexión.

> **¿Por qué no usar C-ECHO de la API de administración para validar nodos TLS?** En V1.0.0, `POST /api/v1/nodes/{id}/echo` (y el botón equivalente en la consola) sondea actualmente con DICOM en claro; contra un destino con `useTls=true` devuelve `502 ECHO_ERROR` y el `storescp` destino registra `wrong version number`. Para destinos TLS use DCMTK `echoscu` como aquí y compruebe el estado de la tarea real de entrega. Véase la sección 8 para los límites del producto.

---

## 5. Crear token, nodo y ruta mediante la API HTTPS de administración

### 5.1 Iniciar sesión y crear un token de API

```bash
CURL=(curl --noproxy '*' --cacert "$PKI/ca.crt" -sS)
COOKIE="$DEMO/cookies.txt"
rm -f "$DEMO/cookies.txt"

"${CURL[@]}" -c "$COOKIE" -o /dev/null -w 'login_http=%{http_code}\n' \
  -X POST "$API_URL/login" \
  --data-urlencode username=admin \
  --data-urlencode "password=$ADMIN_PASSWORD"
```

Se espera `login_http=302` (redirección a `/` tras iniciar sesión).

```bash
TOKEN_JSON=$("${CURL[@]}" -b "$COOKIE" -H 'Content-Type: application/json' \
  -X POST "$API_URL/api/v1/auth/tokens" \
  -d '{"name":"dcmtk-demo","role":"admin"}')
TOKEN=$(echo "$TOKEN_JSON" | jq -r .token)
echo "token_prefix=$(echo "$TOKEN_JSON" | jq -r .prefix) token_len=${#TOKEN}"
AUTH=(-H "X-Api-Key: $TOKEN")
```

Se espera `token_prefix=XXXXXXXX token_len=77` (prefijo y token cambian en cada ejecución; el token completo solo aparece una vez en la respuesta de creación: no lo imprima ni lo registre).

### 5.2 Crear el nodo destino TLS

```bash
NODE_JSON=$("${CURL[@]}" "${AUTH[@]}" -H 'Content-Type: application/json' \
  -X POST "$API_URL/api/v1/nodes" \
  -d '{"name":"PACS Demo TLS","aeTitle":"PACS_SCP","host":"127.0.0.1","port":11113,"role":"Remote","enabled":true,"useTls":true}')
echo "$NODE_JSON" | jq .
NODE_ID=$(echo "$NODE_JSON" | jq -r .id)
```

Respuesta esperada (los ID varían):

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

### 5.3 Crear la regla de enrutamiento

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

Respuesta esperada:

```json
{
  "id": "ae669a49-32c3-4e06-a41d-9a785c8e7f60",
  "priority": 10,
  "conditions": "{\"modality\":\"CT\",\"sourceAeTitle\":\"CT_SCANNER_01\"}",
  "destinationIds": ["68cffd13-3a6e-4e83-a775-1eed888aeff3"],
  "enabled": true
}
```

Significado: solo los objetos con modalidad `CT` y Calling AE Title de origen `CT_SCANNER_01` se entregan al nodo TLS recién creado; otros objetos no cumplen la regla.

---

## 6. Generar un DICOM sintético y enviarlo por mTLS

### 6.1 Crear una TC mínima con `dump2dcm`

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

Se espera un archivo DICOM Explicit VR Little Endian de unos 686 bytes. Los UID fijos son solo para la demostración; para repetir el ejercicio use una base de datos nueva/directorio sink vacío, o modifique los UID de Study/Series/SOP para evitar conflictos con objetos existentes.

### 6.2 Enviar con `storescu` por mTLS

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

Salida clave esperada (`storescu_exit=0`):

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

En este punto la pasarela ha completado: handshake TLS → recepción C-STORE → escritura atómica en Spool e índice → coincidencia de ruta → creación de la tarea de entrega; el worker entrega después a `PACS_SCP` por TLS saliente.

---

## 7. Verificar el recorrido completo: objeto, tarea, archivo y auditoría

### 7.1 Consultar el estado del objeto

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

Se espera:

```json
{"id":"<object-guid>","modality":"CT","sourceAeTitle":"CT_SCANNER_01","routingStatus":"Routed","localStorageStatus":"Persisted","jobCount":1,"routeRuleId":"<route-guid>"}
```

### 7.2 Consultar la tarea de entrega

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

Se espera `Delivered` con `attempts=1`; el detalle de la tarea es similar a:

```json
{"status":"Delivered","attempts":1,"destination":{"name":"PACS Demo TLS","aeTitle":"PACS_SCP","port":11113},"attemptHistory":[{"result":"Success","errorCode":null}]}
```

### 7.3 Comprobar el archivo recibido por el PACS simulado

```bash
find "$DEMO/sink" -maxdepth 1 -type f -print
SINK_FILE=$(find "$DEMO/sink" -maxdepth 1 -type f | head -1)
dcmdump +P 0008,0018 +P 0008,0060 +P 0020,000D "$SINK_FILE"
```

Se espera un archivo en el directorio sink (nombre generado por `storescp` a partir de modalidad y SOP UID):

```text
.../ifgw-dcmtk-demo/sink/CT.1.2.826.0.1.3680043.10.9999.20261227003
(0008,0018) UI [1.2.826.0.1.3680043.10.9999.20261227003] #  49, 1 SOPInstanceUID
(0008,0060) CS [CT]                                     #   2, 1 Modality
(0020,000d) UI [1.2.826.0.1.3680043.10.9999.20261227001] #  49, 1 StudyInstanceUID
```

Nota: el log de `storescp` debe mostrar `Received Store Request (MsgID 1, CT)`, `storing DICOM file: .../sink/CT...` y `Association Release`; el tamaño es de unos 700 bytes (706 bytes observados).

### 7.4 Consultar registros de auditoría

```bash
"${CURL[@]}" "${AUTH[@]}" "$API_URL/api/v1/audit-events?page=1&pageSize=50" \
  | jq -r '.items[] | select(.action=="C_STORE_RECEIVED" or .action=="C_STORE_DELIVERED" or .action=="TRANSFER_JOB_CLAIMED") | [.timestamp,.action,.outcome,.actor] | @tsv'
```

Se espera incluir (la API devuelve por defecto lo más reciente primero):

```text
2026-12-27T05:15:10.451538+00:00	C_STORE_DELIVERED	Success	WORKER
2026-12-27T05:15:10.181545+00:00	TRANSFER_JOB_CLAIMED	Success	<worker-host>:<pid>:<lease>:w0
2026-12-27T05:15:09.427190+00:00	C_STORE_RECEIVED	Success	CT_SCANNER_01
```

| Acción de auditoría | Significado | Resultado en este ejemplo |
|---|---|---|
| `C_STORE_RECEIVED` | La pasarela recibió y persistió un objeto C-STORE | `Success`, actor = AE remitente `CT_SCANNER_01` |
| `TRANSFER_JOB_CLAIMED` | El worker obtuvo un arrendamiento de tarea de entrega | `Success`, actor = identificador de instancia/arrendamiento del worker |
| `C_STORE_DELIVERED` | La pasarela completó la entrega C-STORE al nodo destino | `Success`, actor `WORKER` |

### 7.5 Resumen de validación observado en el laboratorio

| Comprobación | Resultado observado |
|---|---|
| Validación HTTPS de la API (`curl --cacert ca.crt`) | Correcta; `/health/ready` devolvió `200` + `status=ready` |
| `echoscu` mTLS entrante a la pasarela | `exit=0` |
| `echoscu` TLS al destino | `exit=0` |
| Envío DCMTK `storescu` por mTLS | `exit=0`, `Received Store Response (Success)` |
| Estado del objeto | `modality=CT`, `sourceAeTitle=CT_SCANNER_01`, `routingStatus=Routed`, `localStorageStatus=Persisted`, `jobCount=1` |
| Tarea de entrega | `status=Delivered`, `attempts=1`, sin código de error |
| PACS simulado | Archivo DICOM creado en `sink/`; `dcmdump` muestra SOP/Study UID y modalidad `CT` coherentes |
| Auditoría | Presentes `C_STORE_RECEIVED`, `TRANSFER_JOB_CLAIMED`, `C_STORE_DELIVERED` |
| Cliente TLS anónimo (sin certificado de cliente) | Asociación rechazada `exit=1`, alerta/auditoría `TLS_CERTIFICATE_REJECTED` |

---

## 8. Prueba negativa: mTLS rechaza a un cliente anónimo

La conexión al listener mTLS de la pasarela sin certificado de cliente debe rechazarse:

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

Se espera:

```text
anonymous_client_cert_exit=1
F: Association Request Failed: 0006:0317 Peer aborted Association (or never connected)
```

Después consulte la auditoría relacionada con TLS:

```bash
"${CURL[@]}" "${AUTH[@]}" "$API_URL/api/v1/audit-events?page=1&pageSize=50" \
  | jq -r '.items[] | select(.action|test("^TLS_")) | [.timestamp,.action,.outcome,.actor] | @tsv'
```

Debe verse algo similar a:

```text
...	TLS_HANDSHAKE_FAILED	Failure	system
...	TLS_CERTIFICATE_REJECTED	Denied	system
```

Esto demuestra que `Security__Tls__RequireClientCertificate=true` y `TrustedCaPath` están realmente aplicados, no solo cifrado de puerto.

---

## 9. Limpieza del entorno de laboratorio

```bash
for f in "$DEMO"/logs/*.pid; do
  [ -f "$f" ] && kill "$(cat "$f")" 2>/dev/null || true
done
docker rm -f ifgw-demo-postgres >/dev/null 2>&1 || true
```

> Si ya no necesita `$DEMO`, puede eliminar ese directorio temporal tras confirmarlo. **No** aplique comandos de limpieza de demostración a directorios de datos de producción. El archivo/destrucción de claves privadas de certificados y de la CA en producción debe seguir la política del hospital sobre claves y medios.

---

## 10. Límites de V1.0.0 y notas de producción

### 10.1 Límites del producto verificados en este ejemplo

1. **C-ECHO de nodos en la API de administración y TLS:** En V1.0.0, `POST /api/v1/nodes/{id}/echo` (y el botón equivalente de la consola) sondea actualmente con DICOM en claro; contra un destino `useTls=true` devuelve `502 ECHO_ERROR` (`Connection was lost before an association could be established`) y el `storescp` destino registra `wrong version number`. Valide destinos TLS con DCMTK `echoscu +tla/+tls`; no lo interprete como error de certificado/TLS. La entrega real usa TLS según `useTls` del nodo.
2. **El DICOM TLS saliente no presenta certificado de cliente:** Como SCU hacia el PACS destino, la pasarela valida el certificado del servidor destino pero no envía certificado de cliente; por eso el destino de este ejemplo usa `storescp ... -vc`. Si el PACS destino exige mTLS con autenticación de cliente, esta versión no lo puede satisfacer directamente: confirme la solución con el equipo de entrega con antelación.
3. **La demostración usa `CheckCertificateRevocation=false`:** La CA privada del laboratorio no tiene CRL/OCSP. En producción con infraestructura de revocación, actívela y asegure la conectividad de red.
4. **La demostración usa claves privadas PEM y contraseñas en el archivo de entorno:** Solo para laboratorio aislado. En producción use una cuenta de servicio dedicada (`0600`), almacenamiento de secretos controlado, mínimo privilegio e inyección de secretos; nunca escriba `ca.key`, contraseñas PFX ni tokens de API en el historial, documentos o tickets.

### 10.2 Qué sustituir al pasar a producción

| Área | Enfoque de demostración | Recomendación de producción |
|---|---|---|
| PKI | Una CA raíz autofirmada y SAN fija `127.0.0.1` | CA controlada por el hospital/CA intermedia; SAN con DNS/IP reales; renovación 30 días antes del vencimiento |
| Acceso administrativo | Solo HTTPS en loopback `15443`, `RequireHttps=false` | Accesible solo desde LAN/VPN; activar `RequireHttps=true`, puerto de redirección y HSTS según corresponda; restringir redes de origen |
| DICOM entrante | mTLS + `RequireClientCertificate=true` | Mantener TLS; desplegar mTLS según capacidad del equipo; mantener CA/ huellas de cliente permitidas y lista blanca de AE |
| Destino saliente | DCMTK `storescp -vc`, `useTls=true` | El PACS destino autentica solo el certificado de servidor; documentar explícitamente el límite V1.0.0 de ausencia de certificado de cliente saliente |
| Almacenamiento/copias | Directorios temporales locales, limpieza desactivada | Planificar capacidad, umbrales, copias y simulacros periódicos de restauración según el [Manual de Instalación y Despliegue](Manual-de-Instalación-y-Despliegue.md) |
| Token | Rol `admin`, variable temporal en memoria | Tokens de mínimo privilegio con caducidad y revocación inmediata tras el uso; proteger aparte el inicio de sesión de administrador |
| Auditoría/logs | `logs/` local, solo demo | Recopilación centralizada, acceso restringido y retención según política; nunca incluir tokens/contraseñas/claves privadas en capturas o tickets |

### 10.3 Resolución de problemas en este ejemplo

| Síntoma | Qué revisar |
|---|---|
| `curl: (60) SSL certificate problem` | ¿Se pasó `--cacert "$PKI/ca.crt"`? ¿La SAN incluye `127.0.0.1`? ¿La hora del equipo es correcta? |
| `echoscu`/`storescu` informa `Peer aborted Association` | El cliente no lleva `+tls key cert`, o el certificado no lo emitió la CA de `TrustedCaPath`, o está caducado |
| El `storescp` destino registra `wrong version number` | Un cliente en claro se conectó a un puerto TLS, o se usó C-ECHO de la API de administración para probar un nodo TLS; use `echoscu +tla +cf ...` |
| `storescu` tiene éxito pero no se encuentra el objeto | Compruebe que el AE origen es `CT_SCANNER_01` y la modalidad `CT`; revise `/health/ready` y los logs del worker |
| La tarea queda en `RetryWait` / `Failed` / `DeadLetter` | Revise `lastErrorCode` / `lastErrorMessage` de `GET /api/v1/jobs/{id}`; compruebe que `storescp` destino escucha, que la SAN del certificado destino coincide con la dirección/CA y que el nodo tiene `useTls=true` |
| El servicio no arranca con error de certificado/configuración | Revise `$DEMO/logs/api.log` y `$DEMO/logs/worker.log`; compruebe contraseña y ruta del PFX, permisos de `ca.crt` y formato del archivo env |
| Un `;` o `$` en valores de entorno provoca errores de arranque | En la demo el archivo env entrecomilla la cadena de conexión y el hash; cárguelo con `set -a; source ...; set +a` |

---

## 11. Documentos relacionados

- [Manual de Funciones](Manual-de-Funciones.md)
- [Manual de Instalación y Despliegue](Manual-de-Instalación-y-Despliegue.md)
- [Manual de Usuario](Manual-de-Usuario.md)
- 中文: [DCMTK + TLS 完整收发转发示例](../zh-CN/使用示例-DCMTK-TLS完整流程.md)
- English: [DCMTK TLS End-to-End Example](../en/DCMTK-TLS-End-to-End-Example.md)
