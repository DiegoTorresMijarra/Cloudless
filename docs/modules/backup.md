# Módulo Backup

Épica: **E4 Ingesta y protocolo de backup** · ADRs: [0002](../adr/0002-monolito-modular-hexagonal.md), [0004](../adr/0004-versionado-en-dominio-cas.md), [0006](../adr/0006-persistencia-metadatos-postgresql.md), [0007](../adr/0007-modelo-autorizacion-arbol-acl.md), [0010](../adr/0010-agente-android-capacitor.md), [0011](../adr/0011-agente-pc-worker-service.md) (sustituido por [0031](../adr/0031-agente-pc-como-proceso-del-usuario.md)), [0012](../adr/0012-protocolo-subida-tus.md), [0013](../adr/0013-motor-backup-incremental.md), [0017](../adr/0017-estrategia-testing.md), [0018](../adr/0018-exposicion-red.md), [0020](../adr/0020-notificaciones.md), [0021](../adr/0021-politica-de-versionado-por-espacio-con-override.md), [0022](../adr/0022-once-modulos-con-notifications-y-settings.md), [0023](../adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md) · Issues: [04-ingesta-backup](../../issues/README.md#e4-ingesta-y-protocolo-de-backup-04-ingesta-backup) · Documentos hermanos: [ingest.md](ingest.md) (subidas tus y staging) y [protocolo-backup.md](protocolo-backup.md) (contrato con los agentes, versionado)

> Este documento es el contrato del módulo Backup para la épica E4. Las decisiones del usuario para E4 (2026-11-04) se aplican tal cual. Las que no salen de los ADRs ni de esas decisiones están marcadas como **(decisión local)** o **propuesta local** (cifras a confirmar) y se listan en el PR. Las dudas abiertas enlazan a la tabla de [04-handoff-especificador.md](../research/04-handoff-especificador.md#preguntas-abiertas).

## 1. Responsabilidad y límites

**Backup** sabe *qué* tiene que copiar cada Dispositivo y *cómo fue* cada copia. Gestiona:
- Los **Jobs de backup**: orígenes, destino, filtros, `DeleteMode` y **pauta** (intervalo o cron simple, con las restricciones «solo Wi-Fi» y «solo cargando»). El servidor **no dispara nada**: el agente ejecuta la pauta. La PWA puede pedir «ejecutar ahora» y el agente lo recoge en su siguiente consulta periódica.
- Las **Ejecuciones** (`BackupRun`): apertura, reanudación, estados, informe y cierre.
- El **plan** de cada Ejecución: los lotes de manifiesto, la clasificación de cada entrada (`unchanged`, `link`, `upload`), el cierre del plan con **reserva de cuota** y la creación de las Versiones de `link`.
- La **propagación de borrados** (`DeleteMode = propagate`) y la retención de los **borrados masivos** hasta que el usuario los confirma.
- La **última conexión** operativa del agente al protocolo (Q18: lo operativo del Dispositivo vive en Backup).
- La detección de **Jobs atrasados** y las Ejecuciones **abandonadas**.
- Los eventos para Notifications (E9) y su parte de la auditoría.

**No** hace (y dónde se hace):

| Fuera de Backup | Dónde |
|---|---|
| Sesiones tus, staging, verificación del hash recalculado y alta de la Versión de una subida | Ingest, E4 ([ingest.md](ingest.md)). Backup le entrega una **entrada de manifiesto autorizada** (`UploadGrant`); Ingest no conoce los Jobs ni las Ejecuciones |
| Árbol, Versiones, Blobs, cuotas y su reserva, papelera y GC | Storage, E2, a través de `IStorageIngestion`, `IStorageQueries` e `IDeviceRootProvisioning`. E4 amplía su contrato (§12.1, issues 0100–0103) |
| Credencial y estado del Dispositivo (vinculación, revocación, `relink_required`) | Identity, E1 ([Q18](../research/05-preguntas-resueltas.md#q18)) |
| Evaluación de permisos sobre Nodos | Authorization, E3 (`IAuthorizationService`) |
| Pantallas de Jobs, Ejecuciones y confirmación de borrados masivos | E5. E4 deja la API. **Especificado en E5**: [pwa.md](pwa.md); lo que E5 añade al servidor está en §14 |
| Motor de backup del agente (escaneo, índice local, hash en el Dispositivo, cliente tus) y `DeviceCloud.Client` | E6 (PC) y E7 (Android). E4 fija el protocolo en [protocolo-backup.md](protocolo-backup.md) y los DTOs en `Shared/DeviceCloud.Contracts` |
| Envío de avisos | Notifications, E9 (consume los eventos de §8.1) |
| Tools MCP sobre Jobs | E8 (si se especifican) |

### Términos del módulo

Se usan los términos del [glosario](../research/01-glosario.md) (Job de backup, Ejecución, Manifiesto, Índice local, Dispositivo, DeviceRoot, Versión, Blob, Papelera). Además, en este módulo (añadidos al glosario en E4):

| Término | Definición |
|---|---|
| **Origen** (*Source*) | Carpeta, ruta o fichero del Dispositivo que un Job copia. Tiene un **nombre** que es una carpeta bajo el `DeviceRoot` del Job: un fichero del origen va a `DeviceRoot/<Origen>/<ruta relativa>` |
| **Pauta** (*Schedule*) | Cuándo ejecuta el agente un Job: intervalo o cron simple, más las restricciones «solo Wi-Fi» y «solo cargando». La guarda el servidor y la aplica el agente |
| **Plan** | Conjunto de entradas de manifiesto (ficheros y borrados) de una Ejecución. Se envía por lotes y se **cierra** cuando el agente ha enviado todos |
| **Lote de manifiesto** (*batch*) | Hasta 1000 entradas con un `batchId` elegido por el agente. Reenviar el mismo lote devuelve la misma respuesta |
| **Entrada** | Una línea del plan: un fichero (`source`, `path`, `size`, `mtime`, `sha256`) o un borrado (`source`, `path`) |
| **Reserva de cuota** | Bytes apartados en los contadores de uso del Espacio y del usuario al cerrar el plan, para que las Versiones de la Ejecución quepan. Vive en Storage ([storage.md §2.7](storage.md#27-reservas-de-cuota-e4)) |
| **Borrado masivo pendiente** | Conjunto de borrados de una Ejecución que supera el umbral (§2.6) y espera la confirmación del usuario en la PWA |
| **Job atrasado** | Job activo sin Ejecución correcta durante `OverdueFactor` veces su intervalo nominal (§6.12) |

## 2. Modelo de datos

Esquema PostgreSQL `backup` (ADR-0006, migraciones propias). Fechas en UTC (`timestamptz`); identificadores `uuid` v7 generados en la aplicación, salvo `UploadId`, que es aleatorio (ver [ingest.md §2.1](ingest.md#21-tablas)). Los identificadores de Dispositivo, usuario, Espacio y Nodo son los de Identity y Storage **sin clave foránea entre esquemas** (mismo criterio que Storage y Authorization) **(decisión local)**.

### 2.1 Tablas

```
BackupJob(Id, DeviceId, OwnerUserId, Name, NormalizedName,
          SpaceId, TargetFolderNodeId, DeviceRootNodeId,
          ScheduleKind{Interval|Cron}, IntervalMinutes?, CronExpression?, TimeZoneId,
          WifiOnly, ChargingOnly, DeleteMode{Keep|Propagate}, Filters jsonb, Enabled,
          RunRequestedAt?, Revision, LastSuccessfulRunAt?, OverdueSince?,
          CreatedAt, CreatedByUserId, UpdatedAt, UpdatedByUserId, DeletedAt?, RowVersion)
     -- único (DeviceId, NormalizedName) entre los no borrados
     -- TargetFolderNodeId: la carpeta que eligió el usuario; DeviceRootNodeId: el DeviceRoot real (§2.2)
     -- Revision: +1 en cada cambio; el agente la usa para saber si su copia está al día

JobSource(JobId, Position, Name, NormalizedName, ClientPath, DeviceId, DeviceRootNodeId, Filters jsonb?)
     -- PK (JobId, Position); único (JobId, NormalizedName)
     -- único (DeviceRootNodeId, NormalizedName) entre los Jobs no borrados del mismo Dispositivo (§2.2)
     -- ClientPath: ruta o URI del Dispositivo (opaca para el servidor; nunca se audita)

DeviceBackupState(DeviceId PK, UserId, LastContactAt, LastProtocolVersion, UpdatedAt)

BackupRun(Id, JobId, DeviceId, UserId, SpaceId, DeviceRootNodeId, JobRevision, DeleteModeSnapshot,
          State{Planning|Uploading|Completed|CompletedWithErrors|Failed|Cancelled|Abandoned},
          PlanPhase{Open|Closing|Linking|Done}, Trigger{Scheduled|Manual}, ProtocolVersion,
          DeclaredBatchCount?, DeclaredEntryCount?, DeclaredDeletionCount?,
          QuotaReservationId?, ReservedBytes, LinkLeaseUntil?, UploadsActivatedAt?,
          MassDeletionDecision?{None|Applied|Pending}, PendingDeletionId?, SourceActiveFilesAtClose jsonb?,
          StartedAt, LastActivityAt, FinishedAt?, EndReason?, CleanupCompletedAt?, Stats jsonb, RowVersion)
     -- LastActivityAt: solo progreso real (lotes, cierre, replan, complete; Q82); las lecturas no cuentan
     -- MassDeletionDecision: la decisión de borrado masivo se toma una vez y se guarda (N13)
     -- SourceActiveFilesAtClose: File activos por origen al cerrar el plan, antes de los link (base del porcentaje, Q75)
     -- CleanupCompletedAt: fin de la limpieza tras un estado terminal (subidas canceladas, reserva liberada,
     --   evento y auditoría); la reconciliación recorre las terminales sin él (N8)
     -- único (JobId) donde State ∈ {Planning, Uploading} (índice parcial): una Ejecución activa por Job
     -- índice (DeviceId, StartedAt) para el límite diario; índice (State, LastActivityAt) para el abandono

BackupRunBatch(RunId, BatchId, RequestHash, EntryCount, DeletionCount, ReceivedAt, Response jsonb)
     -- PK (RunId, BatchId); RequestHash = SHA-256 del cuerpo canónico (§6.4)

BackupRunEntry(RunId, EntryId, Seq, BatchId, Kind{File|Deletion}, SourceName, RelativePath, NormalizedKey,
               Size?, SourceMTime?, Sha256?, Classification?{Unchanged|Link|Upload}, State, ErrorCode?,
               UploadId?, ReservedShareBytes, Attempts, NodeId?, VersionId?, UpdatedAt)
     -- PK (RunId, EntryId); único (RunId, NormalizedKey) entre las entradas aceptadas (índice parcial)
     -- NormalizedKey = NormalizedName(origen) + "/" + segmentos normalizados (NFC + mayúsculas, storage.md §2.3)

RunIssue(RunId, Seq, SourceName, RelativePath, Code, Severity{Error|Warning}, Detail?, At)
     -- como mucho RunIssueListMax (1000) por Ejecución; las demás solo suman en Stats

PendingDeletion(Id, JobId, RunId, DeviceId, UserId, State{Pending|Confirmed|Rejected|Expired|Superseded},
                FileCount, CreatedAt, ExpiresAt, DecidedAt?, DecidedByUserId?, RowVersion)
     -- único (JobId) donde State = Pending (índice parcial)
PendingDeletionItem(PendingDeletionId, Seq, NodeId, SourceName, RelativePath, Outcome?)

BackupMaintenanceRun(Id, Kind{AbandonRuns|ReconcileDevices|ReconcileReservations|DetectOverdue|PurgeRunEntries|ExpirePendingDeletions},
                     StartedAt, FinishedAt?, Status{Running|Succeeded|Failed}, Stats jsonb)
```

Correspondencia con la [arquitectura §3](../research/03-arquitectura-propuesta.md#3-modelo-de-datos-núcleo): `BackupJob(Id, DeviceId, TargetNodeId, Sources[], Schedule, Filters, DeleteMode, Enabled)` se desglosa en `TargetFolderNodeId` + `DeviceRootNodeId` + `SpaceId`, `JobSource` y las columnas de pauta; `BackupRun(Id, JobId, StartedAt, FinishedAt, Status, Stats)` añade el plan, la fase, la reserva y la actividad. `Device.LastSeenAt` sigue en Identity; `DeviceBackupState.LastContactAt` es la última conexión operativa (Q18) **(decisión local)**.

### 2.2 Reglas de los Jobs

| Regla | Dónde se comprueba |
|---|---|
| Un Job es de **un** Dispositivo y su propietario es el usuario del Dispositivo. Solo ese usuario lo crea, lo edita, lo borra, cancela sus Ejecuciones y confirma sus borrados masivos, en una **sesión interactiva** (`Pwa`, también la PWA empaquetada en el APK); el `superadmin` y el `admin` gestor solo leen (decisión del usuario en [Q74](../research/05-preguntas-resueltas.md#q74), resuelta). **Única excepción**: el `superadmin` puede cancelar cualquier Ejecución (§5.1, [Q82](../research/05-preguntas-resueltas.md#q82)) | `ManageJobs` |
| **Destino**: cualquier `Folder` o `DeviceRoot` activo donde el usuario tenga `backup.manage` (decisión del usuario), **y además `write`**, al crear o cambiar el destino, para que el Job no falle siempre al escribir (decisión del usuario en [Q73](../research/05-preguntas-resueltas.md#q73), resuelta). Puede estar en un Espacio compartido | `ManageJobs` + `IAuthorizationService` |
| Dentro del destino se crea o reutiliza el `DeviceRoot` de ese Dispositivo **en ese Espacio** con `IDeviceRootProvisioning.EnsureDeviceRootAsync` (storage.md §6.3; como mucho uno por Espacio y Dispositivo). Reutilizarlo es el caso **normal** en el Espacio personal (el `DeviceRoot` se crea al vincular, Q44); si el existente está fuera de la carpeta elegida, se reutiliza igual y la respuesta lo avisa (`deviceRootReused`, `deviceRootPath`) (decisión del usuario en [Q72](../research/05-preguntas-resueltas.md#q72), resuelta). Un `DeviceRoot` en la papelera → `409 device_root_in_trash` | `IDeviceRootProvisioning` |
| **Autorización con la semántica del Dispositivo** (revisión del PR #9, N5; confirmada por el usuario en Q72): además de lo anterior, al crear o cambiar el destino se autorizan `backup.manage` y `write` sobre el `DeviceRoot` resultante (nuevo o reutilizado) con un principal de **forma Dispositivo** (`Type = Device`, el `DeviceId` y su usuario, `SessionKind = Device`), que se evalúa como el Dispositivo al ejecutar: limitado a sus `DeviceRoot`, sin las bases `AdminAssignment` ni `Superadmin` (que solo valen en `Pwa`, ADR-0023 y [ADR-0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)) y sin acciones sensibles. Si falla, `403 node_action_denied`: el Job falla al crearse y no en cada Ejecución. La comprobación se hace **antes** de `EnsureDeviceRootAsync`, para no crear nada: si el Dispositivo ya tiene `DeviceRoot` en ese Espacio, con el principal de forma Dispositivo sobre él; si no, sobre la carpeta destino con la ACL del usuario **sin** las bases `AdminAssignment` ni `Superadmin` (un principal de usuario no interactivo, que authorization.md §5.1 evalúa como el usuario sin base de admin ni de superadmin; `backup.manage` y `write` no son acciones sensibles) **(decisión local, revisión del PR #9, R7)**. Tras crear el `DeviceRoot` se repite con el principal de forma Dispositivo; solo si la ACL cambia entre ambas comprobaciones (milisegundos) puede quedar un `DeviceRoot` vacío | `ManageJobs` + `IAuthorizationService` |
| Orígenes: de 1 a `MaxSourcesPerJob` (20, **propuesta local**). Nombre con las reglas de nombres de E2 (storage.md §2.3) y único (normalizado) dentro del Job y **entre todos los Jobs del mismo Dispositivo que escriben en el mismo `DeviceRoot`** (`409 source_name_taken`), para que dos Jobs no escriban en la misma carpeta **(decisión local)** | `JobSource` + índice único |
| Pauta `Interval`: `IntervalMinutes` entre `MinIntervalMinutes` (15, el mínimo de WorkManager, ADR-0010) y 43 200 (30 días) **(propuesta local)** | `Schedule` |
| Pauta `Cron`: cron simple de 5 campos (minuto, hora, día del mes, mes, día de la semana) con `*`, números, listas (`,`), rangos (`-`) y pasos (`*/n`); sin `L`, `W`, `#` ni segundos. Dos disparos consecutivos no pueden estar a menos de `MinIntervalMinutes` (`400 invalid_schedule`). `TimeZoneId` IANA obligatorio (el agente la aplica; el servidor la usa para el atraso). Analizador propio en `Backup.Domain`, sin dependencias nuevas **(decisión local)** | `Schedule` |
| Filtros (`Filters`): `include` y `exclude` (hasta 50 patrones glob de hasta 256 caracteres: `*`, `**`, `?`), `maxFileSizeBytes?` y `excludeHidden`. Los aplica el **agente**; el servidor solo valida la sintaxis (`400 invalid_filter`) y no filtra entradas **(decisión local)** | `JobFilters` |
| Como mucho `MaxJobsPerDevice` (20, **propuesta local**) Jobs no borrados por Dispositivo (`409 job_limit_reached`) | `ManageJobs` |
| Borrar un Job es lógico (`DeletedAt`): conserva sus Ejecuciones e informes. Si tiene una Ejecución activa, pasa a `Cancelled` (`EndReason = job_deleted`) | `ManageJobs` |
| Un Job de un Dispositivo `Revoked` no se puede crear ni editar (`409 device_not_active`); los existentes se conservan (inertes) | `ManageJobs` + `IIdentityQueries` |

**Por qué no hace falta `IDeviceReachContributor`** **(decisión local)**: authorization.md §3.3 prevé ese punto de extensión para que E4 añada «los destinos de sus Jobs» al alcance del Dispositivo (ADR-0007). Con la decisión del usuario, un fichero siempre va a `DeviceRoot/<Origen>/…`, y el `DeviceRoot` de cada destino es un `DeviceRoot` del propio Dispositivo, que `IStorageQueries.ListDeviceRootIdsAsync` ya devuelve en todos los Espacios. El alcance definido por ADR-0007 queda cubierto sin implementación; el punto de extensión se conserva sin implementaciones (§12.2).

### 2.3 Estados de la Ejecución

| Estado | Significado | Terminal |
|---|---|---|
| `Planning` | Recibe lotes (`PlanPhase = Open`); al cerrar el plan, reserva la cuota (`Closing`) y crea las Versiones de `link` y aplica los borrados (`Linking`) | No |
| `Uploading` | Plan cerrado y enlaces hechos; las subidas tus están activas | No |
| `Completed` | El agente la terminó y ninguna entrada acabó en error | Sí |
| `CompletedWithErrors` | El agente la terminó y alguna entrada acabó en error, se omitió o quedó sin subir | Sí |
| `Failed` | No se pudo hacer: cuota insuficiente al cerrar el plan, Dispositivo en `relink_required`, o el agente informó de un fallo | Sí |
| `Cancelled` | La canceló el agente, el propietario del Dispositivo o el `superadmin` (Q82), se borró el Job, se revocó el Dispositivo o se desactivó el usuario | Sí |
| `Abandoned` | Sin **progreso** durante `RunInactivityTimeout` (6 h, **propuesta local**), o abierta más de `MaxRunDuration` (7 días, decisión del usuario en [Q82](../research/05-preguntas-resueltas.md#q82), resuelta) | Sí |

**Catálogo cerrado de `EndReason`** (valores estables; es lo que muestran el informe, `BackupRunFailed` y los avisos de Notifications, que solo usan este catálogo):

| `EndReason` | Estado | Cuándo | Dónde se detalla |
|---|---|---|---|
| `quota_exceeded` | `Failed` | La reserva no cabe al cerrar el plan (`507`) | §6.5 |
| `space_deleting` | `Failed` | El Espacio de destino se está eliminando al cerrar el plan (`ReserveQuotaAsync` → `SpaceDeleting`) | §6.5 |
| `device_relink_required` | `Failed` | El Dispositivo no está `Active` o se revinculó tras empezar la Ejecución | §6.4, §6.11 |
| `agent_reported_failure` | `Failed` | El agente informó de un fallo propio (`cancel` con `failed: true`) | §6.9 |
| `user_stopped` | `Cancelled` | El usuario la paró: el agente envía `cancel` con `reason: "user_stopped"` ([protocolo-backup.md §4.11](protocolo-backup.md)) o el propietario la cancela desde la PWA (también `user_stopped`: valor elegido por el agente, ver la descripción del PR) | §5.1 |
| `cancelled_by_superadmin` | `Cancelled` | El superadmin cancela una Ejecución de un Dispositivo ajeno (Q82) | §5.1, §8.2 |
| `job_deleted` | `Cancelled` | Se borró el Job | §2.2 |
| `device_revoked` | `Cancelled` | `DeviceRevoked` | §6.11 |
| `user_deactivated` | `Cancelled` | `UserDeactivated` | §6.11 |
| `inactive` | `Abandoned` | Sin progreso durante `RunInactivityTimeout` | §6.12 |
| `max_duration` | `Abandoned` | Abierta más de `MaxRunDuration` | §6.12 |
| `reservation_released` | `Abandoned` | La reserva de cuota se liberó (vencida o por un administrador) y el cierre del plan ya no puede reservar | §6.5 |
| `server_restored` | `Abandoned` | Paso de reinicio tras reconstruir el servidor (ADR-0042) | §19 |

Transiciones (todas con la fila de la Ejecución bloqueada, `FOR UPDATE`, y comprobación del estado de partida):
- `Planning(Open)` → `Planning(Closing)` → `Planning(Linking)` → `Uploading` (§6.5, §6.6); `Planning(Closing)` → `Failed` (`quota_exceeded`).
- `Planning` o `Uploading` → `Cancelled` | `Abandoned` | `Failed` (`device_relink_required`, `agent_reported_failure`).
- `Uploading` → `Completed` | `CompletedWithErrors` (§6.9). Un `complete` en `Planning` responde `409 plan_not_finished`.
- Al llegar a un estado terminal, en este orden y fuera de la transacción de Backup (§6.14): cancelar las subidas de la Ejecución en Ingest, liberar la reserva de cuota en Storage **por titular** (`ReleaseQuotaReservationAsync(BackupRun, runId)`, sin depender de haber guardado el id), publicar el evento y auditar; al final, `CleanupCompletedAt`. Cancelar y liberar son idempotentes y la reconciliación (§6.12) los repite para toda Ejecución terminal sin `CleanupCompletedAt`. El evento y la auditoría son **como mucho una vez** (Q36, sin outbox): si el proceso cae entre el estado terminal y su publicación, se pierden y no se reintentan, para no duplicar avisos **(decisión local, revisión del PR #9, N8)**.

**Como mucho una Ejecución activa por Job** (decisión del usuario): abrir otra devuelve la existente para reanudarla (§6.3).

### 2.4 Plan, lotes y entradas

Decisiones del usuario: lotes de hasta 1000 entradas con `batchId`; reenviar un lote devuelve la misma respuesta; los lotes **solo clasifican**; el plan completo se cierra explícitamente.

- **Límites** (propuestas locales configurables; el lote de 1000 entradas es decisión del usuario y las demás cifras vienen del brief de E4, no de una decisión del usuario): lote ≤ `ManifestBatchMaxEntries` (1000) entradas y ≤ `ManifestBatchMaxBytes` (1 MiB) de cuerpo (`413 batch_too_large`); plan ≤ `PlanMaxEntries` (200 000) entradas entre ficheros y borrados (`413 plan_too_large`); ruta ≤ `PathMaxChars` (1024) caracteres y ≤ `PathMaxSegments` (64) segmentos (error por entrada `invalid_path`).
- **Ruta**: `source` es el nombre de un origen del Job (`unknown_source` si no existe) y `path` la ruta relativa dentro de él, con `/` como separador. Cada segmento se valida con las reglas de nombres de E2 (storage.md §2.3: 1–255 caracteres tras NFC, distinto de `.` y `..`, sin `/`, NUL ni caracteres de control); segmentos vacíos (`//`, `/` inicial o final) y los segmentos `.` y `..` → `invalid_path` (error por entrada, nunca se normalizan ni se resuelven; los demás incumplimientos de las reglas de nombres → `invalid_name`). La ruta **nunca** se concatena con la del `DeviceRoot`: el servidor la resuelve segmento a segmento desde el Nodo del origen (§10).
- **Clave normalizada** (`NormalizedKey`): NFC + mayúsculas invariantes por segmento, igual que `NormalizedName`. Dos entradas del plan con la misma clave: la segunda recibe `duplicate_entry` si es idéntica (misma clase, ruta exacta, tamaño, `mtime` y hash) o `name_conflict` si solo coincide al normalizar (p. ej. `Foto.jpg` y `foto.jpg` en Linux). Un fichero y un borrado con la misma clave: **gana siempre el fichero** y el borrado queda `ignored_conflicts_with_file`, llegue antes o después (opción conservadora: nunca se borra algo que el mismo plan dice que existe; **decisión local, revisión del PR #9, N10**). Entre dos ficheros gana el que llegó primero; nunca se renombra automáticamente (decisión del usuario).
- **Metadatos**: `size` entre 0 (ficheros vacíos admitidos) y `MaxFileBytes` de Ingest (10 GiB) (`invalid_size`); `mtime` en UTC, formato RFC 3339 con `Z` y como mucho 3 decimales (`invalid_mtime`), guardado **tal cual** (sin redondear ni corregir); una fecha a más de `FutureMTimeTolerance` (5 min, **propuesta local**) en el futuro se admite y se anota como aviso `future_mtime` en el informe (decisión del usuario); `sha256` con el formato `sha256:<64 hex en minúsculas>` (`invalid_hash`) (decisión del usuario; minúsculas obligatorias: **decisión local**).
- **Profundidad**: si la profundidad resultante (`DeviceRoot` + origen + segmentos) supera `MaxNodeDepth` de Storage → `max_depth_exceeded`.
- **Clasificación** de un fichero (§6.4): `unchanged` si en la ruta hay un `File` activo cuya Versión actual tiene ese hash; `link` si el Blob está disponible **y** el usuario del Dispositivo ya tiene una Versión con ese Blob (prueba de posesión, decisión del usuario en [Q71](../research/05-preguntas-resueltas.md#q71), resuelta; [ADR-0026](../adr/0026-link-solo-con-prueba-de-posesion.md)); `upload` en otro caso, con un `uploadId` para esa sola entrada. La clasificación es una **instantánea**: el cierre del plan y el alta de la Versión vuelven a comprobar.
- **Borrados**: solo con `DeleteMode = propagate` en la instantánea del Job **y** en el Job actual al aplicarlos; con `keep`, la entrada se acepta y queda `ignored_keep_mode` **(decisión local)**. Ver §2.6.
- **Respuesta por entrada**: `unchanged`, `link`, `upload` (con `uploadId`) o `error` (con `code`). Los errores por entrada no rechazan el lote.

### 2.5 Reserva de cuota

Decisión del usuario: **plan completo + reserva**. Al cerrar el plan, el servidor suma los bytes de las entradas `link` y `upload` aceptadas. Si no caben enteros en la cuota del Espacio **y** en la del usuario, rechaza la Ejecución **antes de transferir nada** (`507 quota_exceeded` con lo que falta); si caben, los **reserva** en ambos contadores hasta que se crea cada Versión o la Ejecución termina o caduca.

- La reserva es de Storage ([storage.md §2.7](storage.md#27-reservas-de-cuota-e4)): una fila `QuotaReservation` por Ejecución (titular `BackupRun`, idempotente por titular) y la columna `ReservedBytes` en los dos `UsageCounter`. La admisión de cualquier Versión nueva pasa a ser `UsedBytes + ReservedBytes + delta ≤ QuotaBytes`.
- Cada entrada guarda su parte (`ReservedShareBytes` = su `size`). Al crear su Versión, `CommitVersionAsync` recibe el id de la reserva y esa parte: **consume** de la reserva lo que cubre y **no vuelve a comprobar** la cuota para esa parte (la reserva es una garantía, decisión del usuario; si un admin baja la cuota durante la Ejecución, las partes ya reservadas se respetan: decisión del usuario en [Q80](../research/05-preguntas-resueltas.md#q80), resuelta). Lo que exceda la parte (p. ej. una entrada que tras un `hash_mismatch` vuelve con un tamaño mayor) se comprueba con la regla normal.
- Las partes de entradas que no llegan a crear Versión (`Unchanged` o `Superseded` al confirmar, errores, omitidas, no subidas) no se liberan una a una: se liberan con el resto al terminar la Ejecución **(decisión local)**.
- La reserva caduca en Storage si nadie la prorroga (`ExpiresAt`, §6.12): Backup la prorroga con la actividad de la Ejecución e Ingest con la de sus subidas. Si caduca o se libera antes de un alta, esa alta usa la regla normal y puede acabar en `quota_exceeded` para esa entrada, nunca por encima de la cuota.

### 2.6 Borrados y borrados masivos

Decisión del usuario: con `DeleteMode = propagate`, el agente envía una **lista explícita** de rutas borradas dentro del plan. Solo van a la papelera Nodos `File` bajo `DeviceRoot/<Origen>` del Job. Los renombrados no se detectan: el fichero aparece como nuevo (normalmente `link`) y la ruta antigua sigue el `DeleteMode`.

- Una ruta borrada se resuelve desde el Nodo del origen. Resultado por entrada: `trashed`, `not_found` (no hay Nodo activo en esa ruta; no es error), `not_a_file` (es una carpeta: no se borra, aviso), `pending_confirmation`, `ignored_keep_mode`, `ignored_conflicts_with_file` o error (`denied`, `node_busy`).
- Se envía a la papelera con `IStorageIngestion.TrashFileUnderAsync(principal, fileNodeId, sourceFolderNodeId)`, que comprueba **bajo el bloqueo** que el Nodo es un `File` activo y sigue en el subárbol del origen (storage.md §3.3, ampliación de E4). Así un Nodo que el usuario movió fuera del origen entre la resolución y el borrado no se toca.
- **Umbral de borrado masivo** (decisión del usuario en [Q75](../research/05-preguntas-resueltas.md#q75), resuelta; cifras configurables): hay borrado masivo si en una Ejecución los borrados aceptados son **más de `MassDeletionMaxFiles` (100)** o, en algún origen que tenga **al menos `MassDeletionMinSourceFiles` (50)** `File` activos, **más del `MassDeletionMaxPercent` (20 %)** de ellos. Los `File` activos del origen se cuentan al cerrar el plan, **antes de la fase de `link`**, para que reflejen lo que había en el servidor antes de esta Ejecución (§6.10). Con 10 ficheros en un origen, borrar 5 no pide nada; con 200, borrar 60 sí. Si se supera, **todos** los borrados de la Ejecución quedan pendientes de confirmación (`PendingDeletion`), no solo los del origen que supera el umbral, y el resto de la Ejecución sigue.
- La decisión (masivo o no) se toma **una vez** por Ejecución y se guarda en `BackupRun.MassDeletionDecision` (con `PendingDeletionId`): un reintento de la fase de enlaces la reutiliza, así que hay un solo `PendingDeletion` y un solo evento por Ejecución (revisión del PR #9, N13).
- Un Job tiene como mucho un borrado masivo `Pending`. Uno nuevo sustituye al anterior (`Superseded`) **(decisión local)**. Caduca sin aplicarse a los `PendingDeletionExpiryDays` (14, **propuesta local**).
- Confirmar (PWA, propietario del Dispositivo, sesión interactiva) envía a la papelera los Nodos de la lista que sigan siendo `File` activos bajo su origen, con el principal **del usuario** (autoriza `delete` sobre cada uno). **Salta** los Nodos que una Ejecución posterior vio como existentes: una Ejecución del mismo Job con `StartedAt` posterior a `PendingDeletion.CreatedAt` tiene una entrada de fichero `unchanged`, `link` confirmado o subida confirmada con la misma `NormalizedKey` del **mismo origen** que el Nodo pendiente (R11): el fichero volvió a aparecer y borrarlo perdería datos (`skipped: seen_by_later_run`, revisión del PR #9, N9). Rechazar no toca nada. E5 hace la pantalla; E4, la API y el estado.

### 2.7 Informe de la Ejecución

Decisión del usuario: `BackupRun.Stats` guarda contadores y la Ejecución guarda la lista de entradas con error (como mucho 1000).

- `Stats`: `seen` (entradas de fichero aceptadas), `unchanged`, `linked`, `uploaded`, `uploadedBytes`, `linkedBytes`, `deleted`, `deletionPending`, `deletionNotFound`, `errorsByCode` (mapa código → número), `warningsByCode` (p. ej. `future_mtime`), `skippedChanging` (omitidas tras 3 `hash_mismatch`), `notUploaded`, `lateCommits` (Versiones confirmadas tras el fin, §6.13) y, al cerrar el plan, `plannedBytes` y `reservedBytes`.
- `RunIssue`: las primeras `RunIssueListMax` (1000) entradas con error o aviso (ruta relativa, código, gravedad). Las rutas son las del árbol del servidor (`<Origen>/<ruta>`), nunca `ClientPath` **(decisión local)**.
- El agente puede añadir al cerrar la Ejecución sus propios errores (ficheros ilegibles, permisos, enlaces simbólicos omitidos), con códigos `client_*`, dentro del mismo límite.
- Las entradas (`BackupRunEntry`) y los lotes de una Ejecución terminal se borran a los `RunEntryRetentionDays` (30, **propuesta local**); `Stats` y `RunIssue` se conservan con la Ejecución.

## 3. Puertos

### 3.1 Puertos de salida (en `DeviceCloud.Backup.Application`)

```csharp
public interface IBackupJobRepository
{
    Task<BackupJob?> GetAsync(JobId id, CancellationToken ct);                 // incluye los borrados (DeletedAt)
    Task<IReadOnlyList<BackupJob>> ListByDeviceAsync(DeviceId device, bool includeDeleted, CancellationToken ct);
    Task<IReadOnlyList<BackupJob>> ListByOwnerAsync(UserId owner, CancellationToken ct);
    Task<bool> SourceNameTakenAsync(DeviceId device, NodeId deviceRoot, NormalizedName name, JobId? except, CancellationToken ct);
    Task<int> CountActiveByDeviceAsync(DeviceId device, CancellationToken ct);
    Task AddAsync(BackupJob job, CancellationToken ct);
    Task UpdateAsync(BackupJob job, CancellationToken ct);                     // concurrencia optimista por RowVersion
    IAsyncEnumerable<BackupJob> ListOverdueCandidatesAsync(DateTimeOffset now, CancellationToken ct);
}

public interface IBackupRunRepository
{
    Task<BackupRun?> GetAsync(RunId id, CancellationToken ct);
    Task<BackupRun?> LockAsync(RunId id, CancellationToken ct);                // SELECT … FOR UPDATE
    Task<BackupRun?> FindActiveByJobAsync(JobId job, CancellationToken ct);
    // Inserta con el índice único parcial; si otra Ejecución activa gana la carrera, devuelve AlreadyActive(existente).
    Task<RunInsertResult> TryAddAsync(BackupRun run, CancellationToken ct);
    Task<int> CountStartedSinceAsync(DeviceId device, DateTimeOffset since, CancellationToken ct);
    Task UpdateAsync(BackupRun run, CancellationToken ct);
    Task<Page<BackupRun>> ListByJobAsync(JobId job, RunQuery query, CancellationToken ct);
    IAsyncEnumerable<BackupRun> ListInactiveAsync(DateTimeOffset lastActivityBefore, CancellationToken ct);
    IAsyncEnumerable<BackupRun> ListActiveByDeviceAsync(DeviceId device, CancellationToken ct);
    IAsyncEnumerable<BackupRun> ListActiveDevicesRunsAsync(CancellationToken ct);
    IAsyncEnumerable<BackupRun> ListTerminalWithPendingCleanupAsync(CancellationToken ct);  // §6.12
}

public interface IRunPlanRepository
{
    Task<BackupRunBatch?> GetBatchAsync(RunId run, BatchId batch, CancellationToken ct);
    Task AddBatchAsync(BackupRunBatch batch, IReadOnlyList<BackupRunEntry> entries, CancellationToken ct);
    Task<IReadOnlyDictionary<NormalizedKey, BackupRunEntry>> FindByKeysAsync(RunId run, IReadOnlyCollection<NormalizedKey> keys, CancellationToken ct);
    Task<PlanTotals> GetTotalsAsync(RunId run, CancellationToken ct);         // lotes, entradas, borrados, bytes link/upload
    Task<PlanClosingTotals> GetClosingTotalsAsync(RunId run, CancellationToken ct); // 0113: lotes, entradas, borrados, bytes de link+upload sin error, y `link` totales/enlazados
    Task<IReadOnlyList<BackupRunEntry>> ListByStateAsync(RunId run, EntryState state, int batch, CancellationToken ct);
    Task<BackupRunEntry?> GetEntryAsync(RunId run, EntryId entry, CancellationToken ct);
    Task<BackupRunEntry?> FindByUploadIdAsync(UploadId upload, CancellationToken ct);
    Task UpdateEntriesAsync(IReadOnlyList<BackupRunEntry> entries, CancellationToken ct);
    Task AddIssuesAsync(RunId run, IReadOnlyList<RunIssue> issues, int max, CancellationToken ct);   // respeta el tope
    Task<IReadOnlyList<EntryTally>> TallyAsync(RunId run, CancellationToken ct);                      // 0119: (Kind, State, ErrorCode) -> Count, Bytes
    Task<IReadOnlyList<BackupRunEntry>> ListFailedAsync(RunId run, long afterSeq, int limit, CancellationToken ct); // 0119: entradas con error, por Seq
    Task<IReadOnlyList<BackupRunEntry>> ListDeletionsAsync(RunId run, long afterSeq, int batch, CancellationToken ct); // 0120: borrados `Planned` sin error, por Seq
    Task<int> CountPendingDeletionsAsync(RunId run, CancellationToken ct);                                          // 0120
    Task<IReadOnlyList<RunIssue>> ListIssuesAsync(RunId run, CancellationToken ct);                   // 0119: las incidencias guardadas
    Task<int> PurgeEntriesAsync(DateTimeOffset finishedBefore, int batch, CancellationToken ct);
}

public interface IPendingDeletionRepository
{
    Task<PendingDeletion?> GetAsync(PendingDeletionId id, CancellationToken ct);
    Task<PendingDeletion?> LockAsync(PendingDeletionId id, CancellationToken ct);
    Task<PendingDeletion?> FindPendingByJobAsync(JobId job, CancellationToken ct);
    Task<IReadOnlyList<PendingDeletion>> ListPendingByJobsAsync(IReadOnlyCollection<JobId> jobs, CancellationToken ct);
    Task AddAsync(PendingDeletion value, IReadOnlyList<PendingDeletionItem> items, CancellationToken ct);
    Task UpdateAsync(PendingDeletion value, CancellationToken ct);
    Task<IReadOnlyList<PendingDeletionItem>> ListItemsAsync(PendingDeletionId id, int offset, int limit, CancellationToken ct);
    IAsyncEnumerable<PendingDeletion> ListExpiredAsync(DateTimeOffset now, CancellationToken ct);
}

public interface IDeviceBackupStateStore
{
    Task TouchAsync(DeviceId device, UserId user, int protocolVersion, DateTimeOffset now, TimeSpan throttle, CancellationToken ct);
    Task<DeviceBackupState?> GetAsync(DeviceId device, CancellationToken ct);
}

public interface IBackupUnitOfWork          // mismo contrato que IStorageUnitOfWork: reintento ante 40P01/40001, BackupBusyException
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);
}

public interface IBackupMaintenanceLock { Task<IAsyncDisposable?> TryAcquireAsync(BackupMaintenanceKind kind, CancellationToken ct); }
public interface IBackupSettings { BackupSettingsSnapshot Current { get; } }                 // §9
public interface IBackupEventPublisher { Task PublishAsync(IBackupEvent @event, CancellationToken ct); }
```

Además: `TimeProvider` para el reloj.

### 3.2 Fachadas públicas (`DeviceCloud.Backup.Contracts`)

Según [Q8](../research/05-preguntas-resueltas.md#q8) (resuelta): DTOs de casos de uso, fachadas que otros módulos pueden inyectar y eventos (§8.1). Sin entidades ni puertos de salida.

```csharp
// Para E5 (panel de salud) y E9: estado operativo de los Dispositivos de un usuario.
public interface IBackupQueries
{
    Task<DeviceBackupSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct);   // última conexión, Jobs, última Ejecución por Job
    Task<IReadOnlyList<Guid>> ListActiveRunIdsAsync(Guid deviceId, CancellationToken ct);
    Task<BackupHealth> GetHealthAsync(bool includeRevoked, CancellationToken ct);            // panel de salud (§14.2)
}

// Manejadores de eventos de Backup (mecanismo de Q36).
public interface IBackupEventHandler<in TEvent> where TEvent : IBackupEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}
```

Más las constantes `BackupAuditActions` (§8.2) y los eventos de §8.1. Los DTOs del **protocolo** que consume el agente no van aquí sino en `Shared/DeviceCloud.Contracts` ([Q9](../research/05-preguntas-resueltas.md#q9); [protocolo-backup.md](protocolo-backup.md)); `DeviceCloud.Api` mapea entre ambos.

### 3.3 Fachadas de otros módulos que usa Backup

| Fachada | Módulo (`Contracts`) | Uso | Quién la crea |
|---|---|---|---|
| `CurrentPrincipal` | Identity | Principal de cada caso de uso (Sesión `Pwa` o `Device`) | E1 (0022) |
| `IIdentityQueries` | Identity | Propietario, plataforma y estado del Dispositivo (`GetDeviceSummaryAsync`); estado del usuario | E2 (0048) |
| `IIdentityEventHandler<T>` + `DeviceRevoked`, `UserDeactivated` | Identity | Cortar Ejecuciones (§6.11) | E1 (0029, 0033), mecanismo E2 (0048) |
| `IAuthorizationService` | Authorization | `backup.manage` y `write` sobre el destino al crear o editar un Job; `backup.manage` del Dispositivo al abrir una Ejecución | E2 (0049), definitiva en E3 (0077, 0078) |
| `IAdministrationScope` | Authorization | Lectura de Jobs y Ejecuciones de usuarios gestionados (§5.1) | E3 (0079) |
| `IDeviceRootProvisioning` | Storage | Crear o reutilizar el `DeviceRoot` del destino | E2 (0054) |
| `IStorageQueries` | Storage | Ubicación y estado del `DeviceRoot` y del destino | E2 (0049) |
| `IStorageIngestion` | Storage | Clasificación por ruta, prueba de posesión, carpetas, alta de Versiones de `link`, reserva de cuota, papelera acotada, reglas de nombres | E2 (0052, 0055); **ampliada en E4** (0100–0103) |
| `IIngestUploads` / `IIngestQueries` + `UploadCommitted`, `UploadFailed` | Ingest | Registrar, activar y cancelar las subidas autorizadas; consultar su estado | E4 (0107, 0116) |
| `IAuditLog` | Audit | Auditoría de §8.2 | E1 (0020), ampliada en E3 (0089) |

`Backup.Application` referencia solo `Identity.Contracts`, `Authorization.Contracts`, `Storage.Contracts`, `Ingest.Contracts` y `Audit.Contracts`. Ingest **no** referencia `Backup.Contracts` (no conoce los Jobs). Test de arquitectura en 0106.

## 4. Adaptadores previstos

| Adaptador | Proyecto | Puerto | Notas |
|---|---|---|---|
| Persistencia EF Core + PostgreSQL | `DeviceCloud.Backup.Infrastructure` | `IBackupJobRepository`, `IBackupRunRepository`, `IRunPlanRepository`, `IPendingDeletionRepository`, `IDeviceBackupStateStore`, `IBackupUnitOfWork`, `IBackupMaintenanceLock` | `BackupDbContext`, esquema `backup`. Inserción de lotes de 1000 entradas con una sola sentencia (`COPY` o `INSERT … SELECT unnest`) **(decisión local)** |
| Ajustes desde configuración | `DeviceCloud.Backup.Infrastructure` | `IBackupSettings` | `IOptionsMonitor` validado al arrancar (sección `Backup`) |
| Publicador de eventos en proceso | `DeviceCloud.Backup.Infrastructure` | `IBackupEventPublisher` | Tras el commit, sin outbox ([Q36](../research/05-preguntas-resueltas.md#q36)) |
| API REST de la PWA | `DeviceCloud.Api` | casos de uso | §7.1; DTOs REST en `DeviceCloud.Api` |
| API del protocolo | `DeviceCloud.Api` | casos de uso | [protocolo-backup.md](protocolo-backup.md); DTOs en `Shared/DeviceCloud.Contracts`, versión en la cabecera `DeviceCloud-Protocol` |
| Limitador de peticiones del protocolo | `DeviceCloud.Api` | - | Middleware de limitación de ASP.NET Core (incluido en el framework, sin dependencias nuevas), partición por `DeviceId` (§10) |
| Trabajos periódicos | `DeviceCloud.Jobs` | casos de uso | `BackgroundService` + `PeriodicTimer`, como en E2; un trabajo a la vez por tipo con `IBackupMaintenanceLock` |

## 5. Casos de uso

### 5.1 Permisos

- **Sesión interactiva** = principal `User` con `SessionKind = Pwa` (política `InteractiveSession` de E1; la PWA empaquetada en el APK inicia sesión igual que la del navegador). Un Token o una Sesión `OAuthClient` reciben `403 interactive_session_required` y un Dispositivo `403 session_kind_not_allowed` (regla D2, [authorization.md §15.1](authorization.md#151-error-por-tipo-de-sesión-d2)) en la gestión de Jobs y de borrados masivos (decisión del usuario: la Sesión `Device` **solo lee** sus Jobs y registra Ejecuciones).
- **Gestión de un Job** (crear, editar, borrar, activar o desactivar, «ejecutar ahora», cancelar una Ejecución, confirmar o rechazar borrados masivos): solo el **propietario del Dispositivo** en sesión interactiva (decisión del usuario en [Q74](../research/05-preguntas-resueltas.md#q74), resuelta). Nadie decide qué copia el Dispositivo de otro usuario. Si el Dispositivo es de otro usuario: `404 device_not_found` / `404 job_not_found` (sin revelar si existe) **(decisión local)**. Además, al crear o cambiar el destino: `backup.manage` y `write` sobre el destino (`403 node_action_denied`, auditado como `backup.access.denied`).
- **Única excepción: el `superadmin` cancela cualquier Ejecución** (decisión del usuario en [Q82](../research/05-preguntas-resueltas.md#q82), resuelta), para liberar la cuota que retiene. Solo en Sesión `Pwa`, que se comprueba antes de buscar la Ejecución. En un Dispositivo ajeno: `EndReason = cancelled_by_superadmin` y, además de `backup.run.finished`, se audita `backup.run.cancelled_by_superadmin` (§8.2). En un Dispositivo suyo es una cancelación normal del propietario, con su `EndReason` y sin esa auditoría extra. No puede hacer nada más con los Jobs ajenos. El propietario del Espacio de destino **no** puede cancelar Ejecuciones ajenas (`404 run_not_found`). El `admin` gestor, que ya puede leer la Ejecución, recibe `403 run_not_manageable` en lugar de `404` **(decisión del agente, revisión del PR #10)**. Cancelar solo libera la reserva de esa Ejecución (§10).
- **Lectura** de Jobs, Ejecuciones e informes desde la PWA: el propietario, y el `superadmin` o el `admin` que gestiona a ese usuario (`IAdministrationScope.CanManageUserAsync`), en sesión interactiva ([Q74](../research/05-preguntas-resueltas.md#q74), resuelta). A quien no es el propietario se le omite `clientPath` (rutas locales de su equipo) **(decisión local, revisión del PR #9, N17)**.
- **Protocolo** (Sesión `Device`): el Dispositivo solo ve sus Jobs y sus Ejecuciones. Un `jobId`, `runId`, `entryId` o `uploadId` de otro Dispositivo responde `404` (nunca `403`), para no revelar que existe, y se audita `backup.access.denied` (agregado, E3 0089) **(decisión local)**. Al abrir una Ejecución, el Dispositivo debe tener `backup.manage` sobre el `DeviceRoot` del Job (`AuthorizeAsync` con su propio principal: está en su alcance y se evalúa como su usuario). Así, si el usuario pierde `backup.manage` sobre el destino, el Job deja de ejecutarse (`403 job_not_authorized`) **(decisión local)**. Cada alta de Versión y cada borrado se vuelven a autorizar en Storage (`write`, `delete`).

### 5.2 Tabla de casos de uso

| Caso de uso | Entrada | Salida | Errores | Permiso requerido |
|---|---|---|---|---|
| `CreateJob` | `deviceId`, `name`, `targetFolderId`, `sources[]`, `schedule`, `filters?`, `deleteMode`, `enabled?` | Job con `deviceRootNodeId`, `deviceRootPath`, `deviceRootReused` | `device_not_found`, `device_not_active`, `invalid_name`, `job_name_taken`, `source_name_taken`, `invalid_schedule`, `invalid_filter`, `too_many_sources`, `job_limit_reached`, `node_not_found`, `parent_not_folder`, `device_root_in_trash`, `node_action_denied`, `interactive_session_required` | Propietario del Dispositivo en sesión interactiva; `backup.manage` y `write` sobre el destino |
| `UpdateJob` | `jobId`, `revision`, cambios | Job | los de `CreateJob` + `job_not_found`, `revision_mismatch` | Igual |
| `DeleteJob` | `jobId` | - (cancela la Ejecución activa) | `job_not_found` | Propietario, sesión interactiva |
| `SetJobEnabled` | `jobId`, `enabled` | - | `job_not_found` | Propietario, sesión interactiva |
| `RequestRunNow` | `jobId` | `runRequestedAt` | `job_not_found`, `job_disabled`, `device_not_active` | Propietario, sesión interactiva |
| `ListJobs` / `GetJob` | `deviceId?` / `jobId` | Jobs con su última Ejecución | `job_not_found` | Propietario, o admin/superadmin que gestiona al usuario |
| `GetDeviceJobs` | (principal) | Jobs del Dispositivo para el agente, `revision`, `runRequested` | `device_not_active` | Sesión `Device` |
| `OpenRun` | `jobId`, `trigger` | Ejecución (nueva o la activa) | `job_not_found`, `job_disabled`, `job_target_unavailable`, `job_not_authorized`, `run_limit_exceeded` | Sesión `Device` del Dispositivo del Job |
| `GetRun` | `runId` | Estado, fase, contadores | `run_not_found` | Dispositivo de la Ejecución; propietario o admin gestor en sesión interactiva |
| `SubmitManifestBatch` | `runId`, `batchId`, `entries[]`, `deletions[]` | Resultado por entrada | `run_not_found`, `run_not_active`, `plan_closed`, `batch_too_large`, `plan_too_large`, `batch_id_reused`, `invalid_batch` | Sesión `Device` |
| `ClosePlan` | `runId`, `batchCount`, `entryCount`, `deletionCount` | `202 linking` (progreso) o `200 uploading` | `run_not_found`, `run_not_active`, `plan_incomplete`, `quota_exceeded` (`507`), `space_deleting` (`409`; la Ejecución queda `Failed`), `backup_busy` | Sesión `Device` |
| `ListPendingUploads` | `runId`, `cursor?` | Entradas `upload` pendientes con su `uploadId` | `run_not_found` | Sesión `Device` |
| `ReplanEntry` | `runId`, `entryId`, `size`, `mtime`, `sha256` | Nueva clasificación | `run_not_found`, `entry_not_found`, `entry_not_replannable`, `invalid_*` | Sesión `Device` |
| `CompleteRun` | `runId`, `clientIssues[]?` | Informe | `run_not_found`, `run_not_active`, `plan_not_finished` | Sesión `Device` |
| `CancelRun` | `runId`, `reason?` | - | `run_not_found`, `run_not_active`, `run_not_manageable` (admin gestor), `interactive_session_required` | Dispositivo de la Ejecución; propietario del Dispositivo en sesión interactiva; `superadmin` en Sesión `Pwa` sobre cualquier Ejecución (Q82, `cancelled_by_superadmin`) |
| `ListRuns` / `GetRunIssues` | `jobId`, `cursor?` / `runId` | Página de Ejecuciones / lista de incidencias | `job_not_found`, `run_not_found` | Propietario, o admin/superadmin gestor |
| `ListPendingDeletions` / `GetPendingDeletion` | `jobId` / `id` | Lista con rutas | `job_not_found`, `pending_deletion_not_found` | Propietario en sesión interactiva |
| `ConfirmPendingDeletion` / `RejectPendingDeletion` | `id`, `confirm: true` | Resultado por Nodo | `pending_deletion_not_found`, `pending_deletion_not_pending`, `confirmation_required` | Propietario en sesión interactiva; `delete` sobre cada Nodo |
| `HandleUploadCommitted` / `HandleUploadFailed` | evento de Ingest | entrada actualizada | - | Sistema |
| `HandleDeviceRevoked` / `HandleUserDeactivated` | evento de Identity | Ejecuciones canceladas | - | Sistema |
| `AbandonInactiveRuns`, `ReconcileDevices`, `ReconcileReservations`, `DetectOverdueJobs`, `PurgeRunEntries`, `ExpirePendingDeletions` | - | estadísticas (`BackupMaintenanceRun`) | - | Sistema (trabajos programados) |

Reglas transversales:
- Todo caso de uso que cambia una Ejecución bloquea su fila (`FOR UPDATE`) y comprueba el estado de partida; si no es el esperado, `409 run_not_active` (o la respuesta idempotente, si la petición ya se aplicó).
- Solo el **progreso real** actualiza `LastActivityAt`: lotes aceptados, cierre, `replan` y `complete` en Backup, y `PATCH` con bytes y `finalize` en Ingest. Las lecturas (`GET` de la Ejecución, de sus subidas o de los Jobs, `HEAD` de tus) no cuentan, para que un agente no mantenga viva una Ejecución sin avanzar (decisión del usuario en [Q82](../research/05-preguntas-resueltas.md#q82), resuelta). Como mucho una escritura por `ActivityWriteThrottle` (60 s, **decisión local**); al escribir, prorroga la reserva de cuota si le queda menos de la mitad (§6.12).
- Ningún caso de uso de Backup mantiene una transacción de Backup abierta mientras llama a Storage o a Ingest (§6.14).

## 6. Flujos

### 6.1 Crear o editar un Job (PWA)
1. El propietario elige en la PWA el Dispositivo, el destino (cualquier carpeta) y los orígenes, y envía `POST /api/backup/jobs`.
2. `CreateJob` exige sesión interactiva, comprueba con `IIdentityQueries.GetDeviceSummaryAsync` que el Dispositivo es del usuario (si no, `404 device_not_found`) y no está revocado, y valida nombre, orígenes, pauta y filtros (§2.2) con las reglas de nombres de Storage (`IStorageIngestion.ValidateName`, ampliación de E4).
3. Autoriza `backup.manage` y `write` sobre el destino con el principal de la sesión y, **antes de crear nada**, con la semántica del Dispositivo: sobre su `DeviceRoot` en ese Espacio si ya existe, o sobre la carpeta destino con la ACL del usuario sin la base `AdminAssignment` (§2.2, R7). Si falla, `403 node_action_denied` y no se crea ningún `DeviceRoot`.
4. `IDeviceRootProvisioning.EnsureDeviceRootAsync(principal, deviceId, targetFolderId)` crea o devuelve el `DeviceRoot` del Dispositivo en ese Espacio (exige de nuevo `backup.manage` sobre el padre y que el Dispositivo sea del usuario, storage.md §6.3).
4 bis. Repite la autorización de `backup.manage` y `write` sobre ese `DeviceRoot` con el principal de forma Dispositivo (§2.2, N5 y Q72); si falla, `403 node_action_denied` y no se guarda el Job.
5. Transacción de Backup: comprueba la unicidad de los orígenes bajo ese `DeviceRoot` (índice único) y el límite de Jobs; inserta el Job (`Revision = 1`).
6. Tras el commit: auditoría `backup.job.created` (sin `ClientPath`).
- **Editar** (`PUT … If-Match: <revision>`): mismos pasos; si cambia el destino se repiten 3 y 4; `Revision + 1`. Una Ejecución activa sigue con la instantánea con la que se abrió (`JobRevision`, `DeleteModeSnapshot`), salvo los borrados, que exigen `propagate` también en el Job actual (§2.4).

### 6.2 Consulta periódica del agente
1. El agente llama a `GET /api/backup/device/jobs` con `If-None-Match`. La `ETag` es un hash (SHA-256 truncado) del conjunto ordenado de (`JobId`, `Revision`, `Enabled`, `DeletedAt`, `RunRequestedAt`) de **todos** los Jobs del Dispositivo, incluidos los borrados, así que cambia al crear, editar, activar, desactivar o borrar un Job y al pedir «ejecutar ahora» (revisión del PR #9, B3; la máxima `Revision` no basta porque cada Job empieza en 1).
2. El servidor actualiza `DeviceBackupState.LastContactAt` (como mucho una vez por minuto) y devuelve sus Jobs no borrados, con `runRequested = RunRequestedAt is not null`, o `304`.
3. El agente aplica la pauta localmente (WorkManager o temporizador del servicio) y abre una Ejecución cuando toca o cuando ve `runRequested`.

### 6.3 Abrir o reanudar una Ejecución
1. `POST /api/backup/runs {jobId, trigger}` con la Sesión `Device`.
2. Comprueba que el Job es del Dispositivo (`404 job_not_found`), está activo (`409 job_disabled`) y su `DeviceRoot` existe y está activo (`IStorageQueries.GetNodeLocationAsync`; si no, `409 job_target_unavailable`).
3. Autoriza `backup.manage` sobre el `DeviceRoot` con el principal del Dispositivo (`403 job_not_authorized`).
4. Si ya hay una Ejecución activa del Job, la devuelve (`200`, `resumed: true`) sin contarla para el límite diario. Excepción: si empezó antes de la última revinculación del Dispositivo (`StartedAt < RelinkedAt` de `GetDeviceSummaryAsync`), la pasa a `Failed` (`device_relink_required`) con `RunTerminator` y sigue en el paso 5 para crear una nueva (§6.11, **decisión local, revisión del PR #10**).
5. Si no, comprueba el límite de `MaxRunsPerDevicePerDay` (10, propuesta local del agente): Ejecuciones creadas por el Dispositivo en las últimas 24 h (ventana móvil, **decisión local**); si se supera, `429 run_limit_exceeded` con `Retry-After`. El recuento y la inserción del paso 6 van en la misma transacción, serializada por Dispositivo con un bloqueo consultivo de transacción (`pg_advisory_xact_lock(BackupDevice, hash(DeviceId))`, nivel 0 del orden de §6.14), para que dos aperturas de Jobs distintos a la vez no superen el límite (revisión del PR #9, N12).
6. `TryAddAsync` inserta la Ejecución (`Planning`, `Open`, instantánea de la `Revision` y del `DeleteMode`). Si el índice único parcial la rechaza porque otra petición creó una a la vez, devuelve esa otra (`200`, `resumed: true`).
7. Si el `trigger` es `manual` o el Job tenía `RunRequestedAt`, lo limpia **(decisión local)**.
8. Tras el commit: auditoría `backup.run.started`.

**Implementado (0111, decisiones locales):** `Retry-After` de `run_limit_exceeded` fijo en 3600 s. `job_not_authorized` comprueba solo `backup.manage` sobre el `DeviceRoot` con el principal del Dispositivo (más `backup.access.denied`). `RunTerminator` (`TerminateAsync`, `EndInTransactionAsync`, `FinishAsync`) es idempotente: solo la llamada que hace la transición publica `BackupRunFailed` y audita `backup.run.finished`; cada paso posterior al commit se aísla (las excepciones se tragan) y `CleanupCompletedAt` solo se marca si se cancelaron las subidas y se liberó la reserva; la liberación pasa a Storage el motivo `SpaceDeleted` para `space_deleting` y `Completed` para el resto. El `reason` de texto libre de `CancelRun` del agente no se guarda (PII): `failed:false` da `Cancelled`/`user_stopped` y `failed:true` da `Failed`/`agent_reported_failure`. Cancelar una Ejecución terminal es `204` para el agente (reintenta la limpieza) y `409 run_not_active` para el propietario en la PWA. `ManageJob.DeleteAsync` cancela la Ejecución activa (`job_deleted`) en la misma transacción. La lectura y la cancelación de un administrador o superadmin quedan para 0127; `BackupRunCompleted`, para el cierre de la Ejecución. `GetDeviceSummaryAsync` ya devuelve `RelinkedAt` (campo opcional aditivo).

### 6.4 Lotes del manifiesto
1. `POST /api/backup/runs/{id}/manifest {batchId, entries[], deletions[]}`. El cuerpo se rechaza antes de deserializar si supera `ManifestBatchMaxBytes` (`413 batch_too_large`).
2. Si el lote `batchId` ya existe en la Ejecución: si su `RequestHash` coincide, devuelve la **respuesta guardada** (aunque el plan ya esté cerrado o la Ejecución haya terminado); si no, `409 batch_id_reused`. El hash se calcula sobre el cuerpo canónico (JSON reserializado con las entradas en el orden recibido) **(decisión local)**.
3. Bloquea la Ejecución y comprueba `State = Planning` y `PlanPhase = Open` (si no, `409 plan_closed` o `run_not_active`) y que el plan no supere `PlanMaxEntries` (`413 plan_too_large`; el lote entero se rechaza).
4. Valida cada entrada (§2.4) y busca colisiones con las entradas ya aceptadas (`FindByKeysAsync`) y dentro del propio lote.
5. **Fuera** de la transacción de la Ejecución (§6.14), clasifica las entradas válidas: `IStorageIngestion.GetCurrentFilesAsync(sourceFolderNodeId, rutas)` para `unchanged`, e `IsBlobLinkableAsync(sha256, userId)` para `link` (prueba de posesión, [Q71](../research/05-preguntas-resueltas.md#q71), resuelta; [ADR-0026](../adr/0026-link-solo-con-prueba-de-posesion.md)). Si el Nodo del origen aún no existe, todo es `link` o `upload`.
6. Registra las subidas en Ingest (`IIngestUploads.RegisterAsync`) en estado `Waiting` (aún no admiten bytes, ver §6.6) con el `UploadGrant` de cada entrada `upload` (ingest.md §3.2). El `UploadId` lo genera Ingest. El `EntryId` es **determinista** (UUID v5 de `runId`, `batchId`, `RequestHash` y posición en el lote) y es la `GrantKey`, de modo que dos peticiones con el mismo lote registran las mismas subidas (Ingest es idempotente por clave) y dos peticiones con el mismo `batchId` y distinto cuerpo nunca comparten subidas **(decisión local)**.
7. Transacción: vuelve a bloquear la Ejecución y, **antes que nada**, busca el lote por clave primaria (`RunId`, `batchId`). Si ya existe con el mismo `RequestHash`, devuelve la respuesta guardada y cancela solo los `uploadId` que esta petición registró y que **no figuran en entradas guardadas** (normalmente ninguno, porque las `GrantKey` deterministas coinciden; nunca una subida de un lote aceptado, revisión del PR #9, R3), aunque el plan ya esté cerrado; con otro `RequestHash`, `409 batch_id_reused`. Si no existe, comprueba de nuevo `Open` (si no, `409 plan_closed`) y **vuelve a validar las colisiones** con `FindByKeysAsync` bajo el bloqueo: una entrada cuya clave aceptó entre medias otro lote recibe `duplicate_entry` o `name_conflict` (§2.4), nunca un `500` por el índice único (revisión del PR #9, N7). Inserta el lote, las entradas y la respuesta, y actualiza `LastActivityAt`.
   - **Regla de cancelación** (revisión del PR #9, B2 y N6): siempre que esta petición no guarde su lote (`plan_closed`, `batch_id_reused`, colisiones revalidadas), cancela en Ingest **solo** los `uploadId` que registró en el paso 6 y que **no figuran en ninguna entrada guardada** de la Ejecución; una subida que ya pertenece a un lote aceptado nunca se cancela.
8. Respuesta `200` con el resultado de cada entrada en el orden del lote.

**Implementado (0112).** `SubmitManifestBatch` (`Backup.Application/Runs`), con estas concreciones **(decisiones locales)**:
- `uploadId` es una **cadena** opaca de Ingest (no un GUID) en el contrato de cable y en `Dtos.cs`.
- Backup.Application no referencia los contratos de cable: el tope de tamaño de fichero y la profundidad máxima los da el puerto `IBackupLimits` (`MaxFileBytes`, `MaxNodeDepth`), que implementa el Host con los ajustes de Ingest y Storage.
- La respuesta guardada (`BackupRunBatch.Response`) es el JSON del resultado del lote tal como lo devolvió la primera petición; el `RequestHash` es el SHA-256 en minúsculas del JSON reserializado con las entradas en el orden recibido.
- Un lote con más de `ManifestBatchMaxEntries` elementos (entradas más borrados) responde `413 batch_too_large`; uno vacío o con `batchId` vacío, `400 invalid_batch`.
- Solo se guardan las entradas válidas, sin colisión y, en el caso de los borrados, `accepted`; los errores por entrada, los duplicados y los borrados ignorados (`ignored_keep_mode`, `ignored_conflicts_with_file`) viven solo en la respuesta del lote. `Seq` continúa tras las entradas ya guardadas.
- La clasificación resuelve `<origen>/<ruta>` desde el `DeviceRoot` de la Ejecución (nunca concatena rutas como cadena); un Nodo que no es fichero en esa ruta es `name_conflict`.
- El `EntryId` es un UUID v5 (RFC 4122, SHA-1) en el namespace fijo `6f1d3c52-8a47-4b9e-9c0e-5d2a7b1e4f30` sobre `runId|batchId|RequestHash|tipo|posición` (`ManifestEntryIds`); es la `GrantKey`.
- Un fichero que llega después de un borrado guardado de la misma clave recibe `name_conflict` y no reescribe el borrado. Una `mtime` a más de `FutureMTimeTolerance` en el futuro admite la entrada con el aviso `future_mtime`.
- El lote no genera auditoría ni eventos (§8).

### 6.5 Cierre del plan y reserva de cuota
1. `POST /api/backup/runs/{id}/plan/close {batchCount, entryCount, deletionCount}`.
2. Transacción: bloquea la Ejecución. Si ya está en `Closing`, `Linking` o `Uploading`, salta al paso que corresponde (idempotente). Si está en `Open`, compara lo declarado con lo recibido (`409 plan_incomplete` con `expected` y `received`) y pasa a `Closing` (desde aquí ningún lote nuevo entra; las entradas ya no cambian salvo por el propio cierre).
3. Suma `ReservedShareBytes` de las entradas `link` y `upload` aceptadas (`plannedBytes`).
4. `IStorageIngestion.ReserveQuotaAsync(holder = (BackupRun, runId), spaceId, userId, plannedBytes, expiresAt)`. Es idempotente por titular: un reintento del cierre recibe la misma reserva. Si responde `Released` (la reserva de esta Ejecución ya caducó o se liberó, p. ej. tras una caída larga en `Closing`), Backup lo trata como el fin de la Ejecución: pasa a `Abandoned` (`reservation_released`) si aún no es terminal y responde `409 run_not_active` (R8). Con `SpaceDeleting`, `Failed` (`space_deleting`) y respuesta `409 space_deleting`.
5. Si no cabe (`Insufficient`): transacción → `Failed` (`EndReason = quota_exceeded`), y respuesta `507 quota_exceeded` con `scope` (`space`, `user` o ambos), `requiredBytes`, `availableBytes` y `missingBytes` por ámbito. No se ha transferido nada. Se cancelan los registros de Ingest y se publica `BackupRunFailed`.
6. Si cabe (`Reserved`) y el plan tiene borrados: **antes de la fase de `link`** y fuera de la transacción de Backup (§6.14), cuenta los `File` activos de cada origen con borrados (`CountActiveFilesUnderAsync`). Es lo que había en el servidor antes de esta Ejecución y es la base del porcentaje de borrado masivo (decisión del usuario en [Q75](../research/05-preguntas-resueltas.md#q75): las Versiones de `link` de esta misma Ejecución no lo diluyen).
7. Si cabe, transacción → `Linking`, `QuotaReservationId`, `ReservedBytes` y, si se contaron, `SourceActiveFilesAtClose`. Un reintento en `Closing` vuelve a contar (aún no hay ningún `link`); en `Linking` reutiliza lo guardado. Continúa en §6.6 dentro de la misma petición.

**Implementado en 0113 (`ClosePlan`)** (decisiones locales):
- Orden sin transacción entre módulos (§6.14): transacción de Backup (`Closing`, con lo declarado guardado en `Declared*`) → `ReserveQuotaAsync` → transacción de Backup (`Linking`, `QuotaReservationId`, `ReservedBytes`). Si el proceso cae entre medias, el reintento en `Closing` recalcula la misma suma y recibe la misma reserva.
- `plan_incomplete` compara en ambos sentidos los lotes, las entradas (ficheros) y los borrados declarados con la suma de los lotes guardados.
- Si la suma de bytes de `link` y `upload` es 0, no se llama a Storage (rechaza 0 bytes) y la Ejecución pasa a `Linking` sin reserva (`QuotaReservationId` nulo).
- `Busy` de Storage responde `503 backup_busy` con `Retry-After` y deja la Ejecución en `Closing`. Si la Ejecución termina mientras Storage reservaba, se libera la reserva recién creada.
- Una repetición en `Linking` continúa la fase de enlaces (§6.6) sin reservar de nuevo; en `Done`/`Uploading` responde `200 {phase: "uploading"}`. El paso 6 (conteo de borrados) es de 0120.

### 6.6 Fase de enlaces y borrados
Decisión del usuario: tras reservar, el servidor crea las Versiones de `link` por lotes internos y **solo entonces** empiezan las subidas. Lo hace la propia petición de cierre, con el principal del Dispositivo, y el agente la repite hasta terminar **(decisión local: así no hace falta un principal sintético en segundo plano, y un Dispositivo revocado se corta en su siguiente petición)**.
1. Toma un *lease* (`LinkLeaseUntil = ahora + 2 × LinkTimeBudget`) bajo el bloqueo de la Ejecución. Si otra petición tiene el *lease* vigente, responde `202` con el progreso sin trabajar.
2. Procesa entradas `link` pendientes en lotes de `LinkBatchSize` (200) hasta agotar `LinkTimeBudget` (20 s) **(propuestas locales)**. Para cada una:
   1. `EnsureFolderPathAsync(principal, deviceRootId, "<Origen>/<carpetas>")` (crea el origen y las carpetas intermedias).
   2. `CommitVersionAsync(principal, {parent, name, sha256, size, mtime, deviceId, quotaReservationId, reservedShareBytes})`. **Desde E5** (decisión del usuario D5, 2026-11-07, [storage.md §12.6](storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas)): si el `File` ya existe, Storage exige también `write` sobre él, con el principal del Dispositivo y bajo su bloqueo; si se deniega, `Denied` y la entrada termina en `denied`.
   3. Resultado: `Created` o `Unchanged` → `Linked`; `Superseded` → `Linked` (no cambia la actual, storage.md §2.5); `BlobUnavailable` (el Blob se borró o el GC lo está borrando) → la entrada pasa a `upload` con un `UploadGrant` nuevo (`convertedToUpload`); `NameConflict`, `NodeInTrash`, `Denied`, `QuotaExceeded` → error por entrada; `Busy` → se deja para la siguiente vuelta.
   4. Se guarda el resultado en Backup en una transacción corta por lote interno.
3. Con todos los `link` hechos, aplica los **borrados** (§6.10): resuelve las rutas y decide si el conjunto es masivo con los `File` activos de cada origen **contados al cerrar el plan, antes de los `link`** (`SourceActiveFilesAtClose`, §6.5 paso 6, Q75), salvo que la Ejecución ya tenga `MassDeletionDecision` (reintento: se reutiliza, N13). Si no lo es, `TrashFileUnderAsync` uno a uno (con el mismo presupuesto de tiempo); si lo es, crea el `PendingDeletion` y publica `MassDeletionPendingConfirmation`.
4. Con enlaces y borrados terminados: `IIngestUploads.ActivateAsync(runId, quotaReservationId?)` (siempre; la reserva es nula si el plan solo tiene ficheros vacíos y entonces las subidas pasan a `Ready` sin reserva), que en **una transacción** fija la reserva (`QuotaReservationId`) en todas las subidas `Waiting` de la Ejecución y las pasa a `Ready` (las subidas se registraron al clasificar, antes de que existiera la reserva; sin esto, cada alta usaría la regla normal y lo reservado se contaría dos veces, revisión del PR #9, B1). Después, en una transacción de Backup, `Uploading`, `PlanPhase = Done`, `UploadsActivatedAt`. El orden (activar antes de marcar) hace que un reintento tras una caída repita la activación, que es idempotente. Las concesiones registradas ya con la Ejecución en `Linking` o `Uploading` (conversión de `link`, `replan`) llevan la reserva desde el registro.
5. Respuesta: `202 {phase: "linking", linked, remaining}` mientras quede trabajo; `200 {phase: "uploading", pendingUploads, convertedToUpload}` al terminar. El agente pide la lista con `GET /api/backup/runs/{id}/uploads` si alguna entrada cambió a `upload`.

**Implementado en 0114 (`ClosePlan`, fase `Linking`; `ListPendingUploads`)** (decisiones locales):
- Sin transacción entre módulos (§6.14): el progreso se guarda en Backup (estado de cada entrada, `Stats.convertedToUpload`, incidencias) en una transacción corta por lote interno; las llamadas a Storage e Ingest van fuera. Cada paso es idempotente y recuperable.
- El *lease* se toma bajo el bloqueo de la Ejecución; con un *lease* vigente ajeno la petición responde el progreso sin trabajar. Se libera al terminar cada pasada (también si falla).
- En cada pasada se prorroga la reserva con `ahora + RunInactivityTimeout + ReservationExpiryMargin` (§6.12). Si Storage responde `Released` o `NotFound`, la Ejecución termina con `ReservationReleased` y la petición responde `run_not_active`.
- Códigos por entrada: `name_conflict`, `node_in_trash`, `denied`, `quota_exceeded`, o el `Invalid(code)` de Storage. `Busy` deja la entrada `Planned` para la siguiente pasada (no se reintenta dentro de la misma). Las entradas fallidas o convertidas dejan de contar en `linked`/`remaining`.
- `BlobUnavailable`: la entrada pasa a `upload` y se registra su `UploadGrant` en `Ready` (`GrantKey = <entryId>:link`, `CorrelationId = runId`, reserva de la Ejecución, `ReservedShareBytes` de la entrada). `SubmitManifestBatch` guarda ahora `item.Size` como `ReservedShareBytes` de cada entrada.
- Al terminar: `ActivateAsync(runId, quotaReservationId?)` (siempre; sin reserva, plan solo de ficheros vacíos, las subidas pasan a `Ready` sin reserva; la concesión convertida se registra `Ready` igual) y, en una transacción de Backup, `ActivateUploads` (`Uploading`, `PlanPhase = Done`). Un reintento tras una caída entre ambas repite la activación, idempotente.
- `GET /api/backup/runs/{id}/uploads?cursor=&limit=`: cursor = `Seq` de la última entrada devuelta; `limit` 1–1000 (por defecto 1000); cursor inválido → `400 invalid_cursor`. Respuesta `{items, nextCursor}`.

**Implementado en 0120 (`ClosePlan`, borrados del plan)** (decisiones locales):
- Tras los enlaces y antes de activar las subidas, con el mismo presupuesto (`LinkTimeBudget`) y *lease*, se procesan las entradas `Deletion` `Planned` por lotes, agrupadas por origen, con el principal del Dispositivo. La pasada con borrados pendientes libera el *lease* y responde `202`; `remaining` incluye los borrados pendientes.
- Solo se borra si `DeleteModeSnapshot` de la Ejecución **y** el `DeleteMode` actual del Job son `propagate` (el Job se lee solo si hay borrados). Si no, la entrada pasa a `Unchanged` con `ErrorCode = ignored_keep_mode`, sin incidencia y sin contar como error.
- Origen: `EnsureFolderPathAsync` bajo la raíz del Dispositivo (en caché con los enlaces); `GetCurrentFilesAsync` resuelve las rutas y `TrashFileUnderAsync(principal, fichero, origen)` mueve a la papelera.
- Resultados: `Trashed` → `Deleted`; `Missing`, `NotFound` y `AlreadyInTrash` → `DeletionNotFound` (no es error); carpeta (`NotAFile`) → `Skipped` `not_a_file` (aviso); `OutsideAncestor` (el usuario lo movió fuera del origen entre la consulta y el borrado, C8) → `Skipped` `outside_source` (aviso; el fichero sigue activo); `Denied` → `Failed` `denied` (error); `Busy` → sigue `Planned` para la siguiente pasada.
- `CompleteRun` cuenta `skippedChanging` y el `hasErrors` por `Skipped` solo de entradas `File`: los avisos de borrado van a `warningsByCode` sin convertir la Ejecución en `completed_with_errors`.
- Fuera de alcance: umbral de borrado masivo y confirmación (0121).

**Implementado en 0121 (retención de borrados masivos)** (decisiones locales):
- `ClosePlan` cuenta los `File` activos de cada origen con borrados en el paso 2 (`CountActiveFilesUnderAsync`) y los guarda al entrar en `Linking` (`SourceActiveFilesAtClose`, JSON `{origen: n}`). Antes de borrar, `DecideAsync` resuelve todas las rutas, aplica `MassDeletionPolicy` y, en una sola transacción con la Ejecución bloqueada, fija `MassDeletionDecision`: `Applied`, o `Pending` con un `PendingDeletion` (y sus ítems) y las entradas en `PendingConfirmation` (`DeletionNotFound` las ausentes, `Skipped not_a_file` las carpetas). Un `Pending` anterior del Job pasa a `Superseded` (sin auditoría propia). Tras el commit se publica `MassDeletionPendingConfirmation` y se audita `backup.deletion.pending`; un reintento no duplica.
- `ConfirmPendingDeletion` reclama primero la decisión (`Pending` → `Confirmed`, bajo bloqueo) y después, fuera de la transacción, mueve cada Node a la papelera con el principal del usuario. Resultados por ítem (`PendingDeletionItem.Outcome`): `trashed`, `not_found`, `outside_source`, `seen_by_later_run` (el `File` apareció como presente en una Ejecución posterior del Job: coincide la `NormalizedKey` de la entrada `Deletion` de origen), `denied`, `not_a_file`, `busy` (tras 3 intentos). Respuesta `{trashed, skipped: [{nodeId, reason}]}`; `not_found` no se lista. Un fallo entre la reclamación y el final deja Nodes sin borrar (lado seguro).
- Endpoints (`PendingDeletionEndpoints`, sesión de gestión): `GET /api/backup/jobs/{id}/pending-deletions`, `GET /api/backup/pending-deletions/{id}?offset&limit`, `POST …/confirm` (sin `confirm: true` → `409 confirmation_required`), `POST …/reject` (204). Códigos nuevos: `pending_deletion_not_found` (404; también el de otro usuario, auditado como `backup.access.denied`), `pending_deletion_not_pending` (409), `confirmation_required` (409).
- `ExpirePendingDeletions.ExecuteAsync` marca `Expired` los `Pending` vencidos (con bloqueo y reevaluación) y audita `backup.deletion.expired`; su programación periódica es de 0123.
- Puertos: `IRunPlanRepository.ListDeletionSourcesAsync` y `FindSeenByLaterRunsAsync`; `IPendingDeletionRepository.ListByJobAsync`, `CountItemsAsync` y `UpdateItemsAsync`.

### 6.7 Subidas
Las subidas son de Ingest ([ingest.md §6](ingest.md#6-flujos)): el agente crea la subida tus con el `uploadId` de la entrada, envía los bytes y, al completarla, Ingest recalcula el SHA-256, guarda el Blob, crea la Versión con la reserva de la Ejecución y publica `UploadCommitted` o `UploadFailed`. Backup actualiza la entrada y los contadores al recibir el evento y, si el evento se pierde, al completar la Ejecución (§6.9).
- Implementado (0118) en `UploadResultHandlers`, idempotente: `UploadCommitted` deja la entrada en `Uploaded` (con `VersionId` y `NodeId`) y suma `uploaded` y `uploadedBytes` (con `Result = unchanged` suma `unchanged`); con la Ejecución ya terminada solo suma `lateCommits`. `UploadFailed` con `hash_mismatch` deja la entrada en `HashMismatch` sin contar error ni incidencia; con otro código, `Failed(code)`, `errorsByCode` y una incidencia de error. Ambos refrescan `LastActivityAt`. Los manejadores no tocan `Attempts`.

### 6.8 Reintento tras `hash_mismatch`
Decisión del usuario: si el hash recalculado no coincide, se descarta el staging, la entrada queda `hash_mismatch` (tus 460), el agente vuelve a calcular el hash y la manda en un manifiesto nuevo; tras 3 fallos de la misma entrada en la Ejecución, se omite como «fichero que cambia» y se reintenta en la siguiente Ejecución.
- Como el plan ya está cerrado, el «manifiesto nuevo» es `POST /api/backup/runs/{id}/replans {entryId, size, mtime, sha256}` **(decisión local)**. Solo se admite para entradas en `HashMismatch` (`409 entry_not_replannable`), con la Ejecución en `Uploading`.
- Si Backup aún no recibió `UploadFailed`, consulta el estado de la subida en Ingest (`IIngestQueries.GetAsync`) antes de decidir.
- Incrementa `Attempts` (que cuenta los `hash_mismatch` de la entrada en la Ejecución) y **después** compara el valor ya incrementado: con `Attempts >= HashMismatchMaxAttempts` (3), es decir, al tercer fallo, la entrada pasa a `Skipped` (`file_changing`, aviso en el informe) y la respuesta lo dice.
- Si no, se reclasifica igual que en §6.4 (puede salir `unchanged`, `link` —que se crea en la misma petición— o `upload` con un `uploadId` nuevo, `Ready`). La parte reservada no cambia; si el tamaño nuevo es mayor, el exceso se comprueba con la regla normal al confirmar (§2.5).
- Idempotente: repetir el mismo `replan` (mismo `entryId`, tamaño, `mtime` y hash) devuelve la misma respuesta sin sumar intentos.
- Implementado (0118) en `ReplanEntry`: cuerpo mal formado `invalid_request`; Ejecución terminada `run_not_active`; entrada inexistente `entry_not_found` (404). La repetición se reconoce comparando el cuerpo con lo guardado en la entrada. Si el enlace no puede crearse (Blob no enlazable, carpeta o confirmación sin éxito), la entrada se reclasifica como `upload`. `skipped` suma `skippedChanging` y `warningsByCode[file_changing]` y añade un aviso al informe. El estado `HashMismatch` se añade a `EntryState`.

### 6.9 Completar la Ejecución
1. `POST /api/backup/runs/{id}/complete {clientIssues[]?}` en `Uploading` (`409 plan_not_finished` en `Planning`). Idempotente si ya terminó con `Completed` o `CompletedWithErrors`.
2. Sincroniza con Ingest las entradas `upload` que no tienen resultado (`IIngestQueries.GetManyAsync`): las confirmadas se marcan como tales (evento perdido); las que siguen sin completar quedan `NotUploaded`.
3. Transacción: calcula `Stats`, añade las incidencias (hasta 1000), estado `Completed` si no hay errores, omitidas ni `NotUploaded`, y `CompletedWithErrors` si los hay. Cuenta como correcta para el atraso una `Completed`, o una `CompletedWithErrors` en la que se confirmó **al menos un `link` o una subida**, **o** que no tenía entradas nuevas (todas `unchanged`) y en la que **ninguna** entrada terminó en `denied`; en otro caso el Job sigue atrasado (decisión del usuario en [Q78](../research/05-preguntas-resueltas.md#q78), resuelta; revisión del PR #9, R9). Si es correcta, `Job.LastSuccessfulRunAt` y `OverdueSince = null`.
4. Fuera de la transacción: `IIngestUploads.CancelAsync(runId)` (cancela las subidas sin completar y borra su staging), `ReleaseQuotaReservationAsync(BackupRun, runId)`, evento `BackupRunCompleted`, auditoría `backup.run.finished` y `CleanupCompletedAt` (§2.3).
5. Respuesta: el informe (§2.7). El agente actualiza su índice local con las entradas confirmadas.
6. Implementación (0119): `CompleteRun` devuelve `RunReportView` (`State`, `Stats`, `Issues`, `Truncated`); la capa HTTP lo traslada a `RunReport`, que no lleva `truncated`. Las `Stats` se recalculan con `TallyAsync` y `errorsByCode`/`warningsByCode` cuentan **todas** las incidencias aunque solo se guarden 1000 (las de entradas y las `client_*` comparten el tope). Una subida que queda sin completar acaba `NotUploaded` con la incidencia `not_uploaded` (error). Los `client_*` se aceptan solo con ese prefijo y hasta 1000 (`invalid_request` en otro caso); el servidor fija la severidad: `client_symlink_skipped` y `client_cloud_placeholder_skipped` son avisos y el resto errores. El motivo de cancelación enviado a Ingest y Storage es `completed`. `RunTerminator` publica `BackupRunCompleted` (con el resumen) o `BackupRunFailed` según el estado final.
- `POST /api/backup/runs/{id}/cancel` hace lo mismo con `Cancelled` y publica `BackupRunFailed`; con `{failed: true, reason}` el agente informa de un fallo propio (`Failed`, `agent_reported_failure`).

### 6.10 Borrados masivos
1. En la fase de §6.6, con los borrados aceptados de la Ejecución: `n` = número de rutas que resuelven a un `File` activo; por origen, `p = n_origen / File activos del origen`, con los `File` activos contados al cerrar el plan, **antes de la fase de `link`** (`SourceActiveFilesAtClose`, §6.5). Ejemplo (Q75): un origen con 60 ficheros en el que el usuario mueve 30 a otra carpeta y añade 100 que ya estaban en el servidor da 30 / 60 = 50 % y pide confirmación, aunque tras los `link` el origen tenga 130.
2. Si `n > MassDeletionMaxFiles` o algún `p > MassDeletionMaxPercent` en un origen con al menos `MassDeletionMinSourceFiles` `File` activos (Q75), en una transacción que bloquea la Ejecución y comprueba que `MassDeletionDecision` sigue vacío: se crea `PendingDeletion(Pending)` con los Nodos resueltos (el anterior `Pending` del Job pasa a `Superseded`), se guarda `MassDeletionDecision = Pending` con su id y las entradas quedan `PendingConfirmation`; tras el commit se publica `MassDeletionPendingConfirmation` (una sola vez, N13). La Ejecución sigue.
3. `POST /api/backup/pending-deletions/{id}/confirm {confirm: true}` (propietario, sesión interactiva): bloquea el `PendingDeletion`, comprueba `Pending` (`409 pending_deletion_not_pending`), y fuera de esa transacción envía a la papelera cada Nodo que siga siendo `File` activo bajo su origen (`TrashFileUnderAsync` con el principal del usuario, que exige `delete`); salta los que una Ejecución del Job con `StartedAt` posterior a `PendingDeletion.CreatedAt` vio con la misma `NormalizedKey` del mismo origen (`seen_by_later_run`, N9 y R11); los demás se anotan (`not_found`, `outside_source`, `denied`). Después `Confirmed`. Auditoría `backup.deletion.confirmed` con el número de Nodos.
4. `…/reject` → `Rejected`, nada se borra; `backup.deletion.rejected`. Pasados `PendingDeletionExpiryDays` sin decisión → `Expired`; `backup.deletion.expired`.
5. Mientras haya un `Pending`, las Ejecuciones siguientes del Job siguen con normalidad; si vuelven a enviar los mismos borrados, se genera otro conjunto que sustituye al anterior.

### 6.11 Dispositivo revocado, en `relink_required` o usuario desactivado
Decisión del usuario: un Dispositivo revocado o en `relink_required` corta sus Ejecuciones y subidas en la siguiente petición.
- **En la siguiente petición**: la autenticación de E1 ya rechaza una Sesión `Device` revocada, en `RelinkRequired` o de un usuario desactivado (`ValidateSessionAsync`, identity.md §6.5): el protocolo y tus responden `401`. Un `PATCH` ya autenticado termina (como mucho `MaxPatchBytes`), pero antes de crear cualquier Versión Ingest vuelve a comprobar el estado del Dispositivo (ingest.md §6.4).
- **Cierre de las Ejecuciones**: `DeviceRevoked` → `Cancelled` (`device_revoked`); `UserDeactivated` → `Cancelled` (`user_deactivated`) en todos sus Dispositivos. Para `relink_required` no hay evento: la reconciliación `ReconcileDevices` (cada 15 min, **propuesta local**) consulta `GetDeviceSummaryAsync` de los Dispositivos con Ejecuciones activas y pasa a `Failed` (`device_relink_required`) las de un Dispositivo que no está `Active` **y las que empezaron antes de su última revinculación** (`StartedAt < RelinkedAt`, que `GetDeviceSummaryAsync` devuelve desde E4). Así, si el propietario fuerza `RelinkRequired` (Q69) o revincula tras una reutilización en menos de 15 min, el agente nuevo no hereda una Ejecución abierta con la credencial anterior **(decisión local, revisión del PR #10)**; también repara los eventos perdidos de revocación y desactivación ([Q36](../research/05-preguntas-resueltas.md#q36): consumidor que se reconcilia a partir del estado de otro módulo).
- En los tres casos, lo de §2.3: subidas canceladas y staging borrado (Ingest), reserva liberada (Storage), evento y auditoría. Las Versiones ya creadas se conservan. Tras revincular (mismo `Device`, Q34), el agente abre una Ejecución nueva.


**Implementación (issue 0123, nota descriptiva)**: tres casos de uso de mantenimiento, cada uno envuelto en `BackupMaintenance` (puerto `IMaintenancePass`: `Kind`, `Name` en kebab, `RunAsync(ct, begun)`). `AbandonInactiveRuns` abandona con `max_duration` (gana) o `inactive` (el progreso de `IIngestQueries.GetLastActivityAsync` frena el abandono) vía `RunTerminator`. `ReconcileReservations` termina las limpiezas pendientes de Ejecuciones terminales y libera con motivo `Reconciled` las reservas `BackupRun` activas (más antiguas que 10 min de gracia) cuya Ejecución no está activa. `PurgeRunEntries` borra entradas y lotes de Ejecuciones terminadas hace más de `RunEntryRetentionDays`, en bloques de 1000; `Stats` y `RunIssue` se conservan. `ExpirePendingDeletions` (0121) se planifica aquí cada hora. Servicios en `DeviceCloud.Jobs`: `AbandonRunsJobService`, `ReconcileReservationsJobService`, `PurgeRunEntriesJobService`, `ExpirePendingDeletionsJobService`. Ejecución manual: `POST /api/admin/backup/maintenance/{kind}` (202 `{runId}`; `superadmin_required` 403, `maintenance_kind_not_found` 404, `maintenance_already_running` 409) y `GET /api/admin/backup/maintenance?kind=` (últimos 10 registros por tipo, puerto `IBackupMaintenanceRuns.ListLatestAsync`); `detect-overdue` lo atiende `DetectOverdueJobsPass` (0125). La reserva de cuota se prolonga con la actividad (`ReservationExtender`, tras `SubmitManifestBatch` y `ReplanEntry`) cuando queda menos de la mitad del horizonte `RunInactivityTimeout + ReservationExpiryMargin`, como mucho cada `ReservationExtendInterval` (ajuste de Backup que el Host pasa a Ingest). Si Storage responde `Released` o `NotFound`, `ReservationExtender` termina la Ejecución con `reservation_released` y la petición responde `run_not_active`; `ReservationExtender` es una dependencia obligatoria de `SubmitManifestBatch` y `ReplanEntry`.
**Implementación (issue 0122, nota descriptiva)**: `DeviceCutHandlers` atiende `DeviceRevoked` y `UserDeactivated` (puerto `IBackupRunRepository.ListActiveByUserAsync`) y cada Ejecución pasa por `RunTerminator.TerminateAsync`; un fallo en una no detiene a las demás y lo repara `ReconcileDevices`. `ReconcileDevices` consulta Identity una vez por Dispositivo y decide por este orden: Dispositivo revocado o inexistente → `device_revoked`; propietario desactivado → `user_deactivated`; `RelinkRequired` o `StartedAt < RelinkedAt` → `device_relink_required`. Cada pase se envuelve en `BackupMaintenance` (bloqueo `IBackupMaintenanceLock`, registro `BackupMaintenanceRun` mediante el puerto `IBackupMaintenanceRuns`; un registro `Running` huérfano se cierra como `Failed`; un fallo se anota con `errorCode: maintenance_failed` sin texto de la excepción). `ReconcileDevicesJobService` (`DeviceCloud.Jobs`) lo lanza cada `Maintenance.ReconcileDevices`, la primera vez tras un intervalo. `BackupMaintenanceFailed` queda para E9.

### 6.12 Trabajos periódicos

| Trabajo | Frecuencia (**propuesta local**) | Qué hace |
|---|---|---|
| `AbandonInactiveRuns` | cada 15 min | Ejecuciones activas cuyo último **progreso** —el de Backup o el de sus subidas en Ingest (`IIngestQueries.GetLastActivityAsync(runId)`: `PATCH` con bytes y `finalize`)— es anterior a `RunInactivityTimeout` (6 h), o abiertas hace más de `MaxRunDuration` (7 días, [Q82](../research/05-preguntas-resueltas.md#q82)) → `Abandoned` (`inactive` o `max_duration`); subidas canceladas, reserva liberada, `BackupRunFailed`, auditoría `backup.run.finished` |
| `ReconcileDevices` | cada 15 min | §6.11 |
| `ReconcileReservations` | cada 1 h | Ejecuciones terminales **sin `CleanupCompletedAt`**: repite la cancelación en Ingest y la liberación por titular y fija `CleanupCompletedAt` (N8). Además, `ListActiveQuotaReservationsAsync("BackupRun", createdBefore: <inicio de la pasada>, ct)` de Storage (firma única de [storage.md §3.3](storage.md#33-fachadas-públicas-devicecloudstoragecontracts)): libera las de Ejecuciones terminales o inexistentes |
| `DetectOverdueJobs` | cada 1 h | Jobs activos de Dispositivos `Active` sin Ejecución correcta desde `max(LastSuccessfulRunAt, CreatedAt, última activación)` durante más de `OverdueFactor` (3) × intervalo nominal → `OverdueSince = ahora` y `BackupJobOverdue` (una vez por episodio; se limpia con la siguiente Ejecución correcta). Intervalo nominal de un cron: el mayor hueco entre disparos consecutivos en los próximos 14 días **(decisión local)** |
| `PurgeRunEntries` | cada 24 h | §2.7 |
| `ExpirePendingDeletions` | cada 1 h | §6.10 |

**Implementación (issue 0125, nota descriptiva)**: `DetectOverdueJobs` lista los candidatos (`IBackupJobRepository.ListOverdueCandidatesAsync`, sin seguimiento), consulta `IIdentityQueries.GetDeviceSummaryAsync` una vez por Dispositivo y descarta los que no están `Active` (revocados, `relink_required` o inexistentes). Por cada Job atrasado marca `OverdueSince` en una transacción bajo el bloqueo del Dispositivo, tras releerlo y comprobar de nuevo que sigue atrasado, activo y sin episodio abierto; publica `BackupJobOverdue` después del commit. Un fallo de un Job o Dispositivo cuenta en `errors` y el pase sigue; la cancelación del llamador se propaga. `Stats` del registro: `examined`, `marked`, `errors`. «Última activación» es `BackupJob.LastEnabledAt` (columna nueva, migración `AddJobLastEnabledAt`), que fija `Enable` y la edición al pasar de desactivado a activado; el límite es estricto (`>`). `JobView`/`JobDto` devuelven `overdueSince`. Servicio: `DetectOverdueJobService`.

**Prórroga de la reserva**: `ExpiresAt` = última actividad + `RunInactivityTimeout` + `ReservationExpiryMargin` (1 h, **propuesta local**). **Regla única** (la aplican igual Backup e Ingest, con `ExtendQuotaReservationAsync`): se prorroga cuando a la reserva le queda **menos de la mitad** de `RunInactivityTimeout + ReservationExpiryMargin` (3,5 h con los valores por defecto) y, como mucho, **una vez por `ReservationExtendInterval`** (15 min) por Ejecución, para limitar las escrituras. Backup la aplica con la actividad de la Ejecución e Ingest con la de las subidas; ambos usan la misma comprobación, así que no se prorroga dos veces por la misma actividad. Storage libera por su cuenta las reservas vencidas (storage.md §6.15), como red de seguridad si Backup no lo hace.

### 6.13 Intercalados de concurrencia

Estos intercalados se razonan aquí y se prueban en los issues 0129 (reserva de cuota), 0130 (plan: C3, C4, C5, C16 y N7), 0134 (subidas y finalización: C6–C9, C13, C14, I1 y N13) y 0133 (seguridad y abuso, C10–C12).

| # | Intercalado | Qué pasa | Por qué es seguro |
|---|---|---|---|
| C1 | **Reserva frente a commit** de otra Ejecución u otro usuario | Ambos bloquean los dos `UsageCounter` en orden de clave (nivel 5 de storage.md §6.4) y después la fila `QuotaReservation` (nivel 5 bis). Se serializan | La reserva se concede con `UsedBytes + ReservedBytes + bytes ≤ cuota` y el commit sin reserva exige lo mismo con su `delta`: nunca se supera la cuota entre ambos |
| C2 | **Commit frente a caducidad o liberación** de su propia reserva | Mismo orden de bloqueos. Si la liberación gana, el commit encuentra la reserva `Released` y usa la regla normal; si gana el commit, consume su parte y la liberación solo devuelve el resto (`RemainingBytes`) | `ReservedBytes` del contador es siempre la suma de `RemainingBytes` de las reservas `Active` (invariante comprobado por el recálculo); nada se descuenta dos veces |
| C3 | **Reintento del cierre** (respuesta perdida, o caída entre la reserva y el cambio a `Linking`) | El segundo cierre ve `Closing`, recalcula la misma suma (las entradas no cambian en `Closing`) y `ReserveQuotaAsync` devuelve la reserva existente del titular | Reserva idempotente por (`HolderKind`, `HolderId`): nunca dos reservas por Ejecución |
| C4 | **Lote reenviado frente a plan cerrado** | Mismo `batchId` → respuesta guardada; `batchId` nuevo → `409 plan_closed`. Un lote que clasificó antes del cierre y llega a guardarse después lo ve en el paso 7 de §6.4: si su `batchId` ya estaba guardado (copia tardía de un lote aceptado), devuelve la respuesta guardada y solo cancela sus subidas que no figuren en entradas guardadas; si no, `409 plan_closed` y cancela solo sus subidas que no figuren en entradas guardadas (B2). Dos lotes distintos con la misma clave normalizada se revalidan bajo el bloqueo: el segundo recibe `duplicate_entry` o `name_conflict`, no un `500` (N7) | El cierre y el guardado del lote se serializan por la fila de la Ejecución; la suma del cierre solo ve lotes guardados; una subida de un lote aceptado nunca se cancela |
| C5 | **Dos Ejecuciones del mismo Job en carrera** (dos `POST /runs` a la vez) | El índice único parcial `(JobId) WHERE State ∈ activos` deja insertar una; la otra petición recibe la existente (`resumed: true`) | Garantía de la base de datos, no de la aplicación |
| C6 | **Subida tus que termina después del `Abandoned`** | Si la cancelación llega antes de que Ingest reclame la finalización, la subida se descarta (`410`). Si llega durante la finalización, Ingest la marca `CancelRequested` y vuelve a mirarla justo antes de crear la Versión; si el abandono cae entre esa comprobación y el commit (milisegundos), la Versión se crea igualmente | Una Ejecución cortada conserva lo ya subido (decisión del usuario): la Versión es válida. Su reserva puede estar ya liberada, así que el commit usa la regla normal de cuota (nunca la supera). El informe la cuenta en `lateCommits` |
| C7 | **Hash recalculado frente al GC** (`Pending`/`Deleting`) | `StoreBlobAsync` sigue el protocolo de reserva de E2: `Present` → `AlreadyPresent`; `Pending` → renueva; `Deleting` → `Unavailable`, reintentable. Un `link` cuyo Blob pasa a `Deleting` antes del commit recibe `BlobUnavailable` y se convierte en `upload` | Invariante del GC de storage.md §6.9: nunca se referencia un Blob que no esté `Present`; Ingest reintenta sin perder el staging (ingest.md §6.4) |
| C8 | **Borrado propagado frente a una subida concurrente del mismo Nodo** | Dentro de una Ejecución, si una ruta está a la vez como fichero y como borrado gana el fichero y el borrado queda `ignored_conflicts_with_file` (N10), y solo hay una Ejecución activa por Job. Queda el cruce con una subida tardía (C6) o con el usuario moviendo el Nodo: `TrashFileUnderAsync` y `CommitVersionAsync` bloquean el `File` (`FOR UPDATE`) y se serializan. Si gana la papelera, el commit no encuentra el `File` activo y crea uno nuevo con la Versión; si gana el commit, la papelera se lleva el `File` con la Versión nueva | En ningún orden se pierde la Versión: o queda activa o queda en la papelera, recuperable durante `TrashDays` |
| C9 | **Dispositivo revocado a mitad de una subida** | El `PATCH` en curso termina; el siguiente responde `401`. Si la subida se completa, Ingest vuelve a comprobar el Dispositivo antes del commit y, si no está `Active`, la descarta | Ventana de milisegundos entre la comprobación y el commit, equivalente a haber confirmado justo antes de la revocación (mismo criterio que authorization.md §5.5) |
| C10 | **Escritura fuera del `DeviceRoot`** manipulando rutas (`..`, mayúsculas, NFC, separadores) o con `uploadId` ajenos | `..` y `.` son nombres inválidos; la ruta se resuelve segmento a segmento desde el Nodo del origen, nunca como cadena; las variantes de mayúsculas o NFC caen en la misma clave normalizada (mismo Nodo o `name_conflict`); un `uploadId` de otro Dispositivo responde `404` y se audita | Además, Storage autoriza `write` con el principal del Dispositivo, limitado a sus `DeviceRoot` (authorization.md §5.1, paso 3.3): aunque una ruta escapara, la escritura fuera de su alcance se deniega |
| C11 | **Sesión `Device` que intenta crear o editar Jobs** | Los endpoints de gestión exigen `InteractiveSession` | `403 session_kind_not_allowed` (regla D2), auditado; el caso de uso lo vuelve a comprobar (defensa en profundidad) |
| C12 | **Denegación de servicio** por planes enormes o por staging | Límites de lote, plan, ruta, peticiones por minuto, Ejecuciones por día y Jobs por Dispositivo (§10); en Ingest, tamaño máximo, `PATCH` máximo, subidas simultáneas, staging por Dispositivo y, al crear cada subida, la **reserva en el staging global** de lo que le falta por recibir (ingest.md §6.2, N11) | Ningún Dispositivo puede consumir más que esos límites; como la admisión descuenta lo comprometido por todas las subidas abiertas, la suma de lo que pueden escribir nunca deja el volumen por debajo de `StagingMinFreeBytes` (salvo que otro proceso escriba en el mismo volumen: si el almacén de Blobs `FileSystem` comparte volumen con el staging, cada `StoreBlobAsync` consume espacio que la admisión no contaba, así que la garantía pasa a ser «los `PATCH` y las creaciones reciben `503 staging_full` antes de bajar del mínimo» y se recomienda un volumen propio para el staging, ingest.md §4) |
| C13 | **Job editado o borrado durante una Ejecución** | La Ejecución sigue con su instantánea; un borrado del Job la cancela; un cambio de `propagate` a `keep` impide los borrados que aún no se aplicaron | La instantánea evita mezclar dos configuraciones en un plan; el `keep` del Job actual siempre gana a favor de no borrar |
| C14 | **El usuario envía a la papelera el `DeviceRoot` o el origen durante la Ejecución** | Los commits siguientes devuelven `NodeInTrash` (protocolo de bloqueo de storage.md §6.4) y las entradas acaban en error; la Ejecución termina `CompletedWithErrors`. La siguiente Ejecución no se abre (`409 job_target_unavailable`) hasta restaurarlo | Ningún Nodo activo queda bajo un padre en la papelera (garantía de E2) |
| C15 | **Caída del proceso** en cualquier paso | Cada paso es idempotente: reserva por titular, `CommitVersion` por (`BlobHash`, `SourceMTime`), papelera (`AlreadyInTrash`), activación y cancelación en Ingest, liberación de la reserva. El agente repite la petición; los trabajos de §6.12 cierran lo que nadie repite | Sin outbox (Q36): la reconciliación parte del estado de Storage e Ingest |
| C16 | **El mismo lote enviado dos veces a la vez, o una copia que llega tarde** (reintento del agente con la primera petición aún en curso) | Ambas clasifican y registran con las mismas `GrantKey` deterministas (§6.4, paso 6), así que obtienen los mismos `uploadId`; la segunda en guardar encuentra el lote por clave primaria **antes de nada** y devuelve la respuesta guardada; solo cancela las subidas propias que no figuren en entradas guardadas (B2, R3). Con el mismo `batchId` y otro cuerpo, las claves difieren y la perdedora cancela solo sus subidas que no figuran en entradas guardadas y responde `409 batch_id_reused` | Nunca hay dos subidas vivas para una misma entrada ni una respuesta con `uploadId` que no correspondan a las entradas guardadas |

### 6.14 Transacciones entre módulos
**(decisión local)** Backup nunca mantiene abierta una transacción de su esquema mientras llama a una fachada de Storage o de Ingest: cada fachada abre su propia transacción. Por eso no hay cadenas de bloqueos entre esquemas ni interbloqueos que el orden global de storage.md §6.4 no controle. El precio es que un caso de uso de Backup es una secuencia de pasos idempotentes con estado intermedio (`Closing`, `Linking`, entradas con resultado), y la reconciliación de §6.12 completa lo que quede a medias.

Orden de bloqueos dentro del esquema `backup`: **nivel 0**, el bloqueo consultivo de transacción por Dispositivo (§6.3) → `BackupJob` → `BackupRun` → `BackupRunBatch`/`BackupRunEntry` (en orden de `EntryId`) → `PendingDeletion`.

**Bloqueos consultivos** (revisión del PR #9, R6; **decisión local**): siempre con la forma de dos enteros `pg_advisory_xact_lock(moduleClass, key)`, donde `moduleClass` es una constante por módulo y uso (`BackupDevice` en Backup, `IngestStagingAdmission` en Ingest) y `key` el hash de 32 bits del identificador. PostgreSQL separa el espacio de claves de dos enteros del de un `bigint`, y cada módulo usa su propia clase, así que no colisionan con `LockTreeAsync` de Storage ni con los bloqueos de sesión de `IMaintenanceLock`; una colisión de hash dentro de la misma clase solo serializa de más, nunca de menos. Reintento ante `40P01`/`40001` como en E2 (`IBackupUnitOfWork`; si se agota, `503 backup_busy` con `Retry-After`).

## 7. API REST

Prefijo `/api`. Errores en Problem Details (RFC 9457) con la extensión `code`, como en E1–E3. Identificadores `uuid` en la ruta.

### 7.1 PWA (sesión interactiva)

DTOs en `DeviceCloud.Api` (Q9). Los usa E5.

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/backup/jobs` | `?deviceId=&userId=` | `200 [Job]` con la última Ejecución de cada uno; cada `Job` (también en `GET`/`POST`/`PUT`) lleva `overdueSince?` y `lastSuccessfulRunAt?` (última Ejecución correcta según §6.9, Q78; `null` si no hay) | `403 interactive_session_required`, `403 user_not_manageable` |
| `POST /api/backup/jobs` | `{deviceId, name, targetFolderId, sources: [{name, clientPath, filters?}], schedule: {kind, intervalMinutes?, cron?, timeZone, wifiOnly, chargingOnly}, filters?, deleteMode, enabled?}` | `201 Job` con `deviceRootNodeId`, `deviceRootPath`, `deviceRootReused` | `400 invalid_name`, `400 invalid_schedule`, `400 invalid_filter`, `400 too_many_sources`, `400 parent_not_folder`, `403 interactive_session_required`, `403 node_action_denied`, `404 device_not_found`, `404 node_not_found`, `409 device_not_active`, `409 job_name_taken`, `409 source_name_taken`, `409 job_limit_reached`, `409 device_root_in_trash` |
| `GET /api/backup/jobs/{id}` | - | `200 Job` | `403`, `404 job_not_found` |
| `PUT /api/backup/jobs/{id}` | `If-Match: "<revision>"`, mismo cuerpo | `200 Job` | los de `POST` + `412 revision_mismatch`, `428 revision_required` |
| `DELETE /api/backup/jobs/{id}` | - | `204` | `403`, `404` |
| `POST /api/backup/jobs/{id}/enable` · `…/disable` | - | `204` | `403`, `404` |
| `POST /api/backup/jobs/{id}/run-now` | - | `202 {runRequestedAt}` | `403`, `404`, `409 job_disabled`, `409 device_not_active` |
| `GET /api/backup/jobs/{id}/runs` | `?cursor=&limit=` | `200 {items: [RunSummary], nextCursor}` | `403`, `404` |
| `GET /api/backup/runs/{id}` | - | `200 Run` (estado, fase, `stats`, fechas, `endReason`) | `403`, `404 run_not_found` |
| `GET /api/backup/runs/{id}/issues` | `?cursor=` | `200 {items: [{source, path, code, severity}], truncated}` | `403`, `404` |
| `POST /api/backup/runs/{id}/cancel` | - | `204` | `403 interactive_session_required`, `403 run_not_manageable` (admin gestor), `404 run_not_found`, `409 run_not_active` |
| `GET /api/backup/jobs/{id}/pending-deletions` | - | `200 [PendingDeletionSummary]` | `403`, `404` |
| `GET /api/backup/pending-deletions/{id}` | `?offset=&limit=` | `200 {id, state, fileCount, createdAt, expiresAt, items: [{nodeId, source, path}]}` | `403`, `404 pending_deletion_not_found` |
| `POST /api/backup/pending-deletions/{id}/confirm` | `{confirm: true}` | `200 {trashed, skipped: [{nodeId, reason}]}` | `403`, `404`, `409 pending_deletion_not_pending`, `409 confirmation_required` |
| `POST /api/backup/pending-deletions/{id}/reject` | - | `204` | `403`, `404`, `409 pending_deletion_not_pending` |
| `GET /api/backup/devices/{deviceId}/status` | - | `200 {lastContactAt, protocolVersion, jobs: [{id, name, lastRun, overdueSince, lastSuccessfulRunAt}]}` | `403`, `404 device_not_found` |

**Implementado en el issue 0109** (`JobEndpoints` en `DeviceCloud.Api`; casos de uso `CreateJob`, `UpdateJob`, `ManageJob` y `QueryJobs` en `Backup.Application/Jobs`):
- Todas las rutas exigen una Sesión `Pwa` del usuario (`RequireManageSession`): una Sesión `Device` recibe `403 session_kind_not_allowed`; un Token o una Sesión `OAuthClient`, `403 interactive_session_required`. Cada denegación se audita como `backup.access.denied` (`Denied`, con `reason` y `operation`). Un Device ajeno o inexistente es `404 device_not_found`; un Job ajeno, `404 job_not_found` (ni el superadmin ni el admin gestor lo alcanzan, Q74).
- Los casos de uso toman el bloqueo consultivo por Dispositivo (`IBackupDeviceLock`, clase `BackupDevice` = `0x4244_0001`, clave = FNV-1a de 32 bits del `DeviceId`) dentro de la transacción de `IBackupUnitOfWork`, releen el Job dentro de ella y auditan después del `commit`. La auditoría lleva `revision` y los campos cambiados, nunca `ClientPath`. El gancho `BackupLockPoints.Device` permite forzar carreras en los tests.
- `PUT` reemplaza los campos editables (nombre, destino, orígenes, calendario, filtros, `deleteMode`; `enabled` ausente conserva el valor). `BackupJob.Edit` sube `Revision` una sola vez por edición y no la toca si nada cambia. Una escritura concurrente (`BackupConcurrencyException`) es `412 revision_mismatch`.
- Crear comprueba `backup.manage` y `write` con la Sesión del usuario sobre la carpeta de destino y, tras `EnsureDeviceRootAsync`, `write` y `backup.manage` con el principal con forma de Device (Q72) sobre el `DeviceRoot`. El propietario del Espacio es inmune a `deny`, por lo que esa segunda comprobación solo puede fallar en un Espacio compartido (cubierto con un doble en los tests unitarios).
- Estado del Device: solo `Revoked` da `409 device_not_active` (`relink_required` se admite), y solo en crear, editar y «ejecutar ahora» (no en activar, desactivar ni borrar) **(decisión local)**. `Busy` de Storage y el agotamiento de reintentos son `503 backup_busy` con `Retry-After: 5` (`BackupBusyException` se traduce en un solo sitio, `StorageBusyMiddleware` del Host, para todos los endpoints). Un `deleteMode` desconocido es `400 invalid_request` (valor de enumeración fuera de rango = cuerpo mal formado; decisión del PM). Los códigos de Storage (`node_in_trash`, `device_root_nesting`, `invalid_path`) pasan tal cual con el estado propio de Storage.
- `GET /api/backup/jobs?deviceId=` filtra por propietario: un Device ajeno o inexistente da una lista vacía. `userId` (vista del admin gestor) y un resumen más rico de la última Ejecución quedan para el issue 0127.
- `JobView` es plano (sin tipos de dominio) para que el adaptador de entrada no dependa de `Domain`.

**Implementado en el issue 0127** (`QueryRuns`, `BackupQueries` en `Backup.Application/Runs`; `RunEndpoints` y `JobEndpoints` en `DeviceCloud.Api`):
- `GET /api/backup/jobs/{id}/runs?cursor=&limit=` (keyset por `StartedAt, Id`; cursor ilegible = `400 invalid_cursor`), `GET /api/backup/runs/{id}/issues` (devuelve las incidencias guardadas, hasta 1000, con `truncated`; `?cursor=` se acepta pero se ignora) y `GET /api/backup/devices/{deviceId}/status` exigen Sesión `Pwa` (`RequireManageSession`).
- `GET /api/backup/runs/{id}` devuelve a la PWA el detalle con `stats`; un Device sigue recibiendo el `RunDto` del protocolo.
- `GET /api/backup/jobs?userId=` (admin gestor) mantiene la respuesta como lista simple. Para un gestor, `clientPath` se omite del JSON (`ClientPathsHidden`). Un usuario no gestionado es `403 user_not_manageable`.
- Un admin gestor que cancela una Ejecución ajena recibe `403 run_not_manageable` (con auditoría `Denied`); el superadmin puede cancelarla y se audita además `backup.run.cancelled_by_superadmin` (Q82).
- Un Device ajeno en `status` es `404 device_not_found` con auditoría `Denied`.
- Contrato `IBackupQueries` (`Backup.Contracts`): `GetDeviceSummaryAsync` y `ListActiveRunIdsAsync`, sin comprobación de permisos (el llamador es otro módulo). `GetHealthAsync` queda para E5.

**Implementado en el issue 0110**

- `GET /api/backup/device/jobs` (`RequireDeviceSession`, bajo el filtro de versión): caso de uso `GetDeviceJobs`. La Sesión Device resuelve su Dispositivo (`PrincipalId`); desconocido → `device_not_found`, revocado → `device_not_active` (409). En HTTP un Dispositivo revocado pierde antes su Sesión (401), así que `device_not_active` solo se alcanza en pruebas de aplicación.
- ETag: SHA-256 truncado (16 hex) del conjunto ordenado por `JobId` de `(JobId, Revision, Enabled, DeletedAt, RunRequestedAt)` de **todos** los Jobs del Dispositivo, borrados incluidos; se emite entrecomillado. `If-None-Match` (débil/fuerte, con o sin comillas, lista o `*`) coincidente → 304 sin cuerpo y con `ETag`.
- El cuerpo (`DeviceJobsResponse`) lista los Jobs no borrados con `runRequested = RunRequestedAt is not null`; `filters` es `null` si el Job no tiene filtros.
- Cada llamada (también 304) anota el contacto con `IDeviceBackupStateStore.TouchAsync` (versión leída de la cabecera, límite `LastContactWriteThrottle`); una llamada rechazada no lo anota.

### 7.2 Protocolo del agente (Sesión `Device`)

Contrato completo, versionado y con ejemplos en [protocolo-backup.md](protocolo-backup.md). Resumen:

| Método y ruta | Caso de uso |
|---|---|
| `GET /api/backup/protocol` | Versiones admitidas y límites (sin cabecera de versión) |
| `GET /api/backup/device/jobs` | `GetDeviceJobs` |
| `POST /api/backup/runs` | `OpenRun` |
| `GET /api/backup/runs/{id}` | `GetRun` |
| `POST /api/backup/runs/{id}/manifest` | `SubmitManifestBatch` |
| `POST /api/backup/runs/{id}/plan/close` | `ClosePlan` (y fase de enlaces) |
| `GET /api/backup/runs/{id}/uploads` | `ListPendingUploads` |
| `POST /api/backup/runs/{id}/replans` | `ReplanEntry` |
| `POST /api/backup/runs/{id}/complete` | `CompleteRun` |
| `POST /api/backup/runs/{id}/cancel` | `CancelRun` |
| `POST /api/admin/backup/maintenance/{kind}` | Lanza un trabajo de §6.12 a mano: `kind` = `abandon-runs`, `reconcile-devices`, `reconcile-reservations`, `detect-overdue`, `purge-run-entries` o `expire-pending-deletions` (0121, 0123 y 0125). Solo superadmin en Sesión `Pwa`; `202 {runId}`; `404` para un `kind` desconocido; `409 maintenance_already_running`; `403 interactive_session_required` (Token u `OAuthClient`) o `403 session_kind_not_allowed` (Sesión `Device`) |
| `GET /api/admin/backup/maintenance` | Últimas ejecuciones de cada trabajo (`BackupMaintenanceRun`). Mismos permisos |
| `/uploads` (tus), `GET /api/uploads/{uploadId}`, `POST /api/uploads/{uploadId}/finalize` | Ingest ([ingest.md §7](ingest.md#7-contratos-tus-y-rest)) |

MCP: E4 no expone tools.

## 8. Eventos y auditoría

### 8.1 Eventos publicados (`DeviceCloud.Backup.Contracts`)

| Evento | Datos | Consumidores previstos |
|---|---|---|
| `BackupRunCompleted` | RunId, JobId, DeviceId, UserId, Status{Completed, CompletedWithErrors}, resumen de `Stats` | E9 (aviso al terminar, ADR-0020), E5 |
| `BackupRunFailed` | RunId, JobId, DeviceId, UserId, State{Failed, Cancelled, Abandoned}, EndReason, Severity{Warning, Error} | E9. `Severity = Warning` cuando `EndReason = max_duration` (la siguiente Ejecución continúa el plan; Q82, R10), o la canceló el usuario o el `superadmin` (`cancelled_by_superadmin`); `Error` en el resto **(decisión local)** |
| `BackupJobOverdue` | JobId, DeviceId, UserId, LastSuccessfulRunAt?, OverdueSince | E9 |
| `MassDeletionPendingConfirmation` | PendingDeletionId, JobId, DeviceId, UserId, FileCount, ExpiresAt | E9 (enlace profundo a la PWA, sin acción desde el mensaje: ADR-0020) |
| `BackupMaintenanceFailed` (E9, §18) | Kind, RunId, FailedAt, ErrorCode (código estable, sin rutas) | E9 (`system.maintenance_failed`, a los superadmins) |

Se publican tras el commit con `IBackupEventPublisher` y se consumen con `IBackupEventHandler<T>` ([Q36](../research/05-preguntas-resueltas.md#q36)). Backup consume `UploadCommitted` y `UploadFailed` de Ingest, y `DeviceRevoked` y `UserDeactivated` de Identity; todos sus manejadores son idempotentes y la reconciliación (§6.12) repara los perdidos.

### 8.2 Catálogo de auditoría de E4 (Backup)

Constantes en `Backup.Contracts` (`BackupAuditActions`). Todas llevan principal y resultado; nunca `ClientPath`, contenido ni hashes de ficheros. Se escriben tras el commit.

| Acción | Cuándo | Principal |
|---|---|---|
| `backup.job.created` / `backup.job.updated` / `backup.job.deleted` / `backup.job.enabled` / `backup.job.disabled` | Gestión de Jobs (con `Details.revision` y los campos cambiados, sin `ClientPath`) | Usuario |
| `backup.job.run_requested` | «Ejecutar ahora» | Usuario |
| `backup.run.started` | Apertura de una Ejecución (no al reanudarla) | Dispositivo |
| `backup.run.finished` | Fin de una Ejecución, con estado, `EndReason` y `Stats` resumidos (es el resumen por Ejecución que Q43 dejaba a E4; **no** sustituye a `storage.version.created`, que sigue siendo una entrada por Versión) | Dispositivo / Usuario / Sistema |
| `backup.run.cancelled_by_superadmin` | El `superadmin` cancela una Ejecución de un Dispositivo que no es suyo (Q82). `SpaceId` = Espacio del `DeviceRoot` destino, `TargetId` = usuario del Dispositivo, `Details.deviceId` y `Details.reservedBytes` = lo que devuelve la liberación de la reserva (0 si ya estaba liberada) | Superadmin |
| `backup.deletion.pending` / `backup.deletion.confirmed` / `backup.deletion.rejected` / `backup.deletion.expired` | Borrados masivos | Sistema / Usuario |
| `backup.access.denied` | `403`, o `404` por recurso de otro Dispositivo, en un caso de uso de Backup (agregado con E3 0089) | Cualquiera |

Las Versiones creadas por una Ejecución se auditan en Storage, una por Versión (`storage.version.created`, Q43); los envíos a la papelera de `propagate`, con `storage.node.trashed`.

## 9. Ajustes

Expuestos por `IBackupSettings` (sección `Backup`), validados al arrancar.

> **Desde E5** ([ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md)): `MassDeletionMaxFiles`, `MassDeletionMaxPercent` y `MassDeletionMinSourceFiles` son ajustes de negocio que se guardan en Settings y se editan desde la PWA; la configuración solo los siembra ([settings.md §2](settings.md#2-catálogo-de-ajustes)).

| Ajuste | Por defecto | Rango | Origen |
|---|---|---|---|
| `ManifestBatchMaxEntries` | 1000 | 100–5000 | Usuario |
| `ManifestBatchMaxBytes` | 1 MiB | 64 KiB–8 MiB | Propuesta local (cifra del brief de E4) |
| `PlanMaxEntries` | 200 000 | 1000–2 000 000 | Propuesta local (cifra del brief de E4) |
| `PathMaxChars` / `PathMaxSegments` | 1024 / 64 | 256–4096 / 8–128 | Propuesta local (cifra del brief de E4) |
| `ProtocolRequestsPerMinute` | 60 por Dispositivo, solo `/api/backup/*` | 10–6000 | Usuario ([Q76](../research/05-preguntas-resueltas.md#q76), resuelta) |
| `TusRequestsPerMinute` | 600 por Dispositivo en tus y `/api/uploads/*`, sin contar los `PATCH` | 60–60 000 | Usuario ([Q76](../research/05-preguntas-resueltas.md#q76), resuelta; la cifra se revisa con S3, 0132) |
| `MaxRunsPerDevicePerDay` | 10 | 1–1000 | Propuesta local (elegida por el agente; no es una decisión del usuario) |
| `RunInactivityTimeout` | 6 h | 15 min–7 días | Propuesta local (elegida por el agente; no es una decisión del usuario); solo cuenta el progreso ([Q82](../research/05-preguntas-resueltas.md#q82)) |
| `MaxRunDuration` | 7 días | 1–30 días | Usuario ([Q82](../research/05-preguntas-resueltas.md#q82), resuelta) |
| `HashMismatchMaxAttempts` | 3 | 1–10 | Usuario |
| `RunIssueListMax` | 1000 | fijo | Usuario |
| `MassDeletionMaxFiles` / `MassDeletionMaxPercent` / `MassDeletionMinSourceFiles` | 100 / 20 % / 50 | 1–100 000 / 1–100 / 1–100 000 | Usuario ([Q75](../research/05-preguntas-resueltas.md#q75)) |
| `FutureMTimeTolerance` | 5 min | 0–24 h | Propuesta local |
| `OverdueFactor` | 3 | 2–20 | Propuesta local (el usuario dijo «N veces») |
| `MinIntervalMinutes` | 15 | 1–1440 | Propuesta local (mínimo de WorkManager, ADR-0010) |
| `MaxJobsPerDevice` / `MaxSourcesPerJob` | 20 / 20 | 1–200 / 1–200 | Propuesta local |
| `LinkBatchSize` / `LinkTimeBudget` | 200 / 20 s | 10–1000 / 1–60 s | Propuesta local |
| `PendingDeletionExpiryDays` | 14 | 1–90 | Propuesta local |
| `RunEntryRetentionDays` | 30 | 1–365 | Propuesta local |
| `ReservationExpiryMargin` | 1 h | 5 min–24 h | Propuesta local |
| `ReservationExtendInterval` | 15 min | 1–120 min | ingest.md §6; el Host lo pasa a Ingest (una sola fuente) |
| `ActivityWriteThrottle` / `LastContactWriteThrottle` | 60 s / 60 s | 1–600 s | Decisión local |
| `Maintenance` (intervalos de §6.12) | §6.12 | 1 min–7 días | Propuesta local |

Implementación (0126): `UseBackupRequestLimits` (`DeviceCloud.Api/Backup/RequestLimits.cs`) va tras la autenticación y el filtro de versión y antes de tus. Solo cuenta las Sesiones de Dispositivo (una Sesión de otro tipo recibe su 403 sin gastar cuota), con ventana fija de un minuto por `DeviceId` y un limitador por familia (protocolo y tus). La cifra se lee de los ajustes validados al crear la partición del Dispositivo. Rechaza con `429 rate_limited` y `Retry-After`.

Los límites de Ingest (tamaño de fichero, `PATCH`, caducidad, subidas simultáneas, staging) están en [ingest.md §8](ingest.md#8-ajustes) y se revisan con el spike S3 (issue 0132).

## 10. Seguridad

| Amenaza | Mitigación |
|---|---|
| Un Dispositivo (comprometido o con un agente defectuoso) escribe fuera de su `DeviceRoot` | Resolución de rutas por Nodos desde el origen (§2.4); nombres validados con las reglas de E2; autorización `write` en Storage con el alcance del Dispositivo (authorization.md §5.1, paso 3.3) |
| Un Dispositivo usa identificadores de otro (`jobId`, `runId`, `uploadId`) | Todo identificador se comprueba contra el `DeviceId` del principal; `404` sin revelar existencia; `uploadId` aleatorio de 128 bits; auditoría agregada |
| Un Dispositivo obtiene el contenido de otro usuario conociendo solo su hash (`link`) | Prueba de posesión: `link` solo si el usuario del Dispositivo ya tiene una Versión con ese Blob; si no, `upload` (el almacenamiento sigue deduplicando) ([Q71](../research/05-preguntas-resueltas.md#q71), [ADR-0026](../adr/0026-link-solo-con-prueba-de-posesion.md)) |
| Un Dispositivo comprueba si existe un fichero de otro usuario (respuesta `link` frente a `upload`) | La misma regla: la respuesta solo depende de las Versiones de su usuario y de su propio `DeviceRoot` |
| Una Sesión `Device` intenta crear o editar Jobs, o ejercer acciones sensibles | `InteractiveSession` en la gestión; acciones sensibles denegadas por Authorization (Q49) |
| Un Dispositivo borra masivamente el backup | Solo `File` bajo el origen del Job; papelera recuperable; umbral de borrado masivo con confirmación humana (§2.6) |
| Escalada por la elección del destino | `backup.manage` + `write` del usuario sobre el destino; el `DeviceRoot` se crea con `IDeviceRootProvisioning`, que vuelve a exigirlo; el Dispositivo escribe como su usuario (⊆ permisos del usuario); `backup.manage` se vuelve a comprobar al abrir cada Ejecución |
| Denegación de servicio: planes enormes, muchas peticiones, muchas Ejecuciones | Límites de §9; `413` y `429` con `Retry-After`; los límites de peticiones (protocolo y tus) se aplican después de autenticar, por `DeviceId`; el límite diario de Ejecuciones es atómico (§6.3) |
| Una Ejecución mantenida viva para retener cuota | Solo el progreso cuenta como actividad, `MaxRunDuration` la cierra y el `superadmin` puede cancelarla desde la PWA ([Q82](../research/05-preguntas-resueltas.md#q82)). Cancelar solo libera la reserva de esa Ejecución: el agente puede volver a abrir otra y reservar de nuevo. Para un efecto duradero, el superadmin ajusta la cuota del Espacio o del usuario, o revoca el Dispositivo |
| Denegación de servicio por staging | Ver [ingest.md §9](ingest.md#9-seguridad) |
| Versión antigua o desconocida del protocolo | `426 protocol_unsupported` con la versión mínima ([protocolo-backup.md §2](protocolo-backup.md#2-versionado)) |
| Fuga de rutas locales del Dispositivo | `ClientPath` nunca se audita ni aparece en eventos ni en informes |

## 11. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Dónde |
|---|---|---|
| Dominio | Validación de Jobs, orígenes, pautas (tabla de casos de cron simple, intervalo mínimo, zona horaria) y filtros; **propiedad** del intervalo nominal del cron (nunca menor que el hueco real mínimo); máquina de estados de la Ejecución (transiciones válidas e inválidas); clave normalizada de rutas (propiedad: idempotente, `..` siempre inválido, dos rutas con la misma clave colisionan); umbral de borrado masivo | `tests/Unit` |
| Aplicación | Cada caso de uso con fakes de puertos y de las fachadas de Storage, Ingest, Identity y Authorization: camino feliz, cada código de error, permiso denegado y auditoría; idempotencia de lotes, cierre, `replan` y `complete`; manejadores de eventos idempotentes | `tests/Unit` |
| Integración | Repositorios y migraciones con PostgreSQL; índice único de Ejecución activa bajo concurrencia; protocolo completo por HTTP con `WebApplicationFactory` + PostgreSQL + FileSystem y el **cliente tus de pruebas** (issue 0115); trabajos periódicos; manejadores de eventos de Identity e Ingest | `tests/Integration` |
| Concurrencia y propiedades | **Reserva de cuota** frente a commits, caducidad, liberación, recálculo y GC (issue 0129, modelo con CsCheck); intercalados de §6.13 con ganchos de pausa (issues 0130, plan, y 0134, subidas y finalización) y casos de seguridad y abuso C10–C12 (issue 0133) | `tests/Integration` |
| Contrato | Suites de `IUploadStagingStore` y del protocolo tus (ingest.md §10) | `tests/Contracts` |
| Arquitectura | `Backup.Domain` sin EF Core ni ASP.NET Core; Backup solo usa los `Contracts` de otros módulos; Ingest no referencia `Backup.Contracts`; `Shared/DeviceCloud.Contracts` no referencia código de servidor | `tests/Architecture.Tests` |
| E2E | Ninguno en E4 (sin pantallas). E5 cubre la PWA; E6 y E7, los agentes contra el servidor en contenedor | - |

## 12. Cambios en otros módulos

### 12.1 Storage (issues 0100–0103)
E4 amplía el contrato de Storage con cambios mínimos y enlazados en [storage.md](storage.md):
- **Reserva de cuota** ([storage.md §2.7](storage.md#27-reservas-de-cuota-e4)): tabla `QuotaReservation`, columna `UsageCounter.ReservedBytes`, regla de admisión con lo reservado, nivel 5 bis del orden global de bloqueos, `ReserveQuotaAsync`, `ExtendQuotaReservationAsync`, `ReleaseQuotaReservationAsync`, `ListActiveQuotaReservationsAsync` y los campos `QuotaReservationId` y `ReservedShareBytes` de `CommitVersionRequest` (0100, 0101); caducidad, recálculo y liberación al eliminar un Espacio (0102).
- **Consultas y operaciones para el protocolo** (0103): `GetCurrentFilesAsync` (Versión actual por ruta relativa, en lote), `IsBlobLinkableAsync` (prueba de posesión), `TrashFileUnderAsync` (papelera acotada a un subárbol, comprobada bajo bloqueo), `CountActiveFilesUnderAsync` y `ValidateName` (reglas de nombres de E2 para otros módulos).

### 12.2 Authorization
Sin cambios de contrato. `IDeviceReachContributor` (authorization.md §3.3) se queda sin implementaciones: el alcance del Dispositivo sobre los destinos de sus Jobs ya lo dan sus `DeviceRoot` (§2.2). Se anota en authorization.md.

### 12.3 Identity
Un cambio aditivo: el resumen de `IIdentityQueries.GetDeviceSummaryAsync` incluye `RelinkedAt` (0122, §6.11). Backup usa además los eventos `DeviceRevoked` y `UserDeactivated` que ya prevé identity.md §7.1.

## 13. Dependencias abiertas

| Pregunta | Efecto en E4 |
|---|---|
| [Q71](../research/05-preguntas-resueltas.md#q71) | Resuelta ([ADR-0026](../adr/0026-link-solo-con-prueba-de-posesion.md)): `link` solo con prueba de posesión del usuario (0103 y 0112) |
| [Q72](../research/05-preguntas-resueltas.md#q72) | Resuelta: reutilizar el `DeviceRoot` existente del Espacio y avisar (`deviceRootReused`, `deviceRootPath`), autorizando el Job con la semántica del Dispositivo (0109) |
| [Q73](../research/05-preguntas-resueltas.md#q73) | Resuelta: `write` además de `backup.manage` al crear o cambiar el destino (0109) |
| [Q74](../research/05-preguntas-resueltas.md#q74) | Resuelta: solo el propietario del Dispositivo gestiona sus Jobs; el `superadmin` y el admin gestor solo leen, salvo la cancelación de Q82 (0109 y 0127) |
| [Q75](../research/05-preguntas-resueltas.md#q75) | Resuelta, cambia lo especificado: más de 100 borrados, o más del 20 % de un origen con al menos 50 ficheros; si se supera, quedan pendientes todos los borrados de la Ejecución (0104 y 0121) |
| [Q76](../research/05-preguntas-resueltas.md#q76) | Resuelta: límite aparte para tus y `/api/uploads/*` (600 por minuto, sin contar los `PATCH`); la cifra se revisa con S3 (0126, 0132) |
| [Q77](../research/05-preguntas-resueltas.md#q77) | Resuelta: 8 subidas abiertas y 20 GiB de staging por Dispositivo, a revisar con S3 (0115, 0132) |
| [Q78](../research/05-preguntas-resueltas.md#q78) | Resuelta: `CompletedWithErrors` limpia el atraso solo si se confirmó algún `link` o subida, o si todo era `unchanged` y nada terminó en `denied` (0119 y 0125) |
| [Q79](../research/05-preguntas-resueltas.md#q79) | Resuelta: metadatos de ADR-0012 obligatorios en la creación de la subida (0115) |
| [Q80](../research/05-preguntas-resueltas.md#q80) | Resuelta: la parte reservada no se vuelve a comprobar aunque baje la cuota (0101) |
| [Q81](../research/05-preguntas-resueltas.md#q81) | Resuelta: la [arquitectura §5.5b](../research/03-arquitectura-propuesta.md#55b-cuotas-y-miniaturas) describe ya el plan con reserva y el `507` previo |
| [Q82](../research/05-preguntas-resueltas.md#q82) | Resuelta: solo el progreso cuenta como actividad y `MaxRunDuration` de 7 días (0123); el `superadmin` puede cancelar cualquier Ejecución en Sesión `Pwa` y el propietario del Espacio no (0127) |
| [Q83](../research/05-preguntas-resueltas.md#q83) | Resuelta: los borrados masivos pendientes solo los ve el propietario (0121); el superadmin y el admin gestor ven el contador `deletionPending` del informe |
| [Q84](../research/05-preguntas-resueltas.md#q84) | Resuelta: la consulta de las Ejecuciones activas con reserva por Espacio o usuario, para que el superadmin sepa cuáles cancelar, la especifica E5 con la pantalla de cuotas; E4 no cambia |
| Spike S3 (0005, 0006) | Revisar los límites de tus y staging con la medición real (issue 0132) |
| E5 (§14) | [Q84](../research/05-preguntas-resueltas.md#q84) se especifica en §14.1; panel de salud en §14.2; formato de los orígenes en §14.3 |

## 14. Ampliaciones de E5

> **Ampliado por E5** (issues [0148](../../issues/05-pwa/0148-validar-el-formato-de-las-rutas-de-los-origenes-de-un-job.md), [0149](../../issues/05-pwa/0149-consultar-las-ejecuciones-activas-con-reserva-de-cuota.md) y [0150](../../issues/05-pwa/0150-exponer-los-datos-del-panel-de-salud.md)). Las pantallas de Jobs, Ejecuciones, informes y borrados masivos usan la API de §7.1 sin cambios ([pwa.md](pwa.md)).

### 14.1 Ejecuciones activas con reserva de cuota (Q84)

Decisión del usuario (Q84, 2026-11-07): consulta de las Ejecuciones activas con reserva de cuota por Espacio y por usuario, solo del superadmin en Sesión `Pwa`, en la pantalla de cuotas, con acceso a cancelar (Q82).

- `GET /api/admin/backup/active-reservations?spaceId=&userId=` (como mucho uno de los dos, si no `400 invalid_query`; sin ninguno, todas). Solo superadmin en Sesión `Pwa`: `403 interactive_session_required` o `403 superadmin_required` (código común de E5, [settings.md §6](settings.md#6-casos-de-uso)), auditado como `backup.access.denied`. Un `admin` no la ve, tampoco para sus Espacios asignados (decisión del usuario: solo superadmin).
- Caso de uso `ListActiveReservations`: pide a Storage las reservas `Active` del ámbito (`IStorageQueries.ListActiveQuotaReservationsByScopeAsync(spaceId?, userId?)`, aditivo, [storage.md §12.8](storage.md#128-cambios-de-contrato-y-api-de-e5)), se queda con las de titular `BackupRun` y las completa con la Ejecución (estado, Job, Dispositivo, inicio, última actividad) y los nombres del usuario y del Dispositivo (`IIdentityQueries`). Nunca devuelve `clientPath`.
- Respuesta: `200 {items: [{runId, jobId, jobName, deviceId, deviceName, userId, userName, spaceId, spaceName, runState, startedAt, lastActivityAt, reservedBytes, remainingBytes, expiresAt}], totals: {remainingBytes}}`, ordenada por `remainingBytes` descendente. Una reserva cuya Ejecución ya terminó o no existe (la libera `ReconcileReservations` en su siguiente pasada, §6.12) aparece con `runState: "orphan"` y sin acción de cancelar **(decisión local)**.
- Cancelar: la PWA usa `POST /api/backup/runs/{id}/cancel` (0127, Q82), que ya audita `backup.run.cancelled_by_superadmin` y libera la reserva. Cancelar no impide que el agente abra otra Ejecución (Q84): la pantalla lo recuerda y enlaza la cuota del Espacio o del usuario y la revocación del Dispositivo.
- Consultar no se audita (lectura).

### 14.2 Panel de salud: backups

Decisión del usuario: panel de salud solo para el superadmin, sin réplica (E10 añade sus errores): disco del almacén de Blobs y del staging, trabajos de mantenimiento, últimos backups y Jobs atrasados por Dispositivo. Cada módulo expone su parte y la PWA las compone **(decisión local: sin un módulo de salud nuevo)**: Storage en [storage.md §12.7](storage.md#127-capacidad-del-almacén-de-blobs-panel-de-salud), Ingest en [ingest.md §12.11](ingest.md#1211-panel-de-salud-staging) y Backup aquí.

- `GET /api/admin/health/backup?includeRevoked=false` (superadmin en Sesión `Pwa`, mismos `403`): `200 {devices: [{deviceId, deviceName, platform, status, userId, userName, lastContactAt?, jobs: [{jobId, name, enabled, lastRun?: {runId, state, startedAt, finishedAt?}, lastSuccessfulRunAt?, overdueSince?}]}], overdueJobs, maintenance: [{kind, lastRun?: {startedAt, finishedAt?, status}, running}]}`. Dispositivos de todos los usuarios (`IIdentityQueries.ListActiveDevicesAsync` y, con `includeRevoked`, también los revocados), ordenados por el Job atrasado más antiguo y después por `lastContactAt`.
- Sin `clientPath` ni rutas. Lectura sin auditoría.
- Fachada: `IBackupQueries` (§3.2) gana `GetHealthAsync()` (aditivo) para que el caso de uso no dependa del adaptador de entrada.
- **Implementado en 0150**: `platform` va en minúsculas y `status` es `active`, `relink_required` o `revoked`. A igualdad de orden, primero los Dispositivos que nunca han conectado y luego por nombre e Id; los Jobs van por nombre. `overdueJobs` cuenta los Jobs listados con `overdueSince`. `maintenance` lleva todos los trabajos de Backup con su última ejecución. Las Ejecuciones se leen en bloque (una por Job), los Dispositivos y usuarios por páginas de 500. La denegación se audita con la acción de acceso denegado de Backup.

### 14.3 Formato de las rutas de los orígenes

Decisión del usuario: los orígenes de un Job son rutas del Dispositivo **escritas a mano** con validación de formato; el agente informa en la siguiente Ejecución si no existen; E6 y E7 podrán añadir un selector.

- `CreateJob` y `UpdateJob` validan `ClientPath` según la **plataforma** del Dispositivo (`IIdentityQueries.GetDeviceSummaryAsync`) y responden `400 invalid_client_path` con `{source, platform, reason}` **(reglas: decisión local)**. `reason` es `invalid_format` en todos los casos salvo el de las rutas de red (`network_path_not_supported`, Q100):
  - Común: de 1 a `PathMaxChars` (1024) caracteres; sin NUL ni caracteres de control; sin segmentos `.` ni `..`.
  - `Windows`: absoluta con letra de unidad (`C:\…`); sin `< > " | ? *` ni `:` fuera de la unidad; `\` o `/` como separador.
  - **Cambio de Q100** (decisión del usuario, 2026-11-09): las **rutas UNC** (`\\servidor\recurso\…` o `//servidor/recurso/…`, con cualquier mezcla de `\` y `/`) se **rechazan** con `reason: "network_path_not_supported"`, porque las unidades de red quedan fuera del MVP del agente PC. Esta comprobación va **antes** que las de formato, para que la PWA pueda explicar el motivo. Las rutas del espacio de nombres de Windows (`\\?\…`, `\\.\…`, incluido `\\?\UNC\…`) siguen dando `invalid_format`, como antes (tienen `?` o un segmento `.`). Las **letras de unidad de red** (`Z:\…`) y los **montajes de red de Linux** no se pueden distinguir en el servidor: el agente los omite con `client_source_unsupported` ([agente-pc.md §4.7](agente-pc.md#47-borrados-y-salvaguardas-de-los-orígenes)). En `UpdateJob` se validan todos los orígenes del cuerpo, así que un Job que ya tuviera una ruta UNC (creado antes de este cambio) solo se puede editar cambiando ese origen; mientras tanto, el agente lo sigue omitiendo sin borrados **(decisión local)**.
  - `Linux`: absoluta (empieza por `/`).
  - `Android`: absoluta (`/storage/…`, `/sdcard/…`) o URI `content://` del Storage Access Framework (para el selector de E7).
- El servidor no sabe si la ruta existe: el agente lo informa al cerrar la Ejecución con la incidencia reservada `client_source_not_found` (gravedad `Error`, con el nombre del origen y sin la ruta), dentro de los `client_*` de §2.7. La anota [protocolo-backup.md §6](protocolo-backup.md#6-reglas-para-el-agente) para E6 y E7.
- `ClientPath` sigue sin auditarse ni aparecer en eventos ni informes (§10).
- **Tabla de casos compartida**: [`tests/TestData/client-path-cases.json`](../../tests/TestData/client-path-cases.json) es una lista de `{platform, path, result, reason}` (`result`: `valid` o `invalid`). La lee entera el test de dominio de `ClientPathRule` (0148) y la debe leer el test de la PWA (0169); un caso nuevo se añade ahí. La longitud máxima que aplica el servidor es la menor entre `PathMaxChars` y 1024, que es lo que admite la columna `ClientPath`.

### 14.4 Eventos de Ingest
`UploadCommitted` y `UploadFailed` ganan `Kind` (ingest.md §12.2); los manejadores de Backup ignoran los de `Kind = Interactive`.

### 14.5 Jobs cuyo destino se mueve a otro Espacio
Revisión del PR #12 (N6). Con E5 un Nodo puede cambiar de Espacio ([storage.md §12.1](storage.md#121-mover-nodos-entre-espacios-q38)), pero ni un `DeviceRoot`, ni lo que contiene, ni lo que lo contiene, y tampoco se mueve nada hacia dentro de uno (regla 2 y decisión del usuario D4). Por eso:
- `DeviceRootNodeId` y `BackupJob.SpaceId` (el Espacio de ese `DeviceRoot`) nunca quedan desfasados: **no hace falta un manejador de `NodeMoved` en Backup**.
- `TargetFolderNodeId` solo puede acabar en otro Espacio en el caso de Q72 (el `DeviceRoot` reutilizado está fuera de la carpeta elegida). Backup no lo usa para escribir ni para autorizar Ejecuciones (usa `DeviceRootNodeId`); solo lo muestra y, al editar el Job con un destino nuevo, vuelve a autorizar como en la creación. La PWA muestra la carpeta con su ruta actual (o «…» si ya no es legible).

### 14.6 `targetFolderId` y la regla del `404`
Revisión del PR #12 (N4): en `CreateJob` y `UpdateJob`, si se deniega `backup.manage` o `write` sobre `targetFolderId` y el usuario tampoco tiene `read` sobre esa carpeta, la respuesta es `404 node_not_found` en lugar de `403 node_action_denied` ([storage.md §12.2](storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55), Q90). Lo implementa 0148.

## 15. Ampliaciones de E6

> **Ampliado por E6** (2026-11-09; issues [0179](../../issues/06-agente-pc/0179-guardar-el-limite-de-ancho-de-banda-de-subida-de-cada-dispositivo.md), [0180](../../issues/06-agente-pc/0180-registrar-la-version-del-agente-en-el-estado-del-dispositivo.md), [0181](../../issues/06-agente-pc/0181-publicar-el-catalogo-de-versiones-y-los-paquetes-del-agente.md), [0184](../../issues/06-agente-pc/0184-listar-los-deviceroot-su-contenido-y-sus-versiones-para-restaurar.md) y [0185](../../issues/06-agente-pc/0185-descargar-el-contenido-de-una-version-para-restaurar.md)). Lo operativo del Dispositivo vive en Backup (Q18), así que el límite de ancho de banda, la versión del agente, el catálogo de paquetes y los endpoints de restauración del protocolo van aquí **(decisión local)**. El agente está en [agente-pc.md](agente-pc.md) y el contrato, en [protocolo-backup.md §8](protocolo-backup.md#8-ampliaciones-de-e6).

### 15.1 Ajustes del Dispositivo: límite de ancho de banda

Decisión del usuario: límite de ancho de banda de **subida** opcional **por Dispositivo**, configurable desde la PWA.

```
DeviceBackupSettings(DeviceId PK, UserId, UploadBandwidthLimitBytesPerSecond?, Version,
                     UpdatedAt, UpdatedByUserId)
     -- sin fila = sin límite; Version: +1 en cada cambio (If-Match y ETag de los Jobs)
```

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/backup/devices/{deviceId}/settings` | - | `200 {uploadBandwidthLimitBytesPerSecond, version}` | `403 interactive_session_required`, `404 device_not_found` |
| `PUT /api/backup/devices/{deviceId}/settings` | `If-Match: "<version>"`, `{uploadBandwidthLimitBytesPerSecond: null \| entero}` | `204` | `400 invalid_bandwidth_limit`, `403 interactive_session_required`, `403 device_settings_not_manageable`, `404 device_not_found`, `409 device_not_active`, `412 revision_mismatch`, `428 revision_required` |

- **Leer**: el propietario, y el `superadmin` o el `admin` que gestiona al usuario, en Sesión `Pwa` (como los Jobs, §5.1).
- **Cambiar**: solo el **propietario** del Dispositivo en Sesión `Pwa` (como la gestión de Jobs, [Q74](../research/05-preguntas-resueltas.md#q74)). Quien puede leerlo pero no es el propietario (superadmin, admin gestor) recibe `403 device_settings_not_manageable`, como `run_not_manageable`; cualquier otro, `404 device_not_found` **(decisión local)**. Un Dispositivo revocado: `409 device_not_active` (en `relink_required` sí se puede).
- **Rango** (**propuesta local**): `null` (sin límite) o de 65 536 (64 KiB/s) a 1 073 741 824 (1 GiB/s) bytes por segundo; fuera, `400 invalid_bandwidth_limit`.
- **Entrega al agente**: `GET /api/backup/device/jobs` devuelve `device.uploadBandwidthLimitBytesPerSecond` y su `ETag` incluye `DeviceBackupSettings.Version` ([protocolo-backup.md §8.1](protocolo-backup.md#81-ajustes-del-dispositivo-en-la-respuesta-de-jobs)); el agente lo recoge en su siguiente consulta (como mucho `JobsPollInterval`, 5 min).
- **Aplicación**: la hace el agente sobre sus subidas tus; el servidor no limita el ancho de banda **(decisión local)**.
- Auditoría `backup.device_settings.updated` con el valor anterior y el nuevo (§15.6).

### 15.2 Versión del agente

Decisión del usuario: el agente informa de su versión y la PWA la muestra.

- `DeviceBackupState` gana `AgentProduct?`, `AgentVersion?`, `AgentOs?`, `AgentArch?`, `AgentReportedAt?`, `LastProtocolRejectedAt?` y `LastRejectedProtocolVersion?` (aditivo). La cabecera `DeviceCloud-Agent` ([protocolo-backup.md §8.2](protocolo-backup.md#82-versión-del-agente)) se guarda en la misma escritura limitada de `LastContactAt` (§6.2), y además en cuanto cambia la versión.
- El filtro de versión del protocolo (0108), al responder `426`, anota `LastProtocolRejectedAt`, la versión rechazada y la cabecera `DeviceCloud-Agent` del Dispositivo (como mucho una escritura por minuto), para que la PWA pueda decir «este agente necesita actualizarse» aunque el agente ya no pueda usar el protocolo **(decisión local)**.
- `GET /api/backup/devices/{deviceId}/status` (§7.1) y `IBackupQueries.GetDeviceSummaryAsync` ganan `agent: {product, version, os, arch, reportedAt}?`, `latestAgentVersion?` (del catálogo de §15.3 para su producto, sistema y arquitectura), `updateAvailable` (SemVer: la del catálogo es mayor que la del agente) y `protocolRejectedAt?` (aditivo). `GET /api/admin/health/backup` (§14.2) gana `agent`, `agentVersion`, `updateAvailable` y `protocolRejectedAt` por Dispositivo.
- Un Dispositivo que solo ha recibido `426` no tiene último contacto: `lastContactAt` y `protocolVersion` son nulos.

### 15.3 Catálogo de versiones y paquetes del agente

Decisión del usuario: como el APK de ADR-0010, el servidor sirve los instaladores de la versión compatible; la instalación la hace el usuario.

- **Origen de los paquetes** ([Q99](../research/05-preguntas-resueltas.md#q99), confirmada por el usuario el 2026-11-09): la imagen del servidor lleva los paquetes de **su misma versión** en `Agent:PackagesPath` (`/app/agent-packages` por defecto), con un `release-manifest.json` que genera el pipeline de release (0209):
  ```json
  { "version": "1.4.2", "publishedAt": "2026-11-20T10:00:00Z", "protocol": { "current": 1, "minimum": 1 },
    "packages": [ { "product": "devicecloud-agent-pc", "os": "windows", "arch": "x64", "kind": "msi",
                    "fileName": "devicecloud-agent-1.4.2-x64.msi", "size": 71234567,
                    "sha256": "sha256:9f86d0…",
                    "signatureFileName": "devicecloud-agent-1.4.2-x64.msi.minisig" } ] }
  ```
- **Firma** (decisión del usuario U3, 2026-11-09, revisión del PR #14; resuelve Q98): cada paquete lleva su firma minisign (`.minisig`), que también se sirve por `GET /api/agent-releases/packages/{signatureFileName}` y aparece en el catálogo como `signatureUrl`. El servidor **no** verifica firmas ni es la fuente de confianza de la clave pública (un servidor comprometido podría cambiar ambas cosas): la clave pública fija está en la documentación, en el `install.sh` y en el agente, y la PWA la muestra para comodidad. El SHA-256 del catálogo solo sirve para detectar corrupción.
- **Pipeline** (0209): el `release.yml` construye los tres paquetes, genera el manifiesto y firma también el manifiesto (`release-manifest.json.minisig`, que el servidor ignora). Entran en la imagen con el contexto de construcción `agent-packages` (vacío por defecto: catálogo vacío) y la clave pública se configura solo en `installers/agent-signing-key.pub`. Ver [release-signing.md](../setup/release-signing.md).
- Puerto `IAgentReleaseCatalog` en `Backup.Application` (`GetAsync`, `OpenPackageAsync(fileName)`) con el adaptador `FileSystemAgentReleaseCatalog` en `Backup.Infrastructure`. Al arrancar, valida el manifiesto y **recalcula el SHA-256** de cada paquete (una vez, en segundo plano); un paquete que no existe o no coincide se **excluye** del catálogo, se registra como error y aparece en el panel de salud **(decisión local)**: `GET /api/admin/health/backup` gana `agentPackageWarnings: [{fileName, reason}]` (`reason`: `missing`, `mismatch` o `invalid`; con un manifiesto ilegible, `fileName` es `release-manifest.json`). Los cambios en el directorio requieren reiniciar. `latestAgentVersion` es `null` si el catálogo no tiene un paquete del producto, sistema y arquitectura del agente. Sin manifiesto (desarrollo), el catálogo está vacío.
- `GET /api/agent-releases`: `200 {version, publishedAt, protocol: {current, minimum}, packages: [{product, os, arch, kind, fileName, size, sha256, downloadUrl, signatureUrl}], signingPublicKey}` con `downloadUrl = /api/agent-releases/packages/<fileName>` y `signingPublicKey` = la clave pública de minisign configurada en `Agent:SigningPublicKey` (solo para mostrarla). No exige `DeviceCloud-Protocol`.
- `GET /api/agent-releases/packages/{fileName}`: el fichero, con `application/octet-stream`, `Content-Disposition: attachment`, `X-Content-Type-Options: nosniff`, `ETag` = su hash, `Content-Length` y `Range`. `fileName` tiene que coincidir **exactamente** con una entrada del catálogo (nunca se concatena con una ruta): si no, `404 package_not_found`.
- **Quién** ([Q97](../research/05-preguntas-resueltas.md#q97), confirmada por el usuario el 2026-11-09): cualquier usuario con Sesión `Pwa` o Sesión `Device`; un Token o una Sesión `OAuthClient` reciben `403 session_kind_not_allowed`, y sin sesión, `401`. La PWA descarga con `fetch` y la cabecera `Authorization` y guarda el fichero desde un `Blob` (sin tickets de descarga: no es contenido de usuario) **(decisión local)**.
- **Límites** (**propuesta local**): `AgentPackageDownloadsPerMinute` (10 por usuario o Dispositivo) en la descarga (`429 rate_limited` con `Retry-After`). Consultar el catálogo cuenta en el límite general de la API.
- Lectura sin auditoría; el rechazo `403` se audita como `backup.access.denied`, como en el resto de Backup.
- E7 reutiliza el catálogo para el APK (`kind: "apk"`, `product: "devicecloud-android"`) sin cambiar el contrato.

### 15.4 Restauración desde el agente

Decisión del usuario y [ADR-0032](../adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md): el agente restaura por CLI, solo desde los `DeviceRoot` de su Dispositivo, de cualquier Versión.

**¿Lo permite ya la autorización?** Sí, y ya lo limita: una Sesión `Device` solo alcanza el subárbol de sus `DeviceRoot` (más las raíces de `IDeviceReachContributor`, que no tiene implementaciones), se evalúa como su usuario y nunca ejerce acciones sensibles ([authorization.md §5.1](authorization.md#51-pasos), paso 3; [§15](authorization.md#15-ampliaciones-de-e6)). `read` e `history` no son sensibles. Lo que falta es un contrato del protocolo (los DTOs de la API REST de Storage no están en `Shared/DeviceCloud.Contracts`) y un límite que no dependa de que `IDeviceReachContributor` siga vacío: eso añade E6. Además, por decisión del usuario U1 (2026-11-09, revisión del PR #14), la API REST de Nodos y Storage se **cierra** a las Sesiones `Device` (issue 0217): estos endpoints son la única vía de lectura de un Dispositivo.

**Papelera** (decisión del usuario U2, 2026-11-09; resuelve Q103): con `includeTrash`, `ListRestoreEntries` y `ListRestoreVersions` incluyen los Nodos en la papelera que cuelgan de un `DeviceRoot` activo del Dispositivo, y `OpenRestoreContent` descarga sus Versiones; nada sale de la papelera. Sin `includeTrash`, un Nodo en la papelera responde `404` como hasta ahora.

> **Ampliado por [ADR-0039](../adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md) y [ADR-0041](../adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md)**: además, la Sesión `Device` usa el *feed* de avisos del canal Android de su propio Dispositivo (E9) y las rutas del export en el PC, `/api/replication/device/*` (E10). Nota de la auditoría de coherencia del 2026-11-24 (I12): la Sesión `Device` no se limita al protocolo de backup y a la restauración.

Casos de uso nuevos (Sesión `Device`; si no, `403 device_session_required`), en `Backup.Application`:

| Caso de uso | Qué hace | Errores |
|---|---|---|
| `ListRestoreRoots` | `IStorageQueries.ListDeviceRootIdsAsync(deviceId)` y, de cada uno, su ubicación (`GetNodeLocationAsync`): solo los **activos**, con el nombre del Espacio; los que el Dispositivo ya no puede leer (`read` retirado) no se listan | - |
| `ListRestoreEntries` | Comprueba que `rootNodeId` es uno de los `DeviceRoot` activos del Dispositivo; resuelve `path` segmento a segmento con `IStorageRestoreReads.ResolvePathAsync` y lista con `ListAsync` ([storage.md §13](storage.md#13-ampliaciones-de-e6)) | `404 node_not_found`, `400 invalid_path`, `400 invalid_cursor`, `400 invalid_at` |
| `ListRestoreVersions` | Comprueba que el `File` está en el subárbol de un `DeviceRoot` activo del Dispositivo (`IsInSubtreeAsync`) y llama a `ListVersionsAsync`; sin `read` responde `node_not_found` también si el Nodo no es un `File`, y si al montar la ruta ya no cuelga de ningún `DeviceRoot`, `node_not_found`. La auditoría de un `node_not_found` solo nombra el Nodo si existe | `404 node_not_found`, `400 not_a_file` |
| `OpenRestoreContent` | `IStorageQueries.GetVersionNodeIdAsync(versionId)` (aditivo); comprueba el subárbol igual (para un Nodo en la papelera, que cuelga de un `DeviceRoot` activo por su padre original); `OpenVersionAsync` con el principal del Dispositivo (`read` o `history`) | `404 version_not_found`, `416`, `429 too_many_downloads` |

- La comprobación del `DeviceRoot` va **antes** de la autorización de Storage y, si falla, responde `404` igual que «no existe», y se audita `backup.access.denied` (agregado). Así el límite es explícito aunque algún día exista una implementación de `IDeviceReachContributor` **(decisión local)**.
- `at`: fecha RFC 3339 no futura (`400 invalid_at`).
- **Límites**: el listado y las Versiones cuentan en `ProtocolRequestsPerMinute`; el contenido, en la partición nueva `RestoreRequestsPerMinute` del limitador de 0126, con la puerta en memoria `MaxConcurrentRestoreDownloadsPerDevice` (el servidor es un único proceso, como la de los `PATCH` de Ingest). `GET /api/backup/protocol` publica ambos en `limits` (aditivo).
- **Auditoría**: la descarga de contenido se audita como `backup.restore.content_read` **agregada** con el mecanismo de E3 (authorization.md §8.3) por Dispositivo y `DeviceRoot` y ventana, con el número de descargas y de bytes (no una entrada por fichero) **(decisión local)**. Listar no se audita.
- Solo lectura: ningún caso de uso cambia nada en Storage ni en Backup, ni cuenta como progreso de una Ejecución.

### 15.5 Ajustes de E6

En configuración (sección `Backup`; no son ajustes de negocio) **(propuestas locales)**:

| Ajuste | Por defecto | Rango |
|---|---|---|
| `RestoreRequestsPerMinute` | 600 por Dispositivo | 60–60 000 |
| `MaxConcurrentRestoreDownloadsPerDevice` | 4 | 1–16 |
| `RestoreListingPageMax` | 1000 | 100–1000 (el protocolo fija `limit` ≤ 1000, [protocolo-backup.md §8](protocolo-backup.md); el rango no puede superar ese techo) |
| `Agent:PackagesPath` | `/app/agent-packages` | ruta |
| `Agent:SigningPublicKey` | la clave pública de minisign del proyecto (U3) | clave minisign; solo se muestra |
| `AgentPackageDownloadsPerMinute` | 10 por usuario o Dispositivo | 1–600 |
| Límite de ancho de banda del Dispositivo | `null`; 64 KiB/s–1 GiB/s | fijo (validación del dominio) |

### 15.6 Auditoría de E6

| Acción | Cuándo | Principal |
|---|---|---|
| `backup.device_settings.updated` | El propietario cambia el límite de ancho de banda (`Details.old`, `Details.new`) | Usuario |
| `backup.restore.content_read` | Descargas de contenido para restaurar, agregadas por Dispositivo, `DeviceRoot` y ventana (`Details.count`, `Details.bytes`) | Dispositivo |
| `backup.access.denied` | Ya existía; ahora también un Nodo o Versión fuera de los `DeviceRoot` del Dispositivo en los endpoints de restauración, o un `PUT` de ajustes sin permiso | Cualquiera |

La desvinculación desde el agente se audita en Identity (`identity.device.unlinked`, [identity.md §13](identity.md#13-ampliaciones-de-e6)).

### 15.7 Tests de E6

| Capa | Qué se prueba | Issue |
|---|---|---|
| Aplicación | Ajustes del Dispositivo (propietario, admin gestor, ajeno, revocado, rango, `If-Match`); versión del agente (cabecera válida, mal formada, `426`); catálogo (manifiesto válido, paquete que falta o no coincide, nombre fuera del catálogo); restauración (raíz ajena, Nodo fuera de los `DeviceRoot`, en la papelera, sin `history`, `at`) | 0179–0181, 0184, 0185 |
| Integración | Endpoints con Sesiones `Device` de dos Dispositivos y Sesiones `Pwa`; `ETag` de los Jobs al cambiar el límite; descarga con `Range` y límites; auditoría agregada | 0179–0185 |
| E2E | El agente real contra el servidor en contenedor | 0212 |

## 16. Ampliaciones de E7

> **Ampliado por E7** (2026-11-10; issues [0221](../../issues/07-app-android/0221-admitir-la-app-android-en-la-version-del-agente-el-catalogo-y-las-incidencias.md) y [0252](../../issues/07-app-android/0252-construir-firmar-y-publicar-el-apk-en-la-release-y-en-la-imagen.md)). La app Android ([app-android.md](app-android.md)) usa el protocolo de E4 y sus ampliaciones de E6 sin cambios de fondo: un Dispositivo Android es un Dispositivo más (`Platform = Android`). Solo se amplían, de forma aditiva, los valores de la versión del agente, el catálogo y las incidencias del cliente. Los Jobs, las Ejecuciones, el límite de subida y la API cerrada a las Sesiones `Device` (U1) no cambian.

### 16.1 Versión del agente

La cabecera `DeviceCloud-Agent` ([protocolo-backup.md §8.2](protocolo-backup.md#82-versión-del-agente)) admite además, para `devicecloud-android`, las arquitecturas **`arm`** (`armeabi-v7a`) y **`x86`** (`x86`), y `x64` (`x86_64`) y `arm64` (`arm64-v8a`) como hasta ahora; `<sistema>` = `android`. Ejemplo: `devicecloud-android/1.0.0 (android; arm64)`. El parser de 0180 acepta los valores nuevos (aditivo; uno desconocido se sigue ignorando como mal formado) **(decisión local)**.

### 16.2 La app Android en el catálogo

- El `release-manifest.json` y `GET /api/agent-releases` ([§15.3](#153-catálogo-de-versiones-y-paquetes-del-agente)) incluyen el APK como un paquete más: `product: "devicecloud-android"`, `os: "android"`, `arch: "universal"`, `kind: "apk"`, con su `.minisig` (decisión del usuario: el APK también se firma con minisign). Campos **opcionales nuevos** del paquete, solo para `kind: "apk"`: `androidVersionCode`, `androidMinSdk` (29) y `signingCertificateSha256` (huella SHA-256 del certificado de firma de Android, en hexadecimal con `:`), que la PWA muestra para comprobar la primera instalación (aditivo en `AgentPackageDto`).
- `updateAvailable` y `latestAgentVersion` (§15.2) comparan por producto y sistema; un paquete con `arch: "universal"` vale para cualquier arquitectura del Dispositivo **(decisión local)**.
- El adaptador del catálogo valida además que la entrada `apk` tiene `androidVersionCode` y `signingCertificateSha256`; si falta, el paquete se excluye como cualquier entrada inválida.
- Sin cambios en quién descarga (Sesión `Pwa` o `Device`, Q97) ni en los límites.

### 16.3 APK en la release y en la imagen

El *pipeline* de release (0209) construye también el APK de la versión del tag, lo firma con la **clave de Android del usuario** (*keystore* y contraseñas como secretos cifrados de GitHub Actions, nunca en el repositorio, igual que la clave de minisign de 0209) con `apksigner` (esquemas v2 y v3), lo firma con **minisign** y lo añade al manifiesto y a `/app/agent-packages` de la imagen. Sin el secreto de la clave de Android, el *job* falla y no se publica nada **(mecanismo: decisión del agente, como 0209; alternativa documentada: firmar en local y subir el APK firmado antes de publicar)**.

### 16.4 Incidencias del cliente

`ClientIssueCodes` gana `client_source_access_lost` (la app perdió el permiso sobre el origen; sin borrados), con gravedad `error` como `client_source_not_found` ([protocolo-backup.md §9.2](protocolo-backup.md#92-incidencias-del-cliente)). Un servidor anterior ya lo guardaría como `client_*` desconocido; la PWA lo traduce (0253).

### 16.5 Tests de E7

| Capa | Qué se prueba | Issue |
|---|---|---|
| Aplicación | Cabecera con `android` y las arquitecturas nuevas; catálogo con APK (`universal`, campos de Android, entrada incompleta excluida); `updateAvailable` para un Dispositivo Android; `client_source_access_lost` aceptado en `complete` | 0221 |
| CI | APK firmado en la release, verificado con `apksigner verify` y `minisign -Vm` | 0252 |
| E2E | La app en el emulador contra el servidor en contenedor | 0254 |

## 17. Ampliaciones de E8

> **Ampliado por E8** (2026-11-11; issues [0280](../../issues/08-mcp/0280-crear-las-tools-de-consulta-de-backup.md), [0282](../../issues/08-mcp/0282-crear-la-tool-run-backup-job.md) y [0290](../../issues/08-mcp/0290-pedir-la-gestion-de-jobs-y-la-cancelacion-de-ejecuciones-por-aprobacion.md)). Decisión del usuario (2026-11-11): la IA **consulta** Jobs, Ejecuciones e informes y puede pedir **«ejecutar ahora»**; crear, editar y borrar Jobs pasa por **aprobación** del dueño, coherente con [Q74](../research/05-preguntas-resueltas.md#q74). Cancelar Ejecuciones, solo por aprobación del dueño; los borrados masivos no se exponen a la IA (opción conservadora elegida por el agente y confirmada por el usuario el 2026-11-11, [Q109](../research/05-preguntas-resueltas.md#q109)). Aprobar `backup.create_job` y `backup.update_job` pide además la contraseña del dueño (decisión del usuario del 2026-11-11, revisión del PR #19, D1; [ADR-0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md), [approvals.md §3.2](approvals.md#32-operaciones-aprobables)). **La API REST de §7.1 no cambia**: sigue exigiendo Sesión `Pwa`.

### 17.1 Lectura y «ejecutar ahora» desde una IA

**Cambio en los permisos de §5.1 (solo en los casos de uso, no en la API REST)**: además de la sesión interactiva, los casos de uso `ListJobs`, `GetJob`, `ListRuns`, `GetRun`, `GetRunIssues`, `RequestRunNow` y el nuevo `GetBackupOverview` aceptan una **credencial de IA** (Token `Ai` o Sesión `OAuthClient` con concesión), que solo los alcanza a través del adaptador MCP, con estas reglas:
- Solo Dispositivos **del dueño** de la credencial (Q74). Uno de otro usuario → `404 device_not_found` / `job_not_found` / `run_not_found`, aunque el dueño sea su admin gestor o el superadmin: sin Sesión `Pwa` no hay lectura de gestor (ADR-0023, ADR-0025).
- **Alcance**: lectura con `read` sobre el `DeviceRoot` del Job (o, en `GetBackupOverview`, de cada Job que se lista) con el principal de la IA; sin él, el Job no aparece (o `404`). «Ejecutar ahora» con `backup.manage` sobre ese `DeviceRoot` (`403 node_action_denied` con `read`, `404` sin él).
- **Minimización**: a la IA no se le devuelven `clientPath`, la lista de rutas de un borrado masivo pendiente ni `ListPendingDeletions` / `GetPendingDeletion` (que siguen siendo solo del propietario en Sesión `Pwa`, Q83); sí `deletionPending` como contador. En `ListJobs` y `GetJob`, la ruta del `DeviceRoot` le llega recortada ([storage.md §12.2](storage.md)): cada tramo de carpetas que no puede leer es `…`. La vista de las aprobaciones recorta igual las rutas con los permisos de quien aprueba; la huella guarda la ruta completa.
- `GetBackupOverview` (nuevo): `{devices: [{deviceId, name, platform, status, lastContactAt, jobs: [{jobId, name, enabled, schedule, sources: [{name}], targetNodeId, lastRun?: {runId, status, startedAt, finishedAt, stats}, overdueSince?, deletionPending}]}]}`, de los Dispositivos activos o en `relink_required` del dueño. Lee con `IIdentityQueries.ListActiveDevicesAsync` y el estado de §14.2.
- `RequestRunNow` con una credencial de IA se audita `backup.job.run_requested` con el principal de la IA (Token o usuario con `client`).

### 17.2 Operaciones aprobables de Backup

En `Backup.Application` ([approvals.md §3.2](approvals.md#32-operaciones-aprobables)), todas `ApprovalOnly`:

| Operación | `PrepareAsync` (principal de la IA) | `ExecuteAsync` (aprobador en Sesión `Pwa`) |
|---|---|---|
| `backup.create_job` | Valida el cuerpo como `POST /api/backup/jobs` (nombres, pauta, filtros, rutas con Q100); Dispositivo del dueño; `targetFolderId` en el alcance con `read` | `CreateJob` (Q72, Q73) |
| `backup.update_job` | Job de un Dispositivo del dueño, `DeviceRoot` en el alcance con `read`; destino nuevo, igual; `revision` obligatoria | `UpdateJob` con esa `revision` (si cambió antes de aprobar, `Failed(approval_target_changed)`; si cambia durante la ejecución, `Failed(revision_mismatch)`) y con `enabled` en **el mismo caso de uso**: `UpdateJob` gana `enabled?` (aditivo), para que todo sea una transacción (N7) |
| `backup.delete_job` | Igual que `update_job` | `DeleteJob` |
| `backup.cancel_run` | Ejecución activa de un Dispositivo del dueño, `DeviceRoot` en el alcance con `read` | `CancelRun` como propietario |

- La huella de objetivos de un Job es (`JobId`, `Revision`, `TargetNodeId`, `Enabled`) y la de una Ejecución, (`RunId`, activa o terminada: pasar de planificar a subir no impide cancelar) **(decisión local)**.
- El resumen (`Summary`) muestra el Dispositivo, los orígenes **con su `clientPath`** (el aprobador es el dueño del equipo) y la pauta, saneados; el nombre del Job y los nombres de los orígenes, que escribe la IA, van aparte en `aiText` (N5).
- **Avisos del resumen** (revisión del PR #18, N4):
  - si el destino del Job está en el alcance de la credencial de la IA, destaca «La IA que lo pide podrá leer lo que copie este Job»;
  - si un `clientPath` coincide con una ruta conocida como sensible, lo avisa: «Este origen suele contener credenciales o datos privados». Lista **(decisión local)**, sin distinguir mayúsculas y en cualquier segmento: `.ssh`, `.gnupg`, `.aws`, `.azure`, `.kube`, `.docker`, `.config/gcloud`, `.password-store`, `AppData\Roaming\Microsoft\Credentials`, `AppData\Local\Microsoft\Credentials`, `AppData\Roaming\Microsoft\Protect`, perfiles de navegador (`AppData\Local\Google\Chrome\User Data`, `AppData\Roaming\Mozilla\Firefox\Profiles`, `.mozilla`, `.config/google-chrome`, `.config/chromium`), ficheros `*.kdbx`, `*.pem`, `*.key`, `id_rsa*`, `id_ed25519*`, `/etc`, la raíz de una unidad (`C:\`) o `/`. Es un aviso, no un bloqueo.
- La auditoría de la ejecución es la de §8.2 (`backup.job.created`…) con el aprobador como principal y el `approvalId` del contexto ([authorization.md §16.3](authorization.md#163-contexto-de-auditoría)).
- Implementación: los parámetros son estrictos (`invalid_request`); `update_job` es parcial (lo omitido se conserva y `sources` sustituye la lista entera). La vista del aprobador no recibe el principal solicitante, así que el aviso de lectura de la IA sale siempre en `create_job` y `update_job`. Los `clientPath` ya guardados solo aparecen en la vista. Una `revision` que ya no es la actual se rechaza al pedir (`revision_mismatch`). La vista de `update_job` enseña los filtros efectivos de cada origen antes y después (incluido «sin filtros») y avisa si se empezará a copiar lo que hoy se excluye, si un origen deja de copiarse o si cambia de nombre.

### 17.3 Tests de E8

| Capa | Qué se prueba | Issue |
|---|---|---|
| Aplicación | Tabla de la credencial de IA × Dispositivo propio o ajeno × `DeviceRoot` dentro o fuera del alcance × acción (`read`, `backup.manage`); sin `clientPath`; superadmin y admin gestor con Token reciben `404` | 0280, 0282 |
| Aplicación | Operaciones aprobables: `PrepareAsync` rechaza Dispositivos ajenos y destinos fuera del alcance; `ExecuteAsync` con un aprobador que ya no es propietario o con `revision` cambiada falla | 0290 |

## 18. Ampliaciones de E9

> **Ampliado por E9** (2026-11-11; issues [0318](../../issues/09-notificaciones/0318-avisar-de-backups-fallidos-completados-atrasados-y-borrados-masivos.md) y [0323](../../issues/09-notificaciones/0323-publicar-los-fallos-de-los-trabajos-de-mantenimiento.md)). Notifications ([notifications.md](notifications.md)) consume los eventos de §8.1 **sin cambios**: `BackupRunFailed` (con `Severity = Error` o `EndReason = cancelled_by_superadmin`) y `BackupRunCompleted` (con `CompletedWithErrors`, o con `Completed` si el usuario activó ese tipo) avisan al propietario del Dispositivo; `BackupJobOverdue`, al propietario y, agregado, a los superadmins; `MassDeletionPendingConfirmation`, solo al propietario (Q83), con enlace a la pantalla del Job y sin acción en el mensaje.

- Evento nuevo **`BackupMaintenanceFailed(Kind, RunId, FailedAt, ErrorCode)`**: un `BackupMaintenanceRun` (§2.1) que termina en `Failed`. Código estable, sin rutas.
- Los avisos usan el **nombre del Dispositivo** (de `IIdentityQueries`), nunca el nombre del Job ni de los orígenes (los puede escribir una IA, N5 de E8) ni `clientPath`; el motivo sale de `EndReason` con un catálogo cerrado.
- **Reconciliación** (decisión del usuario U1, 2026-11-14, revisión del PR #20; sustituye a «como mucho una vez» para los avisos): `ReconcileNotices` de Notifications ([notifications.md §7.5](notifications.md#75-reconciliación)) recrea los avisos de los borrados masivos `Pending` y de los Jobs con `OverdueSince` con dos consultas aditivas en `IBackupQueries`:
  - `ListPendingMassDeletionsAsync(createdAfter)` → `(PendingDeletionId, JobId, DeviceId, UserId, FileCount, CreatedAt, ExpiresAt)`;
  - `ListOverdueJobsAsync(overdueAfter)` → `(JobId, DeviceId, UserId, OverdueSince)`.
  Los avisos de Ejecuciones terminadas no se reconcilian. La publicación de los eventos de §8.1 no cambia (sigue siendo como mucho una vez, N8).

## 19. Ampliaciones de E10

> **Ampliado por E10** (2026-11-23; issues [0367](../../issues/10-export-disco/0367-limitar-el-export-para-que-no-degrade-los-backups.md), [0398](../../issues/10-export-disco/0398-reiniciar-backup-ingest-notifications-replication-y-storage-tras-restaurar.md), [0374](../../issues/10-export-disco/0374-abrir-a-la-sesion-device-los-destinos-y-volumenes-del-export.md) y [0388](../../issues/10-export-disco/0388-anadir-el-export-al-panel-de-salud.md)). Cambios aditivos; los Jobs, las Ejecuciones de backup y el protocolo de backup no cambian.

- **Panel de salud** (§14.2: «E10 añade sus errores»): la PWA compone una sección «Export a disco» con `GET /api/admin/health/replication` ([replication.md §12.3](replication.md#123-panel-de-salud)), que expone Replication con su propia fachada; Backup no la agrega **(decisión local: sin módulo de salud, como en E5)**.
- **Prioridad de los backups** (decisión del usuario: un export enorme no puede degradar los backups): consulta nueva en `IBackupQueries`, `CountActiveUploadingRunsAsync()` → número de Ejecuciones en `Uploading`; Replication baja su velocidad de lectura mientras sea mayor que cero ([replication.md §9.8](replication.md#98-prioridad-y-límites-dos)).
- **Protocolo**: las rutas del export del agente (`/api/replication/device/*`) son de Replication pero comparten la política `DeviceSession`, la cabecera `DeviceCloud-Protocol` y el limitador de 0126 (partición nueva `ExportContentRequestsPerMinute`); `GET /api/backup/protocol` publica sus límites en `limits` (`exportContentRequestsPerMinute`, `maxConcurrentExportDownloads`, aditivo). Contrato en [protocolo-backup.md §10](protocolo-backup.md#10-ampliaciones-de-e10).
- **Volcado** ([ADR-0048](../adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md), (auditoría de coherencia, 2026-11-24; decisión del usuario D3); issue 0359): Backup no tiene secretos; su aportación al catálogo declara como **columnas permitidas** `BackupRunBatch.RequestHash` (C1: SHA-256 del cuerpo canónico de un lote) y `BackupRunEntry.NormalizedKey` (C2: ruta normalizada; la ruta viaja en `RelativePath`).
- **Reconstrucción** (ADR-0042): paso de reinicio (orden 30) que pasa las Ejecuciones `Planning` y `Uploading` a `Abandoned` con `EndReason = server_restored`, libera sus reservas de cuota y deja las `PendingDeletion` `Pending` como están (el usuario las confirma o rechaza al volver). Backup no tiene tablas con secretos; `ClientPath` viaja en el volcado como dato del usuario.

## 20. Ampliaciones de E11

> **Ampliado por E11** (2026-11-23; issues [0421](../../issues/11-replica/0421-disparar-la-replica-por-pauta-ventana-y-ancho-de-banda.md) y [0432](../../issues/11-replica/0432-publicar-los-eventos-de-la-replica-y-anadirla-al-panel-de-salud.md)). Sin cambios en Backup.

- **Panel de salud**: la PWA añade una sección «Réplica» con el campo `replicas` de `GET /api/admin/health/replication` ([replication-s3.md §20](replication-s3.md#20-eventos-auditoría-avisos-y-panel-de-salud)): Destinos S3 con su estado, modo de acceso, kit, Object Lock, credenciales rechazadas, proveedor por detrás, reconciliación, retenciones y Blobs liberados, y vínculos con su última Ejecución y atraso; y el estado del GC frente a las retenciones (`gcHolds`, modo seguro). Los errores de la réplica van ahí (decisión del usuario). Backup no la agrega (como en E10).
- **Prioridad de los backups**: la réplica lee los Blobs con el mismo `IExportThrottle` de E10, que baja de velocidad con `CountActiveUploadingRunsAsync()` > 0 (decisión del usuario: el limitador compartido evita degradar los backups). Sin consultas nuevas.
