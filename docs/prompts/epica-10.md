# Prompt de arranque — Épica E10 Export a disco externo

Registro de cómo se especificó la épica E10. La lanzó el orquestador local como subagente `especificador`, en una rama `epica-10` creada desde `origin/master` con la Fase 0, E1–E9 y las resoluciones de preguntas abiertas hasta Q126 (PR #21) ya integradas. El usuario dio sus decisiones por adelantado en el propio prompt (entrevista del 2026-11-23) y pidió que la sesión no se detuviera a preguntar: lo que no estaba decidido y no era un detalle técnico menor se registró como pregunta abierta con la opción conservadora aplicada de forma provisional (**Q127** y **Q128**). La sesión pasó [ADR-0019](../adr/0019-export-disco-externo.md) a `Aceptado` (solo su línea de estado), creó [ADR-0040](../adr/0040-puerto-minimo-de-destinos-de-export-y-replica.md) (puerto mínimo de Destinos, complementa a ADR-0015), [ADR-0041](../adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md) (export en el PC con la Sesión del Dispositivo, que amplía las rutas de U1 de E6, como ADR-0039) y [ADR-0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) (volcado sin secretos y reconstrucción, que aplica Q28), el documento [replication.md](../modules/replication.md), las secciones «Ampliaciones de E10» de Storage, Identity, Authorization, Ingest, Backup, Notifications, Approvals, MCP, Settings, la PWA, el agente PC, `DeviceCloud.Client` y el protocolo, y los issues 0349–0397 (0398 salió de la revisión del PR #22). La implementación la hace el usuario en local con [implementacion-local-e10.md](implementacion-local-e10.md).

## Decisiones del usuario (2026-11-23)

| # | Tema | Decisión |
|---|---|---|
| 1 | Quién exporta | **Superadmin**: registra y lanza el export a discos conectados al servidor y el export de servidor completo con volcado. **Usuario dueño de un Dispositivo PC**: registra y lanza el export a un disco conectado a su PC, solo de Espacios, carpetas o ficheros sobre los que tiene `read` en todo lo exportado (con el filtrado de E3/E5; lo que no puede leer no se exporta ni se revela). Los admins no tienen un permiso especial de export. Las bases de superadmin solo aplican en una Sesión `Pwa` (ADR-0025) |
| 2 | Export en el PC | Disco y alcance se configuran **desde la PWA**. El agente PC solo **ejecuta**: detecta el marcador, consulta la configuración y descarga mediante **endpoints propios para la Sesión `Device`** (la API REST sigue cerrada a esa Sesión, U1 de E6). Amplía E6 y el protocolo de forma aditiva. Desde el PC no hay volcado |
| 3 | Q28, claves en el volcado | El volcado **excluye** las claves de OpenIddict y el anillo de Data Protection; al restaurar se **regeneran** (Sesiones, refresh tokens y Tokens inválidos; Dispositivos que se revinculan; secretos de canales y Web Push que se reintroducen; cursores inválidos). En el disco no queda ningún secreto. El agente revisa el resto de tablas con secretos y decide cada una |
| 4 | Restauración | E10 especifica y **prueba** la reconstrucción de un servidor desde un export completo con volcado. El import de exports parciales con historial pasa a Migration (MVP+1) |
| 5 | Borrados | Lo borrado en el servidor y las Versiones purgadas van a `.devicecloud/trash/` y se purgan del disco a los **30 días**, configurable por disco |
| 6 | GC | Sin retención: `LocalDisk` **no** implementa `IBlobHoldProvider` |
| 7 | Verificación | Por defecto, el **1 % de lo escrito (mínimo 100 ficheros)**; la completa, a mano o configurada por disco |
| 8 | MCP | Tools para **consultar** y **lanzar** el export de un disco registrado y conectado, con las reglas de alcance de E8; registrar discos o cambiar alcance o perfil, por `configure_replication` con aprobación. Decidir si registrar un disco con volcado es sensible |
| 9 | Cifrado | Solo en claro en E10; la PWA avisa y la guía recomienda cifrar el volumen. Modo cifrado en E11 |
| 10 | Puerto | Puerto mínimo para `LocalDisk` y el S3 de E11 en un ADR nuevo (0040) que complementa a ADR-0015 |
| 11 | Avisos | Export fallido o con errores, export programado atrasado y disco casi lleno; el éxito solo en el centro de avisos y en el informe. Errores del export en el panel de salud |
| 12 | Implementación local | Sí, con la parte del disco en el servidor condicionada a S4 |
| 13 | ADR-0019 | Pasa a `Aceptado` (solo su línea de estado) |

## Revisión del PR #22 (2026-11-23)

Decisiones del usuario:
- **U1** (resuelve Q127): los hashes de contraseña (`UserCredential`, todos los `Kind`) se **excluyen** del volcado; tras reconstruir, el superadmin entra con `identity recover` y emite Invitaciones `PasswordReset` al resto.
- **U2** (resuelve Q128): MCP con las **reglas de E8**. Un Destino del servidor de alcance parcial se ve y se lanza si la credencial es de un superadmin y todas sus raíces están en su alcance y son legibles sin bases privilegiadas; el de servidor completo, nunca. `configure_replication` también vale para Destinos del servidor (se ejecuta al aprobar, en la Sesión `Pwa` del superadmin) y, si añade el volcado, exige la reautenticación `export_dump`.
- **U3** (S4): identidad de reserva (tipo y tamaño) como riesgo residual mientras no haya `fsUuid`; sin disparo «al conectar» en esos Destinos del servidor; 0008 probará montar `/dev/disk/by-uuid` en solo lectura.

Correcciones aplicadas por la sesión:
- restauración reanudable con progreso;
- *override* más estrecho que no toca lo de fuera;
- Destinos `Disabled(server_restored)` tras restaurar;
- volcado confirmado aunque falten Blobs (`missingBlobs`) y `dumpStaleSince` en el panel de salud;
- estado `RegisteredElsewhere`, carpeta ajena renombrada y nombres de Destinos ajenos ocultos;
- limitador único para toda la instancia;
- inventarios borrados al terminar, cupos por usuario, por Destino y por Dispositivo;
- catálogo de secretos por columna, con test de claves foráneas;
- 0372 dividido en 0372 y **0398**, sin renumerar;
- correcciones menores: purga única de la papelera del disco, `owner_deactivated` solo en el PC, límites del volcado con `dump_timeout`, códigos completos, `Denied(UserInactive)`, raíces «sin acceso», `file_too_large_for_fs`, clave de caché por modo, `--new-instance-id`.

## Cómo se aplicaron (resumen)

- Vocabulario: se reutilizan Destino (de ADR-0015) y Ejecución; se añaden al glosario **Destino de export**, **Marcador**, **Perfil de export**, **Ejecución de export**, **Inventario**, **Manifiesto del export**, **Papelera del disco** y **Volcado**.
- Decisión 1 y 2 → ADR-0041: endpoints `/api/replication/device/*`, inventario por Ejecución filtrado por `read`/`history` como el usuario **sin bases privilegiadas** (consulta nueva de Authorization) y reautorización en cada descarga; `IAuthorizationService` e `IDeviceReachContributor` no cambian.
- Decisión 3 → ADR-0042: catálogo de exclusiones por módulo y por columna, con tests que fallan si aparece un secreto o una clave foránea sin clasificar; los hashes de contraseña, excluidos (Q127, U1).
- Decisión 8 → MCP con las reglas de E8 (Q128, U2); registrar con volcado (solo en el servidor, nunca por MCP) pide la contraseña con un propósito nuevo de la reautenticación de ADR-0037 (`export_dump`).
- Tabla de riesgos y casos límite en [replication.md §14](../modules/replication.md#14-riesgos-y-casos-límite).

## Prompt (resumen del encargo)

Especificar **solo la épica E10 «Export a disco externo»** de Device Cloud: documentación, issues y ADRs nuevos, sin código de negocio, con las decisiones de la tabla aplicadas tal cual y lo que ya fijan los ADR (formato `DeviceCloud-Export/`, alcance y Versiones, volcado solo con servidor completo, perfil por defecto sobrescribible, disparo manual, al conectar o programado, incremental por hash, `/media` con `rslave`, nombres codificados y registrados, recomendaciones de formato). Pensar y especificar la consistencia del export, la desconexión y la reanudación, el disco lleno, dos exports a la vez, el marcador falsificado, el *path traversal* en `/media`, la pérdida de `read`, el Dispositivo revocado, los nombres y rutas de Windows, Unicode, el DoS frente a los backups, la auditoría, la versión de `pg_dump` y la del manifiesto. Entregables: `replication.md`, ampliaciones de los módulos afectados, ADR-0040 (y más solo si hace falta, justificándolo), issues desde el 0349 con la plantilla (S o M, dependencias solo hacia atrás, ADRs), este registro, el prompt de implementación local, el handoff (Q28 y Q29 resueltas; preguntas nuevas desde la Q127), la hoja de ruta y los índices. Verificación con scripts propios (enlaces y anclas, secciones, tamaños, dependencias, tabla de issues, cierres de fase, `docs/adr`, tabla del handoff, palabra prohibida), commits en Conventional Commits, push de `epica-10` y PR contra `master` sin merge.
