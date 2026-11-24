# 01 — Glosario

Vocabulario del dominio. El agente especificador debe usar estos términos de forma consistente en código, documentación e issues (lenguaje ubicuo).

## Dominio

| Término | Definición |
|---|---|
| **Servidor** | Instancia de Device Cloud desplegada en el portátil NAS. Fuente de verdad de metadatos y blobs. |
| **Espacio** (*Space*) | Raíz lógica del árbol que ve el usuario. Unidad de cuota, política de retención, papelera, réplica y permisos base. Físicamente todos los Espacios comparten el mismo almacén de Blobs, en un único contenedor del motor. |
| **Nodo** (*Node*) | Elemento del árbol: `Folder`, `File` o `DeviceRoot`. Tiene padre, nombre y ACL opcional. |
| **DeviceRoot** | Nodo carpeta que representa un dispositivo registrado dentro de un espacio (p. ej. `/Familia/Móvil de Diego`). Los jobs de ese dispositivo escriben bajo él. |
| **Versión** (*FileVersion*) | Estado inmutable de un `File` en un momento: referencia a un blob + tamaño, fecha de modificación en origen, autor (usuario/dispositivo/token) y fecha de subida. |
| **Versión actual** | La versión más reciente no borrada de un fichero. |
| **Blob** | Contenido binario almacenado en el motor S3, identificado por su hash SHA-256. Inmutable. Varios ficheros/versiones pueden apuntar al mismo blob. |
| **Contenedor del motor** | Contenedor físico del almacén de Blobs propio dentro del motor S3 (SeaweedFS o RustFS): uno solo por instalación (`devicecloud-blobs`), con claves `blobs/{hash[0..2]}/{hash[2..4]}/{hash}`. No es un Espacio y el usuario no lo ve. En la configuración del adaptador S3, `S3.Bucket` (identificador de código; en prosa no se usa otro nombre). No confundir con el Contenedor del proveedor de la réplica. Ver [storage.md](../modules/storage.md) y [ADR-0005](../adr/0005-motor-s3-puerto-blobstore.md). |
| **CAS** (*Content-Addressable Storage*) | Almacenamiento direccionado por contenido: la clave del objeto es el hash de su contenido. Da deduplicación gratis y hace trivial saber si algo ya está subido. |
| **Papelera** (*Trash*) | Estado de un nodo borrado lógicamente. Se purga tras la caducidad configurada en el espacio. Equivale al *delete marker* de S3. |
| **Política de retención** | Reglas por espacio: nº máximo de versiones no actuales y/o días que se conservan; días en papelera. |
| **GC de blobs** | Proceso que borra del motor S3 los blobs que ya no referencia ninguna versión (tras purgas de retención o papelera). |
| **Dispositivo** (*Device*) | Móvil o PC registrado, con identidad propia (credencial de dispositivo) ligada a un usuario. |
| **Job de backup** | Configuración en un dispositivo: orígenes (carpetas/rutas/ficheros), destino (nodo), programación, filtros, política de borrado en origen. |
| **Ejecución** (*Run*) | Una pasada de un job: escaneo, diferencias, subidas, resultado y estadísticas. |
| **Índice local** | Base de datos en el dispositivo (SQLite, en el agente PC y en el motor de la app Android) con `ruta → tamaño, mtime, hash, versión remota`. Permite el prefiltro rápido del incremental y se reconcilia con el servidor. Ver [agente-pc.md](../modules/agente-pc.md) y [app-android.md](../modules/app-android.md). |
| **Manifiesto** | Lista de `(ruta relativa, tamaño, mtime, hash)` que el agente envía al servidor para que éste diga qué falta. |
| **Origen** (*Source*) | Carpeta, ruta o fichero del dispositivo que copia un job. Tiene un nombre que es una carpeta bajo el `DeviceRoot`: sus ficheros van a `DeviceRoot/<Origen>/<ruta relativa>`. Ver [backup.md](../modules/backup.md#términos-del-módulo). |
| **Pauta** (*Schedule*) | Cuándo ejecuta el agente un job: intervalo o cron simple, con las restricciones «solo Wi-Fi» y «solo cargando». La guarda el servidor y la aplica el agente. |
| **Plan** | Conjunto de entradas de manifiesto (ficheros y borrados) de una ejecución, enviado por **lotes** de hasta 1000 entradas con un `batchId` y cerrado explícitamente por el agente. |
| **Reserva de cuota** | Bytes apartados en los contadores de uso del espacio y del usuario al cerrar el plan de una ejecución, hasta que se crea cada versión o la ejecución termina o caduca. Ver [storage.md](../modules/storage.md#27-reservas-de-cuota-e4). |
| **Subida** (*Upload*) | Transferencia con tus de los bytes de una entrada `upload` del plan, identificada por un `uploadId`. Pasa por el **staging** (fichero temporal en el disco del servidor) hasta que se verifica su hash. Ver [ingest.md](../modules/ingest.md#términos-del-módulo). |
| **Subida interactiva** | Subida de un fichero desde la PWA por tus a través de Ingest, autorizada por Storage con `write` sobre la carpeta destino y sin reserva de cuota. Ver [ADR-0028](../adr/0028-subida-interactiva-desde-la-pwa-por-tus.md) e [ingest.md](../modules/ingest.md#12-subida-interactiva-desde-la-pwa-e5). |
| **Ticket de descarga** | Identificador aleatorio de un solo propósito con el que el navegador lee un contenido (una Versión o un ZIP preparado) sin la cabecera `Authorization`, ligado a una Sesión y de vida corta. No es un Token. Ver [storage.md](../modules/storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga). |
| **Ajuste de negocio** | Valor global o por defecto (cuotas por defecto, papelera, retención, umbrales, límites) que el superadmin edita desde la PWA y se guarda en la base de datos; la configuración solo lo siembra. Ver [settings.md](../modules/settings.md) y [ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md). |
| **Borrado masivo pendiente** | Borrados de una ejecución que superan el umbral (más de 100 ficheros, o más del 20 % de un origen que tenga al menos 50 ficheros, [Q75](04-handoff-especificador.md#preguntas-abiertas)) y esperan la confirmación del usuario. Las tres cifras son configurables. |
| **Job atrasado** | Job activo sin ejecución correcta durante varias veces su intervalo; el servidor lo detecta y avisa, pero no dispara nada. |
| **Aviso** (*Notice*) | Mensaje mínimo para un usuario sobre algo que ha pasado (tipo, gravedad, título, resumen y enlace profundo a la PWA), sin nombres de ficheros ni rutas. Ver [notifications.md](../modules/notifications.md#términos-del-módulo). |
| **Tipo de aviso** | Clave estable del catálogo de avisos (`backup.run_failed`, `approval.pending`…) con sus destinatarios, su gravedad, su plantilla y su preferencia por defecto. Ver [notifications.md §2](../modules/notifications.md#2-catálogo-de-tipos-de-aviso). |
| **Aviso del sistema** | Aviso sobre la instancia (disco del almacén o del staging, mantenimiento fallido, Jobs atrasados de cualquiera) que solo reciben los superadmins, sin datos ajenos. |
| **Entrega** (*Delivery*) | Envío de un aviso por un canal de avisos, con sus intentos y su estado en la cola de la base de datos. |
| **Canal de avisos** | Destino de un usuario por el que salen sus avisos: Web Push de un navegador, el canal Android de un Dispositivo o un webhook (ntfy o JSON firmado con HMAC). Ver [ADR-0038](../adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md). |
| **Centro de avisos** | Lista de avisos de un usuario en la PWA, con contador de no leídas e historial de 30 días. |
| **Lista permitida** | Direcciones privadas, CGNAT, ULA o de *loopback* (CIDR y puertos) a las que el superadmin deja conectar a un destino saliente, que de otro modo solo puede ser `https` público. Hay una para los webhooks de avisos ([ADR-0038](../adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md)) y otra propia de la réplica para un S3 de la red de casa ([ADR-0044](../adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md)). Nunca incluye la base de datos ni el motor de Blobs del despliegue. |
| **Destino de réplica** | Configuración de una nube externa (S3, Drive, OneDrive…) a la que se replica un espacio o carpeta de forma programada. En E11, un Destino de tipo `S3`: un prefijo dentro de un contenedor del proveedor, cifrado con su clave maestra. Ver [replication.md §18](../modules/replication.md#18-ampliaciones-de-e11-réplica-a-s3). |
| **Contenedor del proveedor** | Recurso de un servicio compatible con S3 que agrupa los objetos y que el usuario crea en su proveedor. Término técnico del proveedor, no un Espacio. En el código, `ContainerName`. |
| **Vínculo de réplica** | Qué se replica a un Destino de réplica y cuándo: una raíz (Espacio, carpeta o servidor completo), un modo (solo la Versión actual o también las anteriores) y una pauta (diaria por defecto). En el código, `ReplicationBinding`. |
| **Ejecución de réplica** | Una pasada de un vínculo a su Destino: inventario, subida cifrada incremental, papelera remota, metadatos, verificación y confirmación. En el código, `ExportRun` con `Kind = Replicate`. |
| **Estado de réplica** | Lo que el servidor sabe que hay en el proveedor (objetos, Nodos, Versiones, confirmaciones), en tablas del esquema `replication`; se corrige reconciliando con el proveedor. En el código, `ReplicaState` (tablas `Replica*`). |
| **Papelera remota** | Marca de lo borrado, purgado, sustituido o fuera de alcance en una réplica; sus objetos se borran del proveedor al vencer (30 días por defecto, por Destino). |
| **Retención de Blobs** | Anotación de Replication que impide al GC borrar un Blob purgado en el servidor antes de llegar a un Destino de réplica activo, durante 14 días como mucho y con tope por Destino. |
| **Clave maestra del Destino** | Clave aleatoria de 256 bits de un Destino de réplica de la que se derivan sus claves de cifrado y de nombres. Ver [ADR-0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md). |
| **Conexión en solo lectura** | Modo de un Destino de réplica conectado a una réplica existente sin tomar el relevo: no escribe nada en el proveedor ni tiene Ejecuciones; sirve para explorar, restaurar Nodos y hacer simulacros de recuperación. |
| **Relevo** | Paso de una réplica de un servidor a otro al conectarla o reconectarla: el marcador recibe un identificador de registro nuevo y las confirmaciones del servidor anterior dejan de aceptarse. |
| **Kit de recuperación de la réplica** | Texto y QR con la clave maestra y los datos de un Destino de réplica, que se entrega una sola vez al superadmin. No confundir con el `recovery-kit.txt` del export a disco, que no lleva secretos. |
| **Destino de export** | Disco externo registrado como Destino de tipo `LocalDisk`, conectado al servidor o a un PC con el agente, que se reconoce por su marcador. En el código, `ReplicationTarget`. Ver [replication.md](../modules/replication.md#términos-del-módulo) y [ADR-0019](../adr/0019-export-disco-externo.md). |
| **Marcador** | Fichero `DeviceCloud-Export/.devicecloud-target.json` que escribe el registro de un Destino de export y que lo identifica al volver a conectar el disco. Sin secretos. |
| **Perfil de export** | Alcance (servidor completo, Espacios o una selección de carpetas y ficheros), Versiones (solo la actual o también las anteriores) y volcado de la base de datos de un Destino de export; cada ejecución manual lo puede sobrescribir. |
| **Ejecución de export** | Una pasada de export a un Destino: inventario, copia incremental, papelera del disco, verificación e informe. En el código, `ExportRun`. |
| **Inventario** | Lista de carpetas, ficheros y Versiones de una Ejecución de export, tomada de una instantánea al empezar; es lo único que esa Ejecución puede copiar. |
| **Manifiesto del export** | `.devicecloud/manifest.sqlite` del disco: lo que hay en él (ficheros, Versiones, hashes, nombres codificados, papelera) y sus Ejecuciones. No confundir con el Manifiesto del protocolo de backup. |
| **Papelera del disco** | `.devicecloud/trash/` del disco: ficheros borrados en el servidor, sustituidos o fuera de alcance y Versiones purgadas, hasta su purga (30 días por defecto). |
| **Volcado** | Copia de la base de datos (`db-dump/`) que solo lleva el export de servidor completo, sin las tablas con secretos. Permite reconstruir un servidor. Ver [ADR-0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md). |
| **Import/Export** | Operación puntual de migración desde/hacia otra nube o un fichero de exportación (Takeout, export de Apple). |

## Identidad y permisos

| Término | Definición |
|---|---|
| **Principal** | Quién actúa: usuario, dispositivo o token (API key / token de IA). Todos se evalúan con el mismo motor de autorización. |
| **Rol global** | `superadmin`, `admin`, `user`. Determina capacidades fuera del árbol (gestión de usuarios, configuración). |
| **ACE** (*Access Control Entry*) | Entrada `(principal, acciones permitidas, acciones denegadas)` aplicada a un nodo. El principal de una ACE es un usuario o un grupo; dispositivos y tokens no tienen ACEs propias. |
| **ACL** | Conjunto de ACEs de un nodo. |
| **Herencia + override** | Los permisos efectivos de un nodo son los de su ancestro más cercano con ACE para ese principal; una ACE en un nodo hijo sobrescribe la heredada. |
| **Scope** | Restricción de un token: subconjunto de acciones y de nodos (subárbol) que puede usar. Los permisos efectivos de un token son la **intersección** de sus scopes con los permisos de su usuario propietario. |
| **Admin delegado** | Usuario con rol `admin` sobre un conjunto de espacios y usuarios asignados. Los espacios cuyo propietario es uno de sus usuarios asignados cuentan también como asignados ([ADR-0023](../adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md)). |
| **Token** | Credencial opaca de larga duración con scopes y caducidad obligatoria, de tipo API key o token de IA, que actúa en nombre de su usuario propietario. Detalle en [identity.md](../modules/identity.md#términos-del-módulo). |
| **Sesión** | Concesión de acceso de larga duración a un principal interactivo o a un dispositivo, materializada en una cadena de refresh tokens. Tipos: `Pwa`, `Device`, `OAuthClient`. Revocar una sesión invalida todos sus tokens. Ver [identity.md](../modules/identity.md#términos-del-módulo). |
| **Familia de refresh tokens** | Cadena de refresh tokens de una misma sesión producida por la rotación. Si se reutiliza un refresh token ya canjeado, se revoca la familia entera (y con ella la sesión). Ver [identity.md](../modules/identity.md#términos-del-módulo). |
| **Invitación** | Enlace de un solo uso, con caducidad, que permite a un usuario fijar su contraseña. Propósitos: `Activation` (alta) y `PasswordReset` (restablecimiento generado por un admin). Ver [identity.md](../modules/identity.md#términos-del-módulo). |
| **Código de vinculación** | Código corto de un solo uso que un usuario autenticado genera en la PWA y que un dispositivo canjea por su credencial. Un código de revinculación es el mismo código ligado a un dispositivo existente. Ver [identity.md](../modules/identity.md#términos-del-módulo). |
| **Cliente OAuth** | Aplicación registrada en el servidor de autorización: la PWA y el agente (de primera parte) o un cliente MCP de terceros (registro manual por el superadmin). Ver [identity.md](../modules/identity.md#términos-del-módulo). |
| **Concesión de cliente** (*ClientGrant*) | Alcance (Nodos y acciones, sin las sensibles) que un usuario da a un cliente OAuth de terceros en el consentimiento, como el de un Token de IA. Va ligada a sus Sesiones `OAuthClient` y se puede cambiar o revocar desde la PWA. Ver [identity.md](../modules/identity.md#151-concesión-de-cliente-q25) y [ADR-0035](../adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md). |
| **Solicitud de aprobación** (*ApprovalRequest*) | Petición persistente de una IA para una acción que solo puede hacer un humano (las sensibles, la gestión de Jobs o una destructiva sin MRTR). La aprueba o rechaza el dueño de la credencial en la PWA, caduca a la hora y se ejecuta con su identidad. El superadmin puede **rechazar** solicitudes ajenas como freno de emergencia, pero nunca aprobarlas ([Q113](04-handoff-especificador.md#preguntas-abiertas)). Ver [approvals.md](../modules/approvals.md) y [ADR-0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md). |
| **Operación aprobable** | Acción con nombre estable (`storage.trash_node`, `authorization.set_ace`…) que un módulo sabe validar, describir y ejecutar cuando se aprueba una solicitud de aprobación. Ver [approvals.md](../modules/approvals.md#términos-del-módulo). |
| **Conexión** (de IA) | Par (usuario, cliente OAuth) con una concesión de cliente vigente: lo que la PWA muestra en «Conexiones de IA» y la unidad de los límites de peticiones de una Sesión `OAuthClient`. No confundir con la Conexión en solo lectura de la réplica. Ver [mcp.md](../modules/mcp.md#términos). |
| **Prueba de reautenticación** | Valor aleatorio de un solo uso y de 5 minutos que Identity entrega tras volver a comprobar la contraseña del usuario de una Sesión `Pwa`, ligado a esa Sesión, a un propósito (`approval`, `export_dump`, `replica_key`) y a un objetivo. Ver [ADR-0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md) e [identity.md](../modules/identity.md). |
| **Token de confirmación** | Valor firmado, de un solo uso y de vida corta que liga una confirmación MRTR a una tool, a sus parámetros y a la credencial que la pide. No es un Token. Ver [approvals.md](../modules/approvals.md#66-token-de-confirmación-de-mrtr). |

### Acciones (permisos)

| Acción | Significado |
|---|---|
| `read` | Listar, ver metadatos, descargar la versión actual |
| `write` | Subir ficheros y crear carpetas |
| `delete` | Mandar a la papelera |
| `restore` | Restaurar versiones anteriores o elementos de la papelera |
| `move` | Mover y renombrar |
| `history` | Ver y descargar versiones anteriores |
| `share` | Gestionar la ACL del nodo |
| `admin` | Administrar el nodo (retención, réplica). Réplica: solo el superadmin (E11, decisión del usuario; [Q131](04-handoff-especificador.md#preguntas-abiertas)) |
| `backup.manage` | Crear y editar jobs de backup que apuntan al nodo |
| `token.issue` | Emitir tokens con scope limitado a ese nodo |

## Técnicos

| Término | Definición |
|---|---|
| **Hexagonal / Puertos y adaptadores** | El dominio y los casos de uso definen *puertos* (interfaces); la infraestructura los implementa como *adaptadores* (S3, PostgreSQL, OpenIddict, Drive…). El dominio no depende de ningún adaptador. |
| **Puerto de entrada** | Interfaz por la que se invoca la aplicación (casos de uso). Adaptadores de entrada: API REST, MCP, tus, jobs programados. |
| **Puerto de salida** | Interfaz que la aplicación usa para hablar con el exterior: `IBlobStore`, `IMetadataRepository`, `IReplicationTarget`… |
| **Monolito modular** | Una sola aplicación desplegable dividida en módulos con fronteras explícitas (proyectos separados, sin acceso a internals ajenos). |
| **MCP** | *Model Context Protocol*. Protocolo para que agentes de IA usen herramientas expuestas por un servidor. |
| **Streamable HTTP** | Transporte remoto de MCP sobre HTTP. Desde la especificación 2026-07-28 es sin estado. |
| **MRTR** | *Multi Round-Trip Requests*. Patrón de la spec 2026-07-28 con el que un servidor pide información al cliente a mitad de una llamada (sustituye a la elicitación con canal abierto). Lo usaremos para confirmaciones humanas. |
| **tus** | Protocolo abierto de subidas resumibles sobre HTTP. |
| **SAF** | *Storage Access Framework* de Android. El usuario concede acceso a una carpeta y la app guarda un permiso persistente sobre su URI. |
| **WorkManager** | API de Android para trabajo en segundo plano diferible y garantizado. |
| **UIDT** | *User-Initiated Data Transfer jobs* (Android 14+): trabajos de transferencia iniciados por el usuario, sin el límite diario de los servicios `dataSync`. |
| **Testcontainers** | Librería para levantar dependencias reales en contenedores desde los tests. |
| **DinD** | *Docker-in-Docker*: ejecutar Docker dentro de un contenedor de CI para que Testcontainers funcione. |
| **MADR** | *Markdown Any Decision Records*: formato de ADR usado en este repositorio. |
