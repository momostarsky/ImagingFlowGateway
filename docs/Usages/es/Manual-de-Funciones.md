# ImagingFlow Gateway V1.0 — Manual de Funciones

| Elemento | Detalle |
|---|---|
| Producto | ImagingFlow Gateway — pasarela confiable de recepción y reenvío de imágenes médicas |
| Versión del documento | 1.0 (versión de software `1.0.0`, etiqueta Git `v1.0.0`) |
| Lectores previstos | Dirección del cliente, responsables de radiología e informática, revisores de proyecto y compras, personal de implantación y operaciones |
| Documentos complementarios | *Manual de Instalación y Despliegue*, *Manual de Usuario* (misma carpeta de idioma) |
| Aviso | Este documento describe funciones, límites y puntos de acceso del software. No constituye opinión legal, certificación ni conclusión de diagnóstico clínico. |

> **En una frase:** ImagingFlow Gateway es un **intermediario confiable** entre los equipos de imagen (emisores) y el PACS de destino: primero recibe y guarda la imagen de forma segura y después la entrega según reglas configurables. Si el espacio en disco no es seguro, rechaza de forma explícita en lugar de simular un éxito. El archivo remoto y la exportación científica desidentificada opcionales siguen el principio de **verificar antes de actuar**.

---

## 1. Propósito y Valor

TC, RM, RX, ecografía y otras modalidades envían normalmente las imágenes directamente al PACS. Cortes de red, mantenimiento del PACS, discos llenos o reenvíos fallidos provocan estudios perdidos o duplicados y dificultan el diagnóstico del problema.

ImagingFlow Gateway se sitúa entre emisores y destinos y resuelve cuatro necesidades:

1. **Recepción confiable** — guarda el archivo en el Spool local y registra su índice antes de confirmar éxito; los errores de disco o base de datos generan un fallo explícito, nunca un falso éxito.
2. **Entrega confiable** — enruta según reglas configurables (por ejemplo AE Title de origen o modalidad), reintenta automáticamente y permite reintentar, pausar, reanudar o cancelar con visibilidad completa.
3. **Operación controlada** — la consola web muestra nodos, rutas, transferencias, objetos, estado de almacenamiento y auditoría; la falta de espacio se avisa con antelación y se protege automáticamente.
4. **Ampliación segura** — archivo remoto, limpieza, filtrado científico y exportación desidentificada opcionales usan valores conservadores, verificación previa a la limpieza y trazas de auditoría claras.

![Arquitectura general de ImagingFlow Gateway](../assets/architecture-overview.svg)

*Figura 1: Arquitectura general. Las modalidades (DICOM SCU) envían a la pasarela (escucha DICOM, Spool, enrutado y entrega, procesos de fondo y API/consola de administración); los metadatos residen en PostgreSQL y la entrega va al PACS/SCP de destino. Las líneas discontinuas representan base de datos, administración y archivo opcional.*

---

## 2. Procesamiento Extremo a Extremo de un Objeto DICOM

![Flujo confiable de un objeto DICOM](../assets/workflow-receive-route.svg)

*Figura 2: Seis etapas desde la recepción hasta la entrega y, después, el ciclo opcional de archivo, limpieza y restauración.*

1. **Recepción** — la pasarela acepta C-ECHO (prueba de conectividad) y C-STORE (objetos de imagen) en el puerto DICOM (por defecto `11112`), valida el AE Title del emisor y, si está configurado, usa DICOM TLS.
2. **Protección de capacidad** — se comprueba el espacio libre del Spool y el estado de protección. `Normal` y `Warning` permiten recibir; `Critical`, `Recovery` u `Offline` rechazan o abortan la recepción para evitar escrituras corruptas.
3. **Persistencia** — el archivo se escribe de forma atómica en el Spool local y los metadatos en PostgreSQL. **Solo después de completar ambos se devuelve éxito al emisor.** Cualquier fallo se informa como fallo.
4. **Coincidencia de ruta** — se evalúan las reglas habilitadas por prioridad y condiciones como AE Title de origen o modalidad para elegir el nodo de destino.
5. **Entrega** — un trabajo de entrega envía el objeto al PACS/SCP mediante C-STORE. Los fallos se reintentan con espera creciente; el personal puede reintentar, pausar, reanudar o cancelar; los agotados pasan a `Dead Letter`.
6. **Visibilidad y auditoría** — objetos, estados de tarea, errores, almacenamiento y operaciones son visibles en la consola y en los registros de auditoría sin exponer secretos ni identificadores directos del paciente.

Ciclo opcional: tras la entrega, los objetos pueden archivarse en un almacenamiento remoto montado y verificarse por tamaño y SHA-256. La limpieza local solo es posible si existe una copia **Verified** y la política lo permite (limpieza automática **desactivada por defecto**). La restauración exige una copia Verified y reconstruye los trabajos de entrega.

---

## 3. Catálogo de Funciones

### 3.1 Comunicación DICOM e interoperabilidad

| Función | Descripción | Valor |
|---|---|---|
| C-ECHO | Comprueba si la pasarela o un nodo de destino responden | Aislamiento rápido antes de producción y durante incidencias |
| Recepción C-STORE | Acepta objetos, valida AE Title y confirma solo tras persistencia duradera | El equipo sabe si la imagen quedó guardada con seguridad |
| Reenvío C-STORE | Actúa como DICOM SCU hacia el PACS/SCP de destino | No cambia el envío del equipo; añade un intermediario confiable |
| AE Title y condiciones de ruta | Asigna destinos según AE Title de origen, modalidad y condiciones relacionadas | Diferentes equipos o tipos de estudio pueden ir a destinos distintos |
| Controles de compatibilidad | Opciones acotadas de sintaxis de transferencia y equipos heredados; el análisis estricto es la postura predeterminada | Compatibilidad controlada; validar cada equipo en sitio |
| DICOM TLS opcional | TLS 1.2/1.3, CA confiable, mTLS opcional y comprobación de rotación de certificados | Protege el envío de imágenes entre segmentos de red |

> Interoperabilidad: verificado con DCMTK 3.6.6 como par DICOM independiente. Las modalidades, modelos de PACS y sintaxis concretos del cliente requieren integración y aceptación en sitio.

### 3.2 Recepción confiable y protección de capacidad

- **Escritura atómica + índice en base de datos** — cada objeto se escribe en un archivo temporal, se valida, se renombra de forma atómica y se indexa antes de informar éxito; no existen objetos «exitosos» a medias.
- **Modelo de estados** — `Normal` → `Warning` → `Critical` → `Recovery`, más `Offline` cuando el volumen no está disponible; la decisión combina porcentaje libre y reserva de protección.
- **Valores predeterminados** — por debajo del 20 % libre entra en Warning; por debajo del 10 % entra en Critical y detiene la recepción; la recuperación exige histéresis y reserva. La reserva de emergencia es de 256 MiB por defecto; en producción suelen usarse 1–5 GiB.
- **Nunca un falso éxito** — con capacidad crítica, reserva incumplida, fallo de escritura en base de datos o disco no escribible, el emisor recibe un fallo DICOM y no se inventa un trabajo completado.
- **Seguridad de limpieza** — la limpieza automática está desactivada por defecto. Requiere una copia de archivo Verified, escribe el registro de limpieza antes de borrar, y el modo de alto riesgo «limpiar sin archivo» está desactivado por defecto y exige confirmación explícita.
- **Visibilidad** — la página Almacenamiento muestra espacio libre, estado, motivos de rechazo, política de retención y un dry-run seguro que nunca borra archivos.

![Protección de almacenamiento y planificación de capacidad](../assets/storage-protection.svg)

*Figura 3: Modelo de semáforo para el espacio libre del Spool, valores de protección predeterminados y ejemplo de dimensionamiento: 150 estudios/día × 10 MiB × 1,1 ≈ 1,61 GiB/día; planificación a 90 días ≈ 189,53 GiB.*

### 3.3 Rutas, trabajos de entrega y reintentos

| Capacidad | Descripción |
|---|---|
| Reglas de enrutado | Múltiples condiciones con prioridad; activar/desactivar; estado efectivo visible tras cambios |
| Trabajos de entrega | Nodo de destino, estado, número de intentos, clasificación de error y último resumen |
| Reintentos y espera | Errores reintentables (destino sin conexión, timeout) se reintentan automáticamente; al agotarse pasan a `Dead Letter` |
| Acción manual | Reintentar, pausar, reanudar o cancelar trabajos elegibles; cada acción queda auditada |
| Estados trazables | `Pending`, `InProgress`, `RetryWait`, `Delivered`, `Failed`, `DeadLetter`, `Unknown`, `Cancelled` y similares se muestran juntos |
| Integridad de origen | Los archivos de origen son de solo lectura; el estado de entrega y las sumas de verificación son trazables |

### 3.4 Ciclo de almacenamiento y archivo remoto (opcional)

- **Destino** — un directorio SMB/NFS montado; la aplicación no necesita credenciales directas de almacenamiento de objetos.
- **Elegibilidad** — los objetos deben estar persistidos, todos los trabajos de entrega relacionados en `Delivered`, y cumplir antigüedad mínima, límites de lote y ventana de archivo permitida para no competir con el trabajo diurno.
- **Verificación** — cada escritura remota se verifica por tamaño y SHA-256 antes de marcarse `Verified`; los fallos conservan el archivo local, reintentan y generan alertas.
- **Restauración** — se restaura por Study Instance UID o Series Instance UID desde copias Verified en la consola; reconstruye los trabajos de entrega, informa fallos parciales y mantiene el estado original si falla.
- **Protección de limpieza** — sin copia Verified, política desactivada, modo de alto riesgo no aprobado o trabajos activos impiden la limpieza; el registro de limpieza se escribe antes de borrar archivos.

### 3.5 Filtrado científico, desidentificación y exportación

Pensado para preparación de datos de investigación y docencia autorizadas. **La postura predeterminada es exportación desidentificada; no existe un interruptor para saltar los controles de seguridad.**

1. **Filtrar y previsualizar** — filtrar por rango de fechas de estudio, modalidad, región anatómica, AE Title de origen y metadatos; la vista previa cuenta coincidencias sin modificar ni exportar archivos.
2. **Congelar consulta y crear exportación** — revisar recuentos, bytes estimados, exclusiones, objetos en cuarentena/ausentes y avisos antes de crear el trabajo.
3. **Desidentificación por reglas** — el perfil predeterminado `default-strict-safe-harbor` v1 usa tablas basadas en PS3.15 Annex E y las 18 categorías del Safe Harbor (113 reglas cada una), con acciones de eliminar, sustituir, poner a cero o desplazar fechas, generalizar edad, limpiar texto y reasignar UID.
4. **Validación independiente fail-closed** — cada archivo exportado se relee y se verifican declaración, etiquetas residuales, valores canario, validez de UID, riesgo de texto incrustado en píxeles e integridad del archivo; cualquier fallo excluye el elemento del manifiesto y del paquete finales.
5. **Aviso de texto incrustado** — el texto o identificadores quemados en los píxeles no se eliminan limpiando etiquetas. Por defecto se bloquea con aviso; solo una autorización que registre la aceptación del riesgo puede permitirlo, y sigue siendo necesaria revisión manual o nueva adquisición.
6. **Entregables** — `manifest.csv`, `deidentification-report.json`, archivos desidentificados y `package.zip` opcional; el informe registra modo de perfil, versión de tabla de reglas, hash de instantánea de reglas, recuentos y fallos, sin identificadores directos originales.
7. **Capacidad y reanudación** — la exportación se pausa si baja la capacidad del área de exportación sin bloquear la recepción principal, se reanuda tras recuperarse y admite cancelar/reintentar y limpieza opcional por caducidad (desactivada por defecto).

### 3.6 Consola de administración, API y auditoría

![Mapa de la consola de administración](../assets/console-map.svg)

*Figura 4: Páginas de la consola y tareas habituales. Los menús y mensajes están disponibles en chino, inglés y español.*

| Página (menú) | Propósito | Roles habituales |
|---|---|---|
| Panel | Resumen de nodos, rutas, transferencias, objetos y protección de almacenamiento | Todos los usuarios autenticados |
| Nodos | Mantener nodos PACS/SCP de destino, ejecutar C-ECHO, ver estado | Administrador / operador |
| Rutas | Mantener reglas, prioridad y condiciones | Administrador / operador |
| Transferencias | Ver trabajos; reintentar, pausar, reanudar, cancelar; tratar Dead Letter | Administrador / operador |
| Objetos | Consultar objetos recibidos, sumas de verificación, estado de ruta y archivo | Solo lectura y superiores |
| Almacenamiento | Ver estado de capacidad, motivos de rechazo, políticas y dry-run | Solo lectura y superiores |
| Archivo y restauración | Trabajos de archivo, copias verificadas, restauración por Study/Series y registros de limpieza | Administrador / operador |
| Exportación científica | Filtrar, previsualizar, crear/cancelar/reintentar exportaciones, descargar manifiesto e informe | Administrador, `research_exporter` |
| Registros de auditoría | Consultar inicio de sesión, configuración, tareas, exportaciones y autorizaciones | Administrador / auditor |
| Ajustes | Crear/activar/desactivar usuarios, restablecer contraseñas, asignar roles, emitir/revocar tokens de API | Administrador |

- **Autenticación** — sesión de navegador con usuario/contraseña (cookie); la integración entre sistemas usa tokens de API mediante la cabecera `X-Api-Key`.
- **Roles** — `admin`, `operator`, `readonly`, `auditor` y `research_exporter` (asignado por implantación/administración vía API cuando sea necesario). Sin autenticación devuelve 401; acciones prohibidas devuelven 403 y se auditan.
- **Protección de acceso** — cinco fallos consecutivos bloquean la cuenta 15 minutos (se reinicia al acertar); los administradores pueden desactivar cuentas y restablecer contraseñas.
- **Auditoría** — registra quién hizo qué y cuándo con campos sensibles redactados; los registros y paquetes de diagnóstico no contienen contraseñas, credenciales de conexión, claves privadas, claves API ni identificadores directos del paciente.

### 3.7 Seguridad, comprobaciones de salud y licencia offline

- **HTTPS de administración** — TLS 1.2/1.3 con certificados emitidos por CA, redirección HTTP→HTTPS y HSTS opcionales; **no existe una opción para omitir la validación de certificados**. Un fallo de certificado detiene el arranque o falla de forma explícita sin degradar en silencio.
- **DICOM TLS / mTLS** — comprobación opcional de certificado del par, CA confiable, versiones de protocolo, huellas permitidas y comprobaciones periódicas de rotación; si la rotación falla se conserva el certificado anterior y se genera una alerta crítica.
- **Mínimo privilegio** — contenedores/procesos se ejecutan como usuario no root; permisos de configuración sensibles restringidos; los registros y paquetes de diagnóstico recogen solo contenido permitido.
- **Endpoints de salud** — `/health/live` indica si el proceso está vivo; `/health/ready` comprueba base de datos, Spool y escucha DICOM, e informa de componentes degradados.
- **Licencia offline** — verificación de firma Ed25519 sin conexión; solo controla funciones comerciales (concurrencia de exportación por lotes, marca visual, soporte SLA, etc.) y **nunca bloquea la seguridad central ni la recepción/entrega clínica**. Recepción, almacenamiento, protección de capacidad, enrutado/entrega, protección de limpieza y validación fail-closed de desidentificación siguen funcionando si la licencia falta, caduca o es inválida.
- **Diagnóstico y alertas** — paquetes de diagnóstico redactados para soporte; alertas de baja capacidad, fallos de entrega, fallos de archivo, problemas de certificado y de licencia.

### 3.8 Copia de seguridad, actualización y operaciones

- Las copias incluyen volcado PostgreSQL en formato personalizado, instantánea redactada de configuración y manifiesto con SHA-256. El anillo de claves DataProtection y los datos de mapeo de desidentificación se excluyen por diseño y deben protegerse aparte según la política de claves.
- La restauración verifica manifiesto, hashes, estado de la base de destino y compatibilidad de versiones. Un **destino no vacío se rechaza por defecto (409 `RESTORE_TARGET_NOT_EMPTY`)** salvo confirmación explícita con `--force`. El informe posterior lista archivos faltantes, sobrantes y con suma distinta y **nunca borra archivos en silencio**.
- Copia antes de cada actualización; se conservan directorios de versiones anteriores para rollback. Si una migración de base de datos no es compatible hacia atrás, el rollback requiere restaurar la copia previa a la actualización.

---

## 4. Escenarios Típicos

| Escenario | Cómo se usa | Resultado |
|---|---|---|
| Fallos ocasionales de equipo a PACS | Apuntar equipos a la pasarela y configurar ruta al PACS | El éxito del equipo indica almacenamiento seguro; la entrega posterior se reintenta |
| Varios equipos a PACS distintos | Crear varias reglas por AE Title de origen o modalidad | Entrada controlada con enrutado centralizado y visibilidad de fallos |
| Poco espacio en disco | Vigilar avisos/estado crítico de Almacenamiento y archivar o ampliar a tiempo | Evita corrupción por disco lleno o pérdida silenciosa |
| Refuerzo entre segmentos de red | Activar HTTPS de administración y DICOM TLS/mTLS | Gestión y envío de imágenes protegidos con fallos explícitos |
| Retención prolongada y liberación de espacio | Configurar archivo montado, ventana y política de limpieza | Los archivos locales solo son elegibles tras verificar la copia remota |
| Preparación de datos científicos | Usuarios autorizados filtran, previsualizan y crean exportaciones desidentificadas | Paquetes con manifiesto e informe de verificación; objetos de alto riesgo bloqueados |

---

## 5. Roles y Responsabilidades Sugeridas

| Rol | Responsabilidad sugerida | No debe hacer |
|---|---|---|
| Responsable de proyecto/negocio | Confirmar alcance, criterios de aceptación, plan de pruebas en sitio y aprobación de uso de datos | Editar archivos del servidor o compartir contraseñas de administrador |
| Administrador del sistema (`admin`) | Usuarios y roles, tokens, nodos/rutas, almacenamiento/archivo, certificados y licencia | Prestar una cuenta de administrador compartida |
| Operador (`operator`) | Gestión diaria de transferencias, reintentos, restauraciones y C-ECHO a nodos | Borrar archivos del Spool o alterar la base de datos manualmente |
| Solo lectura (`readonly`) | Consultar panel, objetos y estado de almacenamiento | Cambiar configuración o procesar trabajos |
| Auditor (`auditor`) | Revisar registros de auditoría y cambios | Realizar cambios operativos en lugar de administradores |
| Exportador científico (`research_exporter`) | Filtrar, crear, reintentar y descargar exportaciones desidentificadas autorizadas | Autorizar riesgo de texto incrustado, acceder a tablas de mapeo o endpoints de reidentificación |
| Ingeniero de implantación/IT | Servidor, PostgreSQL, discos, certificados, copia/restauración, actualizaciones e investigación | Probar con datos reales de pacientes sin aprobación |

---

## 6. Entorno de Ejecución y Límites Conocidos

| Elemento | Requisito/límite V1.0 |
|---|---|
| Servidor | Linux x64 con paquete nativo autocontenido + systemd, o Linux con Docker Compose |
| Base de datos | PostgreSQL 16 o superior; único almacén de tareas/metadatos en V1.0, sin alternativa de otra base de datos |
| Pares DICOM | Equipos y PACS/SCP estándar C-ECHO/C-STORE; verificado con DCMTK 3.6.6, los equipos del cliente requieren integración y aceptación en sitio |
| Navegador | Navegador moderno (Chrome/Edge/Firefox recientes recomendados); consola solo por LAN/VPN |
| Puertos por defecto | La API de administración escucha `127.0.0.1:5080` por defecto; el acceso LAN se configura y protege con firewall; DICOM por defecto `11112`; PostgreSQL `5432` no debe exponerse a redes no confiables |
| Pendiente / diferido | Pruebas con modelos concretos de PACS/equipos del cliente, estabilidad 24h/72h, corte eléctrico real/reinicio de host, host nativo Windows, sintaxis de transferencia comprimida en sitio y aprobación del cliente se completan en sitio/preproducción según el plan. Si un host restringido no tiene systemd, se usa un ensayo equivalente con prefijo temporal y modo staged. |
| Redacción de cumplimiento | El producto ofrece controles técnicos y auditoría, pero no realiza afirmaciones de certificación ni garantías absolutas; el cliente sigue siendo responsable de privacidad, gobierno de datos y evaluación normativa local. |

---

## 7. Navegación de Documentos

- [Manual de Instalación y Despliegue](Manual-de-Instalación-y-Despliegue.md): preparación, dimensionamiento, instalación nativa/Compose, certificados, licencia, copias y actualización.
- [Manual de Usuario](Manual-de-Usuario.md): comprobaciones diarias para personal no técnico, uso de páginas, nociones de almacenamiento/certificados y resolución de problemas.
- Otros idiomas: `../zh-CN/功能说明书.md`, `../en/Function-Manual.md`.
- Referencias técnicas del repositorio (`docs/`): `release-notes-1.0.md`, `deployment.md`, `operations.md`, `migration-guide.md`, `compliance-boundary.md`, `known-issues.md`.

---

## 8. Glosario

| Término | Explicación sencilla |
|---|---|
| DICOM | Estándar internacional para intercambiar imágenes médicas e información asociada |
| AE Title | «Nombre» DICOM que identifica una aplicación; si no coincide, no hay conexión |
| C-ECHO | Prueba DICOM de «¿estás ahí?» que no transmite imágenes |
| C-STORE | Operación DICOM que envía un objeto de imagen |
| PACS / SCP | Sistema de archivo y comunicación de imágenes / servicio DICOM receptor |
| Spool | «Bandeja de entrada» local protegida de la pasarela con los archivos recibidos |
| PostgreSQL | Base de datos con índice de objetos, trabajos, políticas y auditoría |
| TLS / mTLS | Cifrado del transporte / autenticación mutua con certificados |
| Certificado | Identidad electrónica que demuestra que el servidor es quien dice ser; no se ignoran los avisos |
| Desidentificación | Eliminar o sustituir identificadores personales para investigación u otros usos |
| Fail-Closed | «Ante la duda, rechazar»: si falla la validación se bloquea la salida |
| Licencia | Archivo de autorización offline que solo afecta funciones comerciales, nunca la seguridad central ni el envío/recepción |
