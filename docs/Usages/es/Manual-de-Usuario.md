# ImagingFlow Gateway V1.0 — Manual de Usuario (Para Personal No Técnico)

| Elemento | Detalle |
|---|---|
| Versión del software | ImagingFlow Gateway `1.0.0` |
| Lectores previstos | Recepción y técnicos de radiología, administradores del servicio, personal autorizado de exportación científica, auditores y responsables — sin conocimientos de programación ni servidores |
| Lo que necesita de IT | Dirección de acceso, usuario y contraseña inicial personales, su rol, cómo conectarse a la red/VPN del hospital y el contacto de soporte |
| Documentos complementarios | *Manual de Funciones*, *Manual de Instalación y Despliegue* (misma carpeta de idioma) |

> **Recuerde tres reglas sencillas**
> 1. En pantalla, **verde** significa normal, **amarillo** significa planificar con antelación y **rojo** significa llamar a IT de inmediato. **En amarillo o rojo nunca borre archivos por su cuenta.**
> 2. Las imágenes se protegen con «guardar primero, reenviar después». **Nunca cambie el nombre, mueva ni borre archivos de imagen en el servidor.**
> 3. **Nunca comparta contraseñas, tokens de API ni claves privadas**, ni los apunte en notas o los publique en grupos de chat. Si ve un aviso de certificado o un error que no entiende, deténgase y llame a IT.

---

## 1. Antes de Empezar: Su Tarjeta de Acceso

Confirme con IT los siguientes datos y conserve su tarjeta de referencia (nunca escriba la contraseña en ella):

| Elemento | Mis datos (ejemplo) |
|---|---|
| Dirección de acceso | `http://<servidor-del-hospital>:5080/login` (o la dirección `https://...` que indique IT) |
| Mi usuario / rol | p. ej. `zhangsan` / Solo lectura u Operador |
| Red | LAN del hospital, o primero conectar la VPN del hospital |
| Navegador recomendado | Versión reciente de Edge, Chrome o Firefox |
| Teléfono/ticket de soporte IT | ____________________ |

**Primeros pasos:**

1. Conéctese a la red del hospital (o VPN) y abra la dirección facilitada por IT.
2. Introduzca usuario y contraseña en la página de acceso.
3. Si aparece «cuenta bloqueada» o «contraseña incorrecta»:
   - Cinco intentos fallidos seguidos bloquean la cuenta durante 15 minutos. Espere y vuelva a intentarlo, o pida a un administrador que restablezca su contraseña.
   - No adivine repetidamente ni utilice la cuenta de otra persona.
4. Al entrar, compruebe que el **Panel** muestre estado normal. Si ve un aviso, siga las comprobaciones de la sección 3.
5. Al terminar, pulse **Cerrar sesión** arriba a la derecha, especialmente en equipos compartidos.

> **Sobre los roles:** Solo lectura puede consultar. Operador puede reintentar trabajos, probar nodos y restaurar archivos. Administrador gestiona usuarios, rutas y ajustes. Auditor revisa principalmente registros. Solicite permisos adicionales por el proceso de aprobación, no pida prestada la cuenta de otra persona.

---

## 2. Orientación: Para Qué Sirve Cada Menú

![Mapa de páginas de la consola de administración](../assets/console-map.svg)

*Figura 1: Menú izquierdo tras iniciar sesión. Puede ver menos menús según su rol; es normal, es control de accesos.*

| Lo que quiere hacer | Dónde pulsar | Qué puede hacer (lenguaje sencillo) |
|---|---|---|
| Ver si todo funciona | **Panel** | Resumen de nodos, rutas, transferencias, objetos y almacenamiento |
| Preguntar «¿está el PACS de destino?» | **Nodos** | Ver nodos de destino y pulsar **C-ECHO**, como «llamar para preguntar si está ahí». Añadir/editar nodos lo hacen normalmente administrador u operador |
| Ver a dónde van las imágenes | **Rutas** | Comprobar si las reglas están activas. Modificar con cuidado: un campo cada vez y con revisión de IT |
| Ver si las imágenes se entregaron | **Transferencias** | Ver estados; reintentar, pausar, reanudar o cancelar trabajos elegibles (según rol) |
| Buscar un estudio concreto | **Objetos** | Ver objetos recibidos, sumas de verificación, estado de ruta/archivo. Solo consulta, no mueva archivos |
| Ver si hay espacio en disco | **Almacenamiento** | Semáforo verde/amarillo/rojo, espacio libre y motivos de protección. Puede ejecutar **dry-run**, que no borra nada |
| Recuperar imágenes del archivo remoto | **Archivo y restauración** | Ver trabajos de archivo y copias Verified; restaurar por Study/Series (requiere operador/administrador) |
| Preparar datos de investigación | **Exportación científica** | Filtrar → vista previa → crear exportación → descargar manifiesto e informe. Solo roles autorizados; salida desidentificada |
| Ver «quién hizo qué y cuándo» | **Registros de auditoría** | Filtrar por fecha/autor/acción para trazabilidad. Nunca edite ni evite la auditoría |
| Gestionar cuentas y tokens | **Ajustes** | El administrador crea/activa/desactiva usuarios, restablece contraseñas, ajusta roles y emite/revoca tokens de API |

---

## 3. Comprobación del Entorno de Ejecución: Revisión de 60 Segundos

No hace falta entender servidores para saber si hoy el sistema funciona. Siga este orden.

### 3.1 Lista de Un Minuto (Usuarios No Técnicos)

| Paso | Qué comprobar | Dónde | Aspecto normal | Si no es normal |
|---|---|---|---|---|
| 1 | ¿Abre la página? | Dirección del navegador | Aparece el acceso y puede entrar | Revise red/VPN y la sección 6 |
| 2 | ¿Hay aviso general? | Panel | Sin banda roja de error; estado del servicio normal | Haga captura y llame a IT |
| 3 | ¿De qué color es la luz de almacenamiento? | Almacenamiento | **Verde Normal**, más de 20 % libre | Amarillo: contacte hoy con IT para planificar; Rojo: llame de inmediato y detenga el envío |
| 4 | ¿Hay imágenes atascadas? | Transferencias | Sin muchos `Failed`/`Dead Letter` ni `RetryWait` prolongados | Ejecute C-ECHO al nodo y avise a IT (secciones 5 y 6) |
| 5 | ¿Hay alertas? | Panel/alertas | Sin alertas nuevas o ya atendidas | Anote hora y texto; envíe a IT |
| 6 | ¿Hay candado de seguridad (si usa HTTPS)? | Barra del navegador | Candado/conexión segura sin aviso | **Nunca pulse «continuar de todos modos»**. Deténgase y llame a IT |
| 7 | ¿La hora del equipo es correcta? | Reloj del sistema | Fecha, hora y zona correctas | Active sincronización automática o avise a IT |

> **Solo para compañeros de IT (usuarios normales pueden omitirlo):**
> ```bash
> curl -sS http://<IP-LAN-del-servidor>:5080/health/live     # proceso vivo: se espera 200
> curl -sS http://<IP-LAN-del-servidor>:5080/health/ready    # se espera status=ready; database/spool/dicom_listener healthy
> ```
> Si `live` falla, el servicio no está en marcha o hay un problema de red. Si `ready` indica `degraded`, la base de datos, el disco Spool o la escucha DICOM necesitan atención. No reinicie servidores «por si acaso».

### 3.2 Entender los Estados del Sistema y del Almacenamiento

- **`ready`** — proceso, base de datos, Spool y escucha DICOM funcionan; se pueden recibir imágenes con normalidad.
- **`degraded`** — el servicio está activo pero un componente falla (base desconectada, Spool sin escritura, escucha DICOM detenida, Worker caído). Puede que no se reciban o entreguen imágenes: avise a IT.
- **`Normal` almacenamiento (verde)** — recepción permitida; siga la rutina.
- **`Warning` almacenamiento (amarillo)** — menos del 20 % libre; aún se recibe, pero hoy debe archivarse, limpiarse o ampliarse. No espere al rojo.
- **`Critical` almacenamiento (rojo)** — menos del 10 % libre; se detiene la recepción y los equipos reciben un fallo. Llame a IT de inmediato, libere/amplíe espacio y espere a que vuelva a Normal antes de reenviar.
- **`Recovery`** — ya se liberó espacio, pero el sistema necesita cumplir condiciones de búfer/histéresis para volver a aceptar. Espere; no reenvíe lotes grandes.
- **`Offline`** — falló el sondeo del disco/volumen y la recepción está pausada. Llame a IT para revisar disco o montaje.

---

## 4. Configuración y Gestión del Almacenamiento (Sin Ser Experto en Discos)

![Semáforo de protección del almacenamiento](../assets/storage-protection.svg)

*Figura 2: El espacio en disco funciona como el nivel de un depósito: verde normal (>20 %), amarillo aviso (10–20 %), rojo crítico (<10 %). En rojo, no siga enviando lotes grandes ni borre archivos.*

### 4.1 Piense en Cuatro Espacios

| Nombre | Analogía cotidiana | Qué contiene | Quién lo gestiona |
|---|---|---|---|
| **Spool** | Bandeja de recepción | Archivos recién recibidos esperando PACS o archivo | IT gestiona capacidad; **todos: nunca borrar/mover archivos** |
| **PostgreSQL** | Fichas del catálogo | Dónde está cada imagen, estado de tareas, rutas, auditoría | IT realiza copias y mantenimiento |
| **Carpeta de copias** | Caja fuerte de copias | Base de datos e instantánea de configuración para recuperarse de errores o actualizaciones fallidas | IT copia periódicamente y replica fuera del host |
| **Archivo remoto (opcional)** | Almacén externo | Copias verificadas que permiten liberar espacio local y recuperar imágenes después | IT configura montaje/ventana; operadores restauran |

### 4.2 Qué Puede y Qué No Puede Hacer en Almacenamiento

- **Puede ver:** estado actual (verde/amarillo/rojo), porcentaje y bytes libres, motivo del rechazo, política de retención y candidatos de limpieza.
- **Puede hacer (con permiso):** ejecutar un **dry-run** en pruebas o con indicaciones de IT para ver qué objetos se verían afectados. **Dry-run solo consulta; nunca borra.**
- **No debe:** borrar archivos de `spool/` en el servidor, editar la base de datos ni desactivar protecciones / forzar limpieza solo para poner verde. Eso rompe la relación archivo-índice y dificulta la recuperación.
- **Política por defecto:** **la limpieza automática está DESACTIVADA por defecto**, decisión deliberada de seguridad. Solo cuando IT confirme que archivo, copias y restauración son fiables debe evaluarse su activación.

### 4.3 Qué Hacer Ante Amarillo o Rojo

| Lo que ve | Significado | Haga estas tres cosas ahora | No haga |
|---|---|---|---|
| **Amarillo Warning** | Menos del 20 % libre | ①Capture pantalla; ②avise a IT para ampliar/archivar; ③confirme que se atiende hoy | No lo posponga; no borre archivos |
| **Rojo Critical** | Menos del 10 % libre, recepción detenida | ①Llame por teléfono a IT; ②diga a técnicos que no reenvíen repetidamente; ③anote la hora | No reenvíe lotes; no borre archivos del Spool |
| **Offline** | Volumen no disponible | ①Llame a IT para revisar montaje/disco; ②pause el envío | No formatee discos; no reinicie y se aleje |
| **Recovery** | Espacio liberado, el sistema se comprueba | Espere confirmación de verde de IT; valide con un objeto pequeño | No envíe todo el atraso de golpe |

> **Límite de seguridad:** la limpieza exige primero una copia remota **Verified**. Sin copia verificada el sistema conserva el archivo local antes que perder una imagen por ganar espacio.

---

## 5. Configuración de Seguridad de Certificados (Sentido Común del Candado)

![Certificados y protección TLS](../assets/tls-certificates.svg)

*Figura 3: Dos canales protegidos por certificados: ① personas/navegador ↔ página de administración; ② equipos de imagen ↔ pasarela ↔ PACS. El candado indica identidad y transferencia protegidas.*

### 5.1 ¿Qué Es un Certificado y Por Qué le Importa al Personal No Técnico?

Un certificado es el «documento de identidad electrónico» del servidor. El navegador lo usa para verificar que llegó a la **pasarela real del hospital** y no a un impostor; además, el cifrado protege su contraseña y acciones. DICOM TLS añade un canal cifrado y con identidad verificada entre equipos y pasarela.

**Solo necesita reconocerlo y usarlo; nunca genera certificados:**

1. Abra la dirección **`https://`** facilitada por IT; la barra debe mostrar un **candado** sin aviso rojo.
2. En el primer uso, confirme los datos del certificado según indique IT (por ejemplo dirección/organización correctas). Si IT pide instalar el certificado raíz del hospital, obténgalo solo por canales oficiales de IT.
3. **Nunca** pulse «Avanzado → Continuar» ante «la conexión no es privada / certificado no válido / caducado». Deténgase, haga una captura (incluido el texto de error) y llame a IT.
4. IT avisará antes de renovar el certificado y lo reemplazará en una ventana de mantenimiento. **Las claves privadas y contraseñas de certificados no son tarea del usuario normal**: no las pida, copie ni envíe por chat.
5. Un reloj muy incorrecto en PC/teléfono provoca falsos errores de certificado; active la sincronización automática.

### 5.2 Cómo Ayudar Durante la Renovación de Certificados

| Momento | Qué hacer |
|---|---|
| Recibe aviso de vencimiento (idealmente 30 días antes) | Revise la dirección y fecha de vencimiento; pregunte a IT el plan de mantenimiento |
| Antes del mantenimiento | Guarde su trabajo y cierre sesión; evite enviar lotes grandes durante la ventana |
| Después del mantenimiento | Reabra la dirección `https://`, confirme el candado, inicie sesión y haga un C-ECHO/envío pequeño de prueba |
| Si algo parece mal | Diga a IT la hora exacta, el texto de error y adjunte captura; **nunca** cambie la seguridad del navegador ni el archivo hosts para «saltarlo» |

### 5.3 DICOM TLS (Si Sus Equipos Usan DICOM Cifrado)

- Si un equipo o PACS informa «TLS/certificado/conexión rechazada», primero confirme si IT cambió la red o el AE Title del equipo; anote el mensaje exacto y deje que IT revise certificados y hora en ambos extremos.
- Si IT anuncia rotación de certificado de un equipo, pause unos minutos el envío de ese equipo según indique y después pruebe con un objeto sintético.

---

## 6. Resolución de Problemas Comunes (Qué Hacer Primero y a Quién Llamar)

![Árbol de diagnóstico para personal no técnico](../assets/troubleshooting-tree.svg)

*Figura 4: Cuatro ramas: página/accesso, envío/recepción de imágenes, avisos de almacenamiento/certificado y archivo/exportación/copias. Haga primero las comprobaciones seguras; si duda, deténgase y llame a IT.*

### 6.1 Tabla de Referencia Rápida

| Lo que veo | Causa probable (lenguaje sencillo) | Qué puedo revisar primero | Cuándo llamar a IT / qué incluir |
|---|---|---|---|
| La página no abre / carga sin fin | Sin LAN/VPN del hospital; dirección incorrecta; servicio caído o bloqueado por firewall | Revise VPN y URL; pruebe otro navegador; pregunte a un compañero si le abre | Llame de inmediato; incluya hora, IP del equipo si la sabe y captura |
| Acceso dice usuario/contraseña incorrectos | Error de escritura; cuenta bloqueada; administrador desactivó cuenta | Revise mayúsculas/método de entrada; espere 15 minutos y pruebe una vez; no siga adivinando | Pida al administrador restablecer/activar; **nunca envíe su contraseña** |
| La página abre pero dice «no autorizado/sin permiso» | Su rol no permite esa acción | Revise su rol; solicite cambio por aprobación | Indique la acción intentada y el texto exacto; no use la cuenta de administrador |
| El equipo no puede enviar imágenes | IP/puerto/AE Title de destino incorrectos; firewall; almacenamiento en rojo; DICOM TLS incompatible | Anote el error del equipo; diga a técnicos que no reenvíen sin parar | Pase a IT el texto del error, hora y AE Title del equipo; nunca envíe datos reales del paciente a grupos de chat |
| La página dice recibido, pero PACS no muestra imagen | PACS de destino caído/mantenimiento; ruta no coincide; transferencia reintentando/fallida; certificado del destino | Vea Transferencias por `Failed`/`DeadLetter`/`RetryWait`; pida a un operador un C-ECHO al nodo | Pase a IT/operador Study/ID de objeto (no historia completa), estado de tarea y hora |
| Almacenamiento en amarillo/rojo | Poco espacio (<20 %/<10 %) o fallo de montaje | Captura; avise a IT; en rojo detenga envíos; **no borre nada** | Amarillo: contacte hoy; Rojo: llame de inmediato con captura y hora |
| El navegador muestra aviso rojo de certificado | Certificado caducado, dirección no coincide, reloj incorrecto o certificado no confiable | **Deténgase; no continúe**; revise reloj del equipo | Llame de inmediato; envíe captura, dirección y código de error |
| Trabajo de archivo falló / no se puede restaurar | Almacén remoto lleno/desconectado/sin permisos; o no hay copia Verified | Revise error en Archivo; anote Study/Series ID | Contacte operador/IT; no borre archivos locales ni copie manualmente al Spool |
| Exportación científica bloqueada | Texto incrustado en píxeles; validación de desidentificación fallida; poco espacio; sin permiso | Lea el mensaje; pida revisión a personal autorizado; no intente evitarlo | Contacte administrador/responsable científico con ID de exportación y motivo del bloqueo |
| Error de copia/restauración | `409` significa destino no vacío (protege datos existentes); ruta/ID incorrectos; problema de disco/BD | Confirme con IT que se pretende un entorno de destino vacío; no fuerce repetidamente | IT lo gestiona; incluya ID/fecha de copia y texto completo del error |
| Sistema lento/tiempos de espera | Disco casi lleno; base/red ocupadas; muchos reintentos; exportaciones simultáneas | Revise luz de almacenamiento y cola de transferencias; pause exportaciones masivas temporalmente | Anote hora, duración y páginas lentas; informe a IT |

### 6.2 Plantilla de Aviso para IT (Copiar y Pegar)

```text
[Hora] __:__ del ____-__-__ (lo más exacta posible)
[Ámbito] No abre la página / No puedo entrar / Fallo de envío del equipo / PACS no recibe / Aviso de almacenamiento / Aviso de certificado / Otro
[Qué estaba haciendo] p. ej. enviando 1 estudio TC / abriendo Almacenamiento / iniciando sesión / creando exportación científica
[Mensaje exacto] Copie todo el texto en pantalla o adjunte captura (oculte identificadores directos como nombre del paciente)
[Identificadores] AE Title del equipo: ______; Study/Series/SOP ID: ______; ID de tarea/exportación/copia: ______
[Ya intenté] p. ej. reconectar VPN, reabrir navegador, esperar 15 minutos, pedir C-ECHO a operador (resultado: __)
```

> **Nunca envíe por correo normal, grupo de chat o ticket en texto claro:** contraseñas, tokens de API de administrador, cadenas de conexión, claves privadas, contenido de licencia, imágenes reales de pacientes ni identificadores directos. Si el diagnóstico requiere datos, use canales aprobados por IT (capturas redactadas, paquetes de diagnóstico).

### 6.3 Deténgase y Llame por Teléfono de Inmediato (No Solo Envíe Mensaje)

- Almacenamiento en **rojo Critical** u **Offline** mientras los equipos siguen enviando;
- Aparece aviso de certificado del navegador y no puede confirmar la causa, o alguien le pide «continuar de todos modos»;
- Aparecen muchos trabajos `Failed/DeadLetter` o el PACS de destino no recibe nada;
- Copia/restauración informa `missingFiles` o `checksumMismatches` no vacíos, o alguien pide restauración forzada/borrado;
- Sospecha que se expuso una cuenta, token o clave privada de certificado.

---

## 7. Chuleta Diaria / Semanal / Mensual

### 7.1 Cada Día (2–3 Minutos)

- [ ] Puede iniciar sesión; el Panel no tiene alertas rojas
- [ ] Luz de almacenamiento verde (amarillo se atiende hoy; rojo se comunica de inmediato)
- [ ] Sin gran cantidad de transferencias fallidas o Dead Letter
- [ ] Candado del navegador correcto al usar HTTPS
- [ ] Cerrar sesión al salir (obligatorio en equipos compartidos)

### 7.2 Cada Semana (5–10 Minutos, Operador/Administrador)

- [ ] Revisar 1–2 reglas de ruta y confirmar que reflejan el flujo del servicio
- [ ] Ejecutar C-ECHO a cada nodo de destino
- [ ] Revisar que los trabajos de archivo se ejecuten en su ventana y sin copias fallidas
- [ ] Revisar alertas y auditoría sin elementos pendientes
- [ ] Recordar a IT comprobar éxito de copias y tendencia de crecimiento de disco

### 7.3 Cada Mes / En Cambios

- [ ] Con IT, confirmar al menos un ensayo de restauración en entorno de pruebas
- [ ] Revisar vigencia de certificados (renovar 30 días antes; reemplazar/validar 7 días antes)
- [ ] El administrador elimina cuentas y tokens de API sin uso
- [ ] Exportaciones científicas entregadas y conservadas según aprobación; caducadas limpiadas según norma
- [ ] Avisar a IT antes de cambios de equipos, PACS o red, con plan de rollback

---

## 8. Preguntas Frecuentes

**P1: El equipo dice éxito al enviar, pero el PACS aún no muestra la imagen.**  
R: El «éxito» del equipo significa que la pasarela guardó la imagen e índice de forma segura; la entrega al PACS ocurre en segundo plano y se reintenta si está temporalmente caído. Revise Transferencias; no reenvíe el mismo estudio solo porque el PACS tarde.

**P2: Almacenamiento está amarillo/rojo, ¿puedo borrar imágenes antiguas?**  
R: No. Revise la página y llame a IT. La limpieza solo ocurre cuando se cumplen política y copia verificada, ejecutada por personal autorizado, para mantener archivos e índice coherentes.

**P3: El navegador dice certificado no seguro, ¿puedo pulsar «continuar»?**  
R: No. Puede estar caducado, ser un impostor, dirección incorrecta o reloj equivocado. Deténgase, llame a IT y deje que lo corrijan correctamente.

**P4: ¿Por qué se bloquea una exportación científica?**  
R: Puede haber texto quemado en los píxeles (nombres/fechas dentro de la imagen) que la limpieza de etiquetas no garantiza eliminar; también puede fallar la validación de desidentificación o faltar espacio. No lo evite; siga el mensaje y contacte al administrador o revisor cualificado.

**P5: Falló la mitad de las tareas, ¿hay que reenviar todo?**  
R: Normalmente no. Pida al operador reintentar trabajos fallidos/pausados tras un C-ECHO exitoso al destino. Siga indicaciones de IT solo si los archivos de origen están dañados o el equipo falla.

**P6: ¿Por qué el administrador no puede asignarme el rol «Exportación científica» en Ajustes?**  
R: `research_exporter` es un rol dedicado de mayor privilegio que configura administración/implantación vía API tras aprobación. La página Ajustes estándar muestra los cuatro roles comunes (administrador, operador, solo lectura, auditor).

**P7: ¿Qué significa «destino de restauración no vacío 409»?**  
R: Es una salvaguarda para impedir que una copia sobrescriba una base que ya contiene datos. IT debe confirmar destino y plan antes de continuar; los usuarios normales no deben reintentar restauración forzada.

**P8: ¿Puedo instalar alguna herramienta en mi PC para «ayudar a arreglarlo»?**  
R: No instale software no aprobado ni cambie ajustes de Windows/firewall/confianza. Use el canal de soporte de IT.

---

## 9. Recordatorios de Seguridad y Cumplimiento (Leer con IT y Responsables del Servicio)

- **Minimización de datos:** use datos solo para fines clínicos o de investigación aprobados. Para pruebas y formación use datos sintéticos o desidentificados salvo autorización expresa.
- **Cuentas y tokens:** una persona, una cuenta; los tokens de API los emite administración para integraciones, se muestran una sola vez, se guardan de forma segura y se revocan de inmediato si se exponen.
- **La desidentificación no garantiza el 100 % de no reidentificación:** las exportaciones usan un perfil versionado y un validador, pero el texto quemado en píxeles y combinaciones raras aún requieren revisión humana y gobierno de datos.
- **Límite de cumplimiento:** el producto aporta controles técnicos, auditoría y desidentificación, pero no realiza promesas de certificación ni cumplimiento absoluto. Su organización sigue siendo responsable de privacidad, ética de investigación y normativa aplicable.
- **Conserve evidencia:** anote hora, texto exacto, capturas ocultando identidades e IDs. No borre registros ni cambie ajustes «para probar», para que IT diagnostique con precisión.

---

## 10. Contactos y Escalado (Rellenar y Publicar en el Servicio)

| Situación | Primer contacto | Teléfono/ticket | Contacto alternativo |
|---|---|---|---|
| Problemas de página/acceso | | | |
| Alerta roja de almacenamiento/disco | | | |
| Envío de equipo/PACS no recibe | | | |
| Incidente de certificado/seguridad | | | |
| Aprobación de exportación científica | | | |

**Escalado:** usuario → operador/administrador del servicio → operaciones IT → responsable de entrega del proyecto. Ante alerta roja de almacenamiento, incidente de seguridad o duda de integridad de datos, **llame por teléfono a IT**; no espere ni envíe solo un mensaje.

---

## 11. Figuras y Material Complementario

- [Manual de Funciones](Manual-de-Funciones.md): funciones completas, arquitectura, límites y glosario.
- [Manual de Instalación y Despliegue](Manual-de-Instalación-y-Despliegue.md): para IT/implantación — instalación, almacenamiento/capacidad, certificados, copias y actualizaciones.
- Recursos de figuras: `../assets/` (archivos SVG consultables sin conexión).
- Otros idiomas: `../zh-CN/使用手册.md`, `../en/User-Manual.md`.
