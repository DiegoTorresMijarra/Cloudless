# Prompt de arranque — Épica E11 Réplica

Registro de cómo se especificó la épica E11. La lanzó el orquestador local como subagente `especificador`, en una rama `epica-11` creada desde `origin/master` con la Fase 0, E1–E10 (PR #22, commit 7458e61) y las resoluciones de preguntas abiertas hasta Q128 ya integradas. El usuario dio sus decisiones por adelantado en el propio prompt (entrevista del 2026-11-23) y pidió que la sesión no se detuviera a preguntar: lo que no estaba decidido y no era un detalle técnico menor se registró como pregunta abierta con la opción conservadora aplicada de forma provisional (**Q129–Q132**). La sesión:
- pasó [ADR-0014](../adr/0014-cifrado.md) y [ADR-0015](../adr/0015-replica-nube-externa.md) a `Aceptado` (solo su línea de estado);
- creó [ADR-0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md) (cifrado y custodia de la clave), [ADR-0044](../adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md) (réplica S3, estado en el servidor, papelera remota, retención en el GC, destinos salientes) y [ADR-0045](../adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md) (restauración y relevo);
- añadió la sección §18 de [replication.md](../modules/replication.md#18-ampliaciones-de-e11-réplica-a-s3) y las «Ampliaciones de E11» de Storage, Identity, Notifications, MCP, Approvals, la PWA, Settings y Backup;
- escribió los issues 0399–0441.

La implementación se hace en local con [implementacion-local-e11.md](implementacion-local-e11.md).

## Decisiones del usuario (2026-11-23)

| # | Tema | Decisión |
|---|---|---|
| 1 | Formato | En S3, **CAS** por hash más un **manifiesto o metadatos** (árbol, Versiones, ACL), sin árbol legible, como fija ADR-0040 para S3 |
| 2 | Cifrado | **Obligatorio** en toda réplica a la nube: `IContentCipher` (ADR-0014), AES-256-GCM por Blob, claves derivadas de una **clave maestra aleatoria del Destino**. La clave se entrega **una sola vez** al superadmin como **kit de recuperación** (texto y QR), con confirmación de que la ha guardado. En el servidor se guarda protegida. El volcado sin secretos de E10 excluye el anillo de Data Protection: la reconstrucción desde la nube pide el kit. También van cifrados los nombres, las rutas y los metadatos; el agente decide si las claves de objeto revelan algo y lo justifica |
| 3 | Volcado | Con alcance **servidor completo**, la réplica incluye el **volcado sin secretos** de ADR-0042, **cifrado**. Configurarlo exige reautenticación `export_dump` |
| 4 | GC | El S3 **implementa `IBlobHoldProvider`**: retiene los Blobs pendientes de un Destino S3 **activo** hasta **14 días** (propuesta local). Después se liberan, con aviso y entrada en el panel de salud. Un Destino deshabilitado no retiene nada |
| 5 | Borrados | **Papelera remota de 30 días**, configurable por Destino (propuesta local). Lo borrado o purgado en el servidor se marca en el manifiesto y los objetos se borran al vencer |
| 6 | Quién y MCP | **Solo el superadmin** (Sesión `Pwa`) crea Destinos S3 y vínculos por Espacio o carpeta desde la PWA. MCP con las **mismas reglas que E10** tras Q128: consultar y lanzar los de alcance parcial; nunca los de servidor completo; configurar solo por `configure_replication` con aprobación y reautenticación si añade el volcado |
| 7 | Pauta | **Pauta por vínculo** (intervalo o cron simple, **diaria por defecto**) y «ejecutar ahora». **Límite de ancho de banda** y **ventana horaria** opcionales por Destino. El `IExportThrottle` compartido de E10 evita degradar los backups |
| 8 | Restauración | **DR completo** desde la nube, reutilizando y ampliando el comando de reconstrucción de E10, con el kit. Además, **restaurar Nodos sueltos** desde la PWA a un Espacio, desde la réplica, con las reglas de autorización y cuota de restauración existentes |
| 9 | Proveedores | **Adaptador S3 genérico** con **perfiles documentados sin probar** para AWS, Backblaze B2, Wasabi y Cloudflare R2. Tests de contrato contra el **motor S3 local que elija el spike S1**, con Testcontainers; nunca contra un proveedor real. Política de destinos salientes de ADR-0038 para el endpoint (o excepción justificada) |
| 10 | Object Lock | **Opcional por Destino**, desactivado por defecto. Si el proveedor lo admite, la retención inmutable es igual a la papelera remota. El test de conexión comprueba si el proveedor lo admite |
| 11 | Avisos | Pasada **fallida o con errores**, réplica **atrasada**, **credenciales rechazadas** y **Blobs liberados** al vencer la retención. Los errores también van al panel de salud |
| 12 | Implementación local | Sí, con los tests de contrato del adaptador condicionados al motor que elija S1 (0001, 0002, pendientes) |
| 13 | UI | **UI genérica de Destinos por tipo de adaptador** (ADR-0015): alta, edición, test de conexión y estado. Drive, OneDrive y Rclone **fuera** de E11 |

Además, el encargo pedía no usar nunca la palabra inglesa con la que S3 llama a su contenedor de objetos: se usa **contenedor del proveedor** (añadido al glosario).

## Cómo se aplicaron (resumen)

- **Decisión 1** → ADR-0044 y [replication.md §18.7](../modules/replication.md#187-formato-remoto-versión-1): marcador en claro sin secretos, CAS `b/`, manifiesto en diario (`m/`) con instantáneas (`s/`), confirmaciones (`c/`) y volcado (`d/`), todo cifrado salvo el marcador.
- **Decisión 2** → ADR-0043:
  - AES-256-GCM por trozos de 1 MiB, con clave por objeto (HKDF y sal aleatoria) y el nombre del objeto como dato autenticado.
  - **Nombres de Blob con HMAC** del SHA-256: el hash en claro dejaría al proveedor confirmar si guardamos un fichero conocido y correlacionar réplicas.
  - Kit en Base32 de Crockford con suma de control y QR (biblioteca en **Q129**), entregado una vez tras reautenticarse con el propósito nuevo **`replica_key`**, y confirmado escribiendo el último grupo.
  - Clave y credenciales protegidas con Data Protection en una tabla excluida del volcado.
  - **Sin rotación de la clave en sitio** (Destino nuevo y baja del antiguo); credenciales rotables.
- **Decisión 3** → §18.10: el volcado se cifra y sube en flujo desde la misma instantánea, sin temporales.
- **Decisión 4** → ADR-0044, punto 6, y §18.12: solo se retiene lo que Storage purga antes de llegar al Destino, por Espacio, con topes de bytes y de Blobs por Destino; la Ejecución lo sube a la papelera remota. Storage gana `SpaceId` en `FileVersionPurged` y `FilterHeldAsync`.
- **Decisión 5 y 10** → §18.11: papelera remota marcada en el manifiesto y en el estado de réplica; Object Lock en modo `COMPLIANCE` con renovación, purga por versión.
- **Decisión 6** → §18.9 y §18.19: superadmin en Sesión `Pwa`; MCP con visibilidad por **vínculo** (la unidad de una Ejecución de réplica); `configure_replication` solo para vínculos de Destinos S3 existentes. Las credenciales y la clave nunca pasan por MCP. La acción `admin` sobre un Nodo no configura su réplica: **Q131**.
- **Decisión 7** → §18.13: pauta por vínculo, «ejecutar ahora», ventana con parada limpia (`window_closed`), limitador de subida por Destino y el `IExportThrottle` de E10 para la lectura.
- **Decisión 8** → ADR-0045 y §18.16:
  - `restore-from-replica` sobre la tubería de E10 con dos orígenes;
  - «conectar una réplica existente» para servidores nuevos;
  - reconexión tras restaurar con una Ejecución manual obligatoria;
  - relevo por el identificador de registro del marcador;
  - restauración de Nodos sueltos desde la PWA (solo el superadmin: **Q132**).
- **Decisión 9** → §18.17 y §18.22: la política de ADR-0038 se extrae a una biblioteca común (`DeviceCloud.OutboundHttp`) con una lista permitida propia de la réplica; un S3 de casa es legítimo con una entrada en la lista; los servicios del despliegue (incluido el motor de Blobs propio), nunca; solo `https` (**Q130**). Perfiles con valores por defecto «sin probar»; la suite corre contra el motor de S1 (0411).
- **Decisión 11** → [notifications.md §18](../modules/notifications.md#18-ampliaciones-de-e11): `replica.run_failed`, `replica.overdue`, `replica.credentials_rejected` y `replica.blobs_released`, a los superadmins.
- **Decisión 13** → descriptor por tipo de adaptador y formulario genérico ([pwa.md §19](../modules/pwa.md#19-ampliaciones-de-e11)).
- Riesgos y casos límite en [replication.md §18.23](../modules/replication.md#1823-riesgos-y-casos-límite).

## Prompt (resumen del encargo)

Especificar **solo la épica E11 «Réplica»** de Device Cloud: documentación, issues y ADRs nuevos, sin código de negocio, con las decisiones de la tabla aplicadas tal cual. Pensar y especificar:
- `ReplicaState` en el servidor y su coherencia con el proveedor;
- la sesión exclusiva con un bloqueo en la base de datos;
- multiparte y reanudación;
- idempotencia, reintentos y espera ante 429/503;
- costes de `LIST`/`HEAD`;
- coherencia del volcado con los Blobs;
- rotación de credenciales y de la clave maestra, y la clave perdida;
- el kit como secreto;
- credenciales fuera del volcado;
- Destino deshabilitado o borrado;
- Object Lock frente a la papelera y la purga;
- DoS sobre la retención y el disco;
- los efectos de `server_restored`.

Entregables:
- §18 de `replication.md` y «Ampliaciones de E11» en los módulos afectados;
- ADRs desde el 0043;
- issues desde el 0399 (S o M, dependencias solo hacia atrás, con ADRs);
- este registro y el prompt de implementación local;
- en el handoff, las preguntas nuevas desde la Q129;
- la hoja de ruta y los índices.

Verificación con scripts propios: enlaces y anclas, secciones, tamaños, dependencias, tabla de issues, cierres de fase, `docs/adr`, tabla del handoff y la palabra prohibida. Commits en Conventional Commits, push de `epica-11` y PR contra `master` sin merge.
