# ImagingFlow Gateway V1.0 — Manual de Instalación y Despliegue

| Elemento | Detalle |
|---|---|
| Versión del software | ImagingFlow Gateway `1.0.0` (etiqueta Git `v1.0.0`) |
| Opciones de despliegue | Paquete nativo autocontenido Linux x64 + systemd (recomendado); Docker Compose (alternativa) |
| Lectores previstos | Ingenieros de implantación, administradores de sistemas, soporte de base de datos/red/seguridad |
| Documentos complementarios | *Manual de Funciones*, *Manual de Usuario* (misma carpeta de idioma) |

> **Aviso de seguridad:** sustituya todos los `<marcadores>` por valores del sitio. Nunca incluya contraseñas, cadenas de conexión, claves API, claves privadas TLS, archivos de licencia ni datos reales de pacientes en documentos, chats o tickets. Valide todo el flujo con datos sintéticos antes de conectar tráfico clínico real según el proceso de gobierno de datos.

---

## 1. Elección de la Modalidad de Despliegue

![Flujo de instalación en seis etapas](../assets/install-flow.svg)

*Figura 1: Preparación, verificación del paquete, instalación, configuración, migración, arranque y comprobaciones de salud, y después primer inicio de sesión y validación extremo a extremo.*

| Opción | Escenario adecuado | Ventajas | Precauciones |
|---|---|---|---|
| **Paquete nativo Linux autocontenido + systemd (recomendado)** | Servidores de producción/hospitalarios con gestión de servicio a largo plazo | **No requiere instalar el runtime .NET en el destino**; usuario dedicado `imagingflow`; protección systemd, registros, arranque automático; se conservan versiones anteriores para rollback | Requiere root/sudo para instalar; el host necesita PostgreSQL 16+ y `pg_dump`/`pg_restore` compatibles |
| **Docker Compose** | Pruebas, demostraciones, plataformas de contenedores existentes | Un comando inicia PostgreSQL, migración, API y Worker; entorno homogéneo | Gestión de imágenes, volúmenes y copias; restrinja el acceso al puerto de administración y nunca exponga la base de datos a redes no confiables |

### 1.1 Arquitectura y Flujo de Datos

![Arquitectura general](../assets/architecture-overview.svg)

*Figura 2: Los navegadores de administración usan la API de gestión; las modalidades envían imágenes por el puerto DICOM; los metadatos se guardan en PostgreSQL; un archivo montado opcional conserva copias verificadas.*

### 1.2 Puertos y Requisitos de Red por Defecto

| Puerto / protocolo | Por defecto | Uso | Recomendación |
|---|---|---|---|
| Consola / API de administración | `5080/TCP` (escucha `127.0.0.1` por defecto) | Inicio de sesión web, API REST, salud | Permitir solo LAN de administración/VPN/servidores de salto; no exponer a Internet. Con HTTPS, planificar puerto de escucha y de redirección |
| DICOM | `11112/TCP` | C-ECHO y C-STORE de equipos/emisores | Permitir solo segmentos de modalidades y PACS de destino; con DICOM TLS, alinear puerto y certificados del par |
| PostgreSQL | `5432/TCP` | Acceso de la pasarela a la base de datos | La base debe permanecer en redes internas/locales; **nunca** exponerla a redes no confiables; en Compose eliminar o restringir el mapeo `5432` |

> El paquete nativo usa por defecto `Api__ListenUrl=http://127.0.0.1:5080/`. **Debe cambiarlo explícitamente** (por ejemplo `http://<IP-LAN-del-servidor>:5080` o `http://0.0.0.0:5080`) y aplicar firewall/VPN antes de que los usuarios puedan conectarse. Si un proxy inverso termina HTTPS, siga las indicaciones de enlace y restricción de origen.

---

## 2. Preparación Previa a la Instalación

### 2.1 Lista de Host y Dependencias

| Comprobación | Requisito / recomendación | Cómo verificar |
|---|---|---|
| Sistema operativo | Distribución Linux x64 compatible con systemd; host nativo Windows no verificado — preferir WSL2/Docker | `uname -m`, `systemctl --version` |
| CPU / memoria | Prueba: ≥2 vCPU / 4 GB. Producción: dimensionar por número de modalidades, concurrencia y exportaciones; habitualmente partir de 4 vCPU / 8 GB | Supervisar carga real y ajustar |
| Sincronización horaria | Activar NTP/chrony; la hora exacta afecta certificados, tokens y auditoría | `timedatectl` |
| PostgreSQL | 16 o superior, base dedicada y cuenta de mínimo privilegio, UTF-8, almacenamiento y copias separados | `psql --version`, `SELECT version();` |
| Herramientas de cliente | Instalación nativa requiere `pg_dump` y `pg_restore` compatibles con la versión mayor del servidor | `pg_dump --version`, `pg_restore --version` |
| Disco | Volumen separado para Spool y otro para copias; RAID10 (rendimiento + redundancia) o RAID6 + disco de repuesto recomendado; XFS/ext4 con `noatime`; reservar 5–10 % para SO/metadatos y una reserva de emergencia adecuada | `lsblk`, `df -h`, opciones de montaje |
| Privilegios | root/sudo para instalar; el usuario de ejecución `imagingflow` no puede iniciar sesión interactiva (lo crea el instalador) | `id imagingflow` |
| Red | Conectividad con emisores, PACS de destino y base de datos; firewall del host abre solo puertos necesarios | `nc -vz <host> <puerto>` o herramienta estándar |
| Certificados (si TLS) | Certificado de servidor emitido por CA y clave privada, cadena de CA, SAN con el DNS/IP real | `openssl x509 -in cert.pem -noout -text` |
| Archivo (opcional) | Recurso SMB/NFS montado con capacidad y permisos suficientes | Comprobar montaje y escritura |

> **La planificación de capacidad es obligatoria** antes de producción. Véase la sección 4 y el diagrama de almacenamiento.

### 2.2 Preparación de la Base de Datos (Ejemplo)

```sql
CREATE ROLE imagingflow LOGIN PASSWORD '<contraseña-aleatoria-fuerte>';
CREATE DATABASE imagingflow_gateway OWNER imagingflow ENCODING 'UTF8';
\c imagingflow_gateway
-- Si alguna migración necesita extensiones, que el DBA evalúe y conceda solo lo imprescindible.
```

Cadena de conexión de ejemplo (nunca en Git ni documentación):

```text
Host=<db-host>;Port=5432;Database=imagingflow_gateway;Username=imagingflow;Password=<contraseña-aleatoria-fuerte>
```

### 2.3 Verificación del Paquete de Release

Entregables habituales:

- `imagingflow-gateway-1.0.0-linux-x64.tar.gz` y `.sha256`
- `sbom-1.0.0.json` (inventario de dependencias CycloneDX para revisión de cadena de suministro)
- Imágenes Docker (si se entregan)

En el host de destino:

```bash
sha256sum -c imagingflow-gateway-1.0.0-linux-x64.tar.gz.sha256
mkdir -p /tmp/ifgw-release
tar -xzf imagingflow-gateway-1.0.0-linux-x64.tar.gz -C /tmp/ifgw-release
```

> Si la suma no coincide con el registro de entrega, **deténgase** y contacte al proveedor; no modifique el paquete. El `manifest.json` incluido permite verificar tamaño y SHA-256 por archivo.

---

## 3. Instalación Nativa Autocontenida (Recomendada)

### 3.1 Pasos de Instalación

```bash
# 1) Verificar y extraer el paquete (sección 2.3) y entrar en el directorio extraído
cd /tmp/ifgw-release

# 2) Primera instalación: crea usuario/directorios e instala unidades systemd.
#    --skip-start permite terminar configuración y migración antes de arrancar.
sudo bash install.sh --skip-start

# 3) Editar la plantilla de configuración (debe tener permisos 0600)
sudo vi /etc/imagingflow/imagingflow.env
```

Ubicaciones predeterminadas (se pueden cambiar con `--prefix`, `--config-dir`, `--data-dir`, `--backup-dir`, `--user`):

| Directorio / archivo | Valor por defecto | Notas |
|---|---|---|
| Directorio de versión | `/opt/imagingflow/releases/1.0.0/` | API/Worker autocontenidos y scripts de operación; se conservan versiones anteriores para rollback |
| Enlace actual | `/opt/imagingflow/current` | Apunta a la versión activa |
| Archivo de entorno | `/etc/imagingflow/imagingflow.env` | Modo `0600`; incluye conexión a base de datos y ajustes secretos |
| Raíz de datos | `/var/lib/imagingflow` | Spool (`spool/`), área de exportación y datos similares; dimensionar el disco dedicado |
| Directorio de copias | `/var/backups/imagingflow` | Copias y manifiestos; separado del volumen de datos y replicado fuera del host |
| Servicios systemd | `imagingflow-api.service`, `imagingflow-worker.service` | Ejecutan como `imagingflow` con protecciones de systemd |

### 3.2 Ejemplo de Configuración (`/etc/imagingflow/imagingflow.env`)

> Sustituya los marcadores; nunca copie secretos reales a la documentación. Después de editar: `sudo chown root:root /etc/imagingflow/imagingflow.env && sudo chmod 600 /etc/imagingflow/imagingflow.env`. En producción inyecte secretos desde un gestor de secretos/configuración.

```bash
# Básicos
Gateway__DataRootPath=/var/lib/imagingflow
Database__ConnectionString=Host=<db-host>;Port=5432;Database=imagingflow_gateway;Username=imagingflow;Password=<contraseña-aleatoria-fuerte>

# Gestión/API: solo loopback por defecto; configurar enlace LAN y firewall para el sitio
Api__ListenUrl=http://<IP-LAN-del-servidor>:5080

# Administrador inicial (solo actúa si la base no tiene usuarios; retirar tras iniciar sesión/crear cuentas)
Auth__BootstrapAdminUser=admin
Auth__BootstrapAdminPasswordHash=<hash PBKDF2, ver sección 3.3>

# Usado por los scripts de operación contra la API; alto privilegio, guardar con cuidado.
# También puede usarse un token de API de administrador emitido en Ajustes.
IMAGINGFLOW_ADMIN_API_KEY=<token-de-admin-aleatorio-de-alta-entropía>

# Umbrales de protección de capacidad (porcentaje libre; Warning debe ser > Critical)
Storage__WarningFreePercent=20
Storage__CriticalFreePercent=10
Storage__EmergencyReserveBytes=1073741824

# Herramientas de copia (coincidir con la versión mayor de PostgreSQL)
Backup__BackupRootPath=/var/backups/imagingflow
Backup__PgDumpExecutablePath=/usr/bin/pg_dump
Backup__PgRestoreExecutablePath=/usr/bin/pg_restore
```

Ajustes opcionales:

- **Archivo** — configurar directorio montado, ventana de sincronización, antigüedad mínima de objetos, límites de lote y política de limpieza. La limpieza está desactivada por defecto; primero habilite y valide el archivo y evalúe la limpieza por separado.
- **Exportación científica** — `Research__MappingKeyPath` apunta a un archivo de clave de mapeo de 32 bytes legible solo por el usuario del servicio. **Esta clave no se incluye en las copias normales**; respáldela y rótela por separado o los mapeos de exportación existentes no podrán descifrarse.
- **Licencia** — `Licensing__LicenseFilePath=/etc/imagingflow-gateway/license.json`, archivo de solo lectura; `Licensing__GracePeriodDays` por defecto 30. Solo afecta funciones comerciales y nunca bloquea la seguridad central ni la recepción/entrega.
- **Compatibilidad DICOM** — los ingenieros de implantación deben evaluar los interruptores de compatibilidad con equipos reales, validar en pruebas y desplegar gradualmente.

### 3.3 Hash de la Contraseña del Administrador Inicial

No se almacenan contraseñas en texto plano. Configure el administrador inicial con un hash PBKDF2-SHA256 (`PBKDF2$SHA256$210000$<saltBase64>$<hashBase64>`). Ejecute esto en el equipo del implantador; la entrada no se muestra ni queda en el historial:

```bash
python3 - <<'PY'
import base64, getpass, hashlib, os
password = getpass.getpass("Initial admin password: ").encode("utf-8")
salt = os.urandom(16)
digest = hashlib.pbkdf2_hmac("sha256", password, salt, 210000, dklen=32)
print(f"PBKDF2$SHA256$210000${base64.b64encode(salt).decode()}${base64.b64encode(digest).decode()}")
PY
```

Copie la salida en `Auth__BootstrapAdminPasswordHash`. Tras el primer inicio de sesión, revise/cree cuentas en Ajustes, elimine o reemplace los valores de bootstrap y reinicie el servicio. **Reglas de contraseña:** mínimo 8 caracteres; se recomienda una contraseña aleatoria de 12+ caracteres.

### 3.4 Migración de Base de Datos y Arranque

```bash
# Ejecutar migraciones con la misma cadena de conexión que usará el servicio (en ventana anunciada)
sudo -u imagingflow env GATEWAY_DB_CONNECTION='Host=<db-host>;Port=5432;Database=imagingflow_gateway;Username=imagingflow;Password=<contraseña-aleatoria-fuerte>' \
  /opt/imagingflow/current/api/ImagingFlow.Gateway.ApiHost --migrate

# Habilitar y arrancar servicios
sudo systemctl enable --now imagingflow-api.service imagingflow-worker.service
sudo systemctl status imagingflow-api.service imagingflow-worker.service --no-pager
```

> `install.sh` sin `--skip-start` habilita y arranca los servicios, pero **la base debe estar migrada y el archivo de entorno debe ser válido**; de lo contrario el arranque falla. Para actualizaciones y rollback use `scripts/ops/upgrade.sh` y `rollback.sh` incluidos (sección 7).

### 3.5 Comprobaciones de Salud y Primera Validación

```bash
# Vivo: se espera 200
curl -sS -i http://<IP-LAN-del-servidor>:5080/health/live

# Listo: se espera status=ready y database/spool/dicom_listener healthy
curl -sS http://<IP-LAN-del-servidor>:5080/health/ready

# Si HTTPS está activo (sustituir puerto y ruta de CA)
curl --cacert /etc/imagingflow/certs/ca.crt \
  --resolve <fqdn-servidor>:<puerto-HTTPS>:127.0.0.1 \
  https://<fqdn-servidor>:<puerto-HTTPS>/health/live
```

Inicie sesión en `http://<IP-LAN-del-servidor>:5080/login` (o la dirección HTTPS) y después:

1. En **Nodos**, añada un PACS/SCP de destino (AE Title, IP, puerto, `role=Remote`; active TLS si corresponde).
2. Ejecute **C-ECHO** en el nodo; confirme `success=true` y código de estado 0.
3. En **Rutas**, cree y active una regla (por ejemplo AE Title de origen = `<AE-modalidad>` → nodo de destino).
4. Envíe un **objeto TC sintético** con `storescu` de DCMTK o un equipo de prueba; confirme recepción, objeto almacenado, trabajo `Delivered` y archivo recibido en el destino.
5. Compruebe que **Almacenamiento** muestre `Normal` con espacio suficiente y **Registros de auditoría** registre las acciones.

---

## 4. Configuración de Almacenamiento, Planificación de Capacidad y Gestión

![Semáforo de protección de almacenamiento](../assets/storage-protection.svg)

*Figura 3: Zonas de espacio libre Normal/Warning/Critical, histéresis de recuperación, valores de protección predeterminados y ejemplo de dimensionamiento.*

### 4.1 Cuatro Espacios en Lenguaje Sencillo

| Espacio | Analogía | Función | Si se pierde |
|---|---|---|---|
| Spool (`spool/` bajo la raíz de datos) | Bandeja de entrada | Archivos DICOM recibidos pendientes de entrega o archivo | Se pierden imágenes no entregadas o no archivadas |
| PostgreSQL | Catálogo e índice de tareas | Ubicación de objetos, trabajos, políticas, auditoría | El sistema no puede consultar ni entregar con fiabilidad |
| Directorio de copias (replicado fuera) | Caja fuerte de copias | Volcado de base, instantánea redactada y manifiesto de hashes | Difícil recuperarse de una actualización fallida o error |
| Archivo remoto montado (opcional) | Almacén externo | Copias de archivo verificadas | No detiene la recepción actual, pero afecta limpieza y restauración histórica |

### 4.2 Cálculo de Capacidad (Apto para Calculadora)

1. **Volumen diario** ≈ estudios/día × tamaño medio × 1,1 (margen de tránsito/reintentos).
2. **Capacidad planificada** ≈ volumen diario × días de retención (90 por defecto) × 1,3 (crecimiento) + reserva de emergencia (1–5 GiB recomendados).
3. **Ejemplo** — 150 estudios/día × 10 MiB × 1,1 = **1,61 GiB/día**; 1,61 × 90 × 1,3 + 1 GiB ≈ **189,53 GiB**.

Considere también la capacidad útil tras RAID, la sobrecarga del sistema de archivos (reservar 5–10 %), el espacio temporal de exportación/archivo y el crecimiento futuro. Mantenga Spool, base y copias en volúmenes separados.

### 4.3 Umbrales, Reservas y Comportamiento de Protección

| Ajuste / concepto | Por defecto | Significado y recomendación |
|---|---|---|
| Umbral de aviso `Storage__WarningFreePercent` | `20` % | Por debajo entra en `Warning`: se sigue recibiendo, pero hay que archivar/ampliar de inmediato |
| Umbral crítico `Storage__CriticalFreePercent` | `10` % | Por debajo entra en `Critical`: se detiene la recepción y el emisor recibe fallo explícito; requiere acción del administrador |
| Reserva de emergencia `Storage__EmergencyReserveBytes` | `268435456` (256 MiB) | Colchón para sistema/metadatos; en producción se recomiendan 1–5 GiB según volumen y velocidad de escritura |
| Reserva inicial / incremento | 16 MiB / 16 MiB | Reserva previa para C-STORE que evita que escrituras concurrentes llenen el disco; normalmente mantener valores por defecto |
| Bloque de guardia de recepción | 4 MiB | Comprobación por bloques durante la escritura para evitar agotar el disco a mitad de un objeto |
| Intervalo de sondeo | 10 s | Sondea el espacio libre; un fallo de sondeo entra en `Offline` y detiene la recepción |
| Días de retención | 90 días | La política de limpieza solo aplica a objetos elegibles; no es «borrar al vencer la antigüedad» |
| Limpieza automática | Desactivada por defecto | Activar solo tras demostrar archivo y restauración fiables; **nunca forzar limpieza sin copias Verified** |

**Máquina de estados:** `Normal` → (libre < 20 %) `Warning` → (libre < 10 %) `Critical` → (espacio liberado e histéresis cumplida: Critical+5 % y bytes libres ≥ libre mínimo + reserva de emergencia + búfer) `Recovery` → `Normal`. Un fallo de sondeo/volumen entra en `Offline` y deshabilita la recepción.

**Operación:**

- Tras cambiar umbrales/reservas, actualice y reinicie API y Worker. **Warning debe ser mayor que Critical**; una configuración inválida detiene el arranque con un error claro en el registro (por ejemplo `Invalid Storage configuration: Storage:WarningFreePercent must be greater than CriticalFreePercent.`).
- Use la página **Almacenamiento** para revisar estado, motivos de rechazo y política, y ejecutar **dry-run** para evaluar candidatos de limpieza (dry-run no borra nada).
- En Warning, contacte con IT para ampliar o archivar. En Critical, libere/amplíe capacidad primero; nunca borre a mano archivos de `spool/` ni filas de la base. Confirme la vuelta a `Normal`.
- Haga copia antes de cambios de configuración; pruebe cambios de limpieza en entorno de pruebas o dry-run y registre el cambio.

---

## 5. Configuración de Seguridad de Certificados y TLS

![Canales de certificados y TLS](../assets/tls-certificates.svg)

*Figura 4: Canales HTTPS de administración y DICOM TLS/mTLS, puntos de configuración, requisitos de certificados y precauciones de rotación.*

### 5.1 HTTPS de Administración (Navegador ↔ API)

1. Obtenga un certificado de servidor emitido por CA cuyo SAN cubra el nombre DNS o IP real; la clave privada debe coincidir.
2. Coloque el certificado en un directorio controlado (por ejemplo `/etc/imagingflow/certs/`): PEM con certificado y clave privada en un archivo, o PKCS#12/PFX protegido con contraseña. Propietario: cuenta del servicio; permisos `0600`/`0640`. **Nunca** en la raíz de datos, directorio de copias, instantáneas de configuración ni repositorio.
3. Configure `imagingflow.env`:

```bash
Api__ListenUrl=https://<fqdn-o-IP-del-servidor>:<puerto-HTTPS>
Security__Https__CertificatePath=/etc/imagingflow/certs/server.pem
# Para PFX/PKCS#12:
# Security__Https__CertificatePassword=<contraseña del certificado, solo inyectada por entorno/gestor>
Security__Https__RequireHttps=true
Security__Https__HttpRedirectPort=5080
Security__Https__HstsEnabled=true
```

4. Con `RequireHttps=true`, el mismo puerto no puede servir TLS y texto claro: Kestrel abre un puerto HTTP separado (5080 por defecto) que devuelve redirecciones `307`. Permita ese puerto en el firewall y asegúrese de que `HttpRedirectPort` no coincida con el puerto HTTPS. Si un proxy inverso termina TLS, haga la redirección allí para evitar bucles.
5. Reinicie `imagingflow-api.service`. El arranque valida estrictamente certificado, coincidencia de clave privada y handshake TLS local; un fallo termina con código distinto de cero y mensaje legible sin imprimir la contraseña. **No existe opción para «omitir la validación de certificados».**
6. Rotación: escriba un archivo temporal con permisos correctos, muévalo atómicamente con `mv`, reinicie el servicio API y verifique cadena, vigencia y acceso. Renueve con 30 días de antelación y complete el reemplazo al menos 7 días antes del vencimiento.

### 5.2 DICOM TLS / mTLS (Modalidad ↔ Pasarela ↔ PACS)

Configure `Security:Tls` en `imagingflow.env` (ejemplo):

```bash
Security__Tls__Enabled=true
Security__Tls__CertificatePath=/etc/imagingflow/certs/dicom-server.pfx
Security__Tls__CertificatePassword=<contraseña del certificado, solo inyectada por gestión de secretos>
Security__Tls__TrustedCaPath=/etc/imagingflow/certs/ca.crt
Security__Tls__RequireClientCertificate=true    # opcional: exigir y validar certificados del par (mTLS)
Security__Tls__Protocols__0=Tls12
Security__Tls__Protocols__1=Tls13
# Opcional: lista AllowedThumbprints, CertificateRotationCheckIntervalSeconds, etc. según documentación del release
```

- Active `UseTls=true` en cada nodo de destino según corresponda; el nombre/SAN del certificado de destino debe validar.
- Los permisos de certificado/CA deben ser legibles solo por la cuenta del servicio; los protocolos se limitan a TLS 1.2/1.3; no existe opción para saltar la validación.
- DICOM TLS comprueba periódicamente la rotación de certificados: una sustitución válida puede activarse automáticamente; si falla, conserva el certificado anterior, genera una alerta crítica y requiere atención manual. Use los nombres exactos de claves y formatos de la documentación del paquete entregado.
- Antes de producción, pruebe handshake/envío TLS con DCMTK o un equipo de prueba y confirme que no hay errores de certificado en ambos extremos. Ante cualquier aviso de certificado, deténgase; nunca omita la validación.

### 5.3 Lista de Operación de Certificados (Para Imprimir)

- [ ] Certificado emitido por CA, SAN correcto, vigente; permisos mínimos de la clave privada
- [ ] HTTPS de administración y DICOM TLS (si está activo) probados por separado
- [ ] Sincronización horaria NTP correcta (la validez depende de la hora)
- [ ] Calendario de renovación: renovar 30 días antes y reemplazar/validar 7 días antes
- [ ] Nunca enviar claves privadas/contraseñas por correo o chat ni incluirlas en copias
- [ ] Rotar certificados y contraseñas de inmediato ante baja de personal, cambio de equipo o sospecha de exposición, y auditar el cambio

---

## 6. Despliegue con Docker Compose (Alternativa)

```bash
cp .env.example .env
# Editar .env: contraseña fuerte de PostgreSQL, GATEWAY_API_PORT, rutas de volúmenes, copias, nombre del sitio, etc.
# Nunca confirmar contraseñas reales en Git; restringir permisos de .env.

docker compose up -d --build
docker compose ps
docker compose logs --tail=100 migrate api worker
```

- Compose incluye `postgres`, un servicio de un solo uso `migrate` (`--migrate`, salida esperada 0), `api` y `worker`; `api`/`worker` esperan a que la migración termine correctamente.
- Salud: `api` sondea `/health/live`; `worker` comprueba el proceso Worker. Tras el primer arranque verifique `http://<IP-del-servidor>:<GATEWAY_API_PORT>/health/ready`.
- Persistencia: use volúmenes nombrados o montajes para datos de PostgreSQL, Spool y copias; haga copia antes de actualizar.
- No root: las imágenes se ejecutan como usuario no root UID 1654. Ajuste permisos de escritura de los directorios montados; nunca permisos globales de escritura.
- Seguridad de red: los mapeos por defecto pueden exponer puertos de API y base en todas las interfaces del host. **Restrinja el acceso con firewall/grupos de seguridad** y elimine o limite el mapeo `5432`. Coloque la API de administración detrás de proxy inverso/VPN controlados cuando sea posible.
- Sitios sin conexión: prepare imágenes/paquetes en un entorno conectado y distribúyalos con `docker save`/`docker load` o registro interno. El destino debe poder descargar `postgres:16-alpine`; el proveedor puede suministrar imágenes espejo si Docker Hub está restringido.

---

## 7. Copia de Seguridad, Actualización y Rollback

![Flujo de copia y restauración](../assets/backup-restore.svg)

*Figura 5: La copia captura base de datos, configuración redactada y manifiesto de verificación. La restauración apunta por defecto a un entorno vacío; un destino no vacío requiere `--force` explícito. Revise siempre el informe de consistencia.*

### 7.1 Copia de Seguridad (OPS-001)

```bash
# Usar un token de API de administrador; no dejar secretos en historial/registros
IMAGINGFLOW_ADMIN_API_KEY=<token-API-admin> bash scripts/ops/backup.sh
```

- Directorio de copia: `<BackupRootPath>/<marca-UTC>-<id-corto>/` con `database.dump`, `config.json` (redactado) y `manifest.json` (versiones, tamaños, SHA-256, exclusiones).
- Excluidos por diseño: anillo de claves DataProtection y datos de mapeo de desidentificación. Respalde y proteja ese material **por separado** según su política de claves.
- Recomendación: copia al menos diaria y replicada fuera del host; siempre antes de actualizar o cambiar configuración; ensayar restauraciones periódicamente en un entorno aislado y registrar resultados.
- `backup.sh` requiere `pg_dump` y privilegios de lectura en la base; las credenciales se pasan por variables de entorno, no por argumentos de línea de comandos ni registros.

### 7.2 Actualización (OPS-002)

El script de actualización incluido lee `/etc/imagingflow/imagingflow.env` (requiere `Api__ListenUrl`, `Database__ConnectionString` y clave de administrador):

```bash
# 1) Instalar el directorio de la nueva versión y cambiar current, conservando la anterior para rollback
sudo bash /tmp/ifgw-1.0.0/install.sh --skip-start --no-systemd   # ilustrativo; seguir instrucciones del paquete
# 2) Copia, detener servicios, migrar, arrancar y esperar /health/ready
IMAGINGFLOW_ADMIN_API_KEY=<token-API-admin> sudo -E bash scripts/ops/upgrade.sh
```

Tras actualizar, verifique registros, `/health/ready=ready`, objetos existentes consultables, un objeto sintético entregado y Almacenamiento normal. Si falla, el script deja los servicios detenidos e indica rollback; nunca omita la copia ni fuerce el arranque de un esquema antiguo.

### 7.3 Rollback y Restauración

- **Principio:** las migraciones solo avanzan. Si el nuevo esquema no es compatible hacia atrás, el rollback consiste en volver a la versión anterior y restaurar la copia previa a la actualización. Nunca edite tablas manualmente para «degradar».
- **Protección de destino no vacío:** restaurar sobre una base no vacía sin `--force` explícito devuelve `409 RESTORE_TARGET_NOT_EMPTY` para proteger datos existentes. Solo personal autorizado debe forzar tras confirmación.
- **Revisión posterior:** cada elemento de `missingFiles`, `extraFiles` y `checksumMismatches` requiere revisión humana. Los archivos del Spool creados después de la copia aparecen en `extraFiles` y **no se borran en silencio**; decida conscientemente si conservarlos.
- Ejemplo de restauración:

```bash
bash scripts/ops/restore.sh <directorio-o-ruta-de-copia> --force
```

- Para rollback completo (versión + base + verificación), siga `scripts/ops/rollback.sh` y la guía de migración del paquete; después verifique inicio de sesión, objetos, consistencia del Spool y una entrega de prueba.

---

## 8. Activación de Licencia Offline (Funciones Comerciales)

1. Obtenga el archivo JSON de licencia firmado offline. **No reformatee el archivo**; la firma cubre los bytes JSON originales de `payload`.
2. Cópielo a una ruta controlada (por ejemplo `/etc/imagingflow-gateway/license.json`), con propietario adecuado y solo lectura (por ejemplo `chmod 440` o `0400`). No lo guarde en la raíz de datos, copias ni repositorio.
3. Configure `Licensing__LicenseFilePath=/etc/imagingflow-gateway/license.json` (opcional `Licensing__GracePeriodDays`, por defecto 30) y reinicie API y Worker.
4. Tras iniciar sesión, consulte el estado o llame a `GET /api/v1/license` (Reader o superior) y confirme `status=valid`. Para renovar, sustituya el archivo atómicamente; se recarga en la siguiente evaluación sin reiniciar siempre que permisos y formato original se conserven.
5. Al vencer la gracia, las funciones comerciales pasan a solo lectura/desactivadas con alertas; **recepción, almacenamiento, protección de capacidad, enrutado, protección de limpieza y validación de desidentificación no dependen del estado de licencia**. Las licencias offline no se revocan por red; nunca falsifique ni modifique el archivo.

---

## 9. Lista de Aceptación Antes de Producción

| Fase | Comprobación | Criterio de aprobación |
|---|---|---|
| Preinstalación | Host, hora, PostgreSQL, puertos, dimensionamiento de discos, espacio de copias, certificados, cuenta DB | Lista completada y firmada |
| Instalación | SHA-256 del paquete, `install.sh`, permisos de env, migración, systemd | Verificación superada; servicios activos y listos |
| Salud e inicio | `/health/live`, `/health/ready`, acceso admin, cuentas/roles separados | `ready`; tres dependencias `healthy`; sin cuenta admin compartida |
| Extremo a extremo | C-ECHO al nodo, ruta, C-STORE sintético TC, trabajo Delivered, archivo en destino | Éxito del emisor; estado correcto; sumas de verificación coinciden |
| Capacidad | Almacenamiento Normal, umbrales, dry-run, rechazo de umbral inválido (entorno de prueba) | Umbrales razonables; dry-run no borra; errores de configuración explícitos |
| Seguridad | TLS (si activo), auditoría, diagnóstico redactado, sin secretos/datos PHI en registros | Validación de certificados correcta; sin fugas |
| Copia/restauración | Tomar copia, registrar ID, ensayar restauración en entorno aislado | Informe revisado; faltantes/discrepancias vacíos o explicados |
| Entrega | Manuales, notas de versión, plan de renovación de certificados, contactos de copia y escalado | Entregados y formación realizada |

> La instalación y los ensayos locales/preproducción no sustituyen la aceptación en sitio del cliente. La integración de equipos/PACS, estabilidad, corte eléctrico/reinicio y aprobaciones de datos deben completarse y registrarse según el plan del proyecto.

---

## 10. Operación Diaria y Diagnóstico Rápido (IT)

| Síntoma | Primeras comprobaciones | Acciones |
|---|---|---|
| El servicio no arranca | `journalctl -u imagingflow-api -u imagingflow-worker -n 200`; errores de validación de configuración | Causas frecuentes: conexión a base, migración sin ejecutar, validación de certificado, orden de umbrales inválido; corregir según registro sin desactivar validaciones |
| La página no responde | `ss -lntp` para 5080/puerto configurado; firewall; ¿`Api__ListenUrl` sigue en `127.0.0.1`? | Configurar enlace LAN, restringir firewall, usar VPN/servidor de salto |
| Salud `degraded` | Campos de componente en `/health/ready` (`database`/`spool`/`dicom_listener`); registros | Corregir conectividad DB, montaje/permisos del Spool o puerto/certificado/Worker DICOM |
| El equipo no puede enviar | Coincidencia AE Title, puerto 11112, Almacenamiento Critical/Offline, DICOM TLS | Corregir AE/firewall/TLS; liberar espacio en Critical; nunca borrar archivos del Spool a mano |
| Recibido pero no entregado | Ruta activa y condiciones, C-ECHO al destino, credenciales/TLS del destino, cola | Corregir destino y reintentar; gestionar Dead Letter con registro |
| Disco Warning/Critical | `df -h`, montajes, uso de inodos, página Almacenamiento | Ampliar/archivar primero; confirmar vuelta a Normal; mantener limpieza desactivada/dry-run hasta demostrarla |
| Falla la copia | `pg_dump`/`pg_restore` presentes y compatibles, permisos/espacio de copias, clave admin, conexión DB | Corregir herramientas/espacio/permisos, reintentar y registrar ID de copia |
| Alerta/vencimiento de certificado | Vigencia, SAN, cadena CA, NTP, permisos de clave privada, registros de rotación | Reemplazar atómicamente en ventana de mantenimiento y reiniciar API; revisar rotación DICOM TLS; nunca omitir validación |

---

## 11. Referencias

- [Manual de Funciones](Manual-de-Funciones.md) · [Manual de Usuario](Manual-de-Usuario.md)
- Documentos técnicos del repositorio (subconjunto incluido en el paquete): `docs/deployment.md`, `docs/operations.md`, `docs/migration-guide.md`, `docs/storage-capacity-planning.md`, `docs/troubleshooting.md`, `docs/licensing.md`, `docs/security.md`, `docs/known-issues.md`
- Otros idiomas: `../zh-CN/安装部署手册.md`, `../en/Installation-and-Deployment-Guide.md`
