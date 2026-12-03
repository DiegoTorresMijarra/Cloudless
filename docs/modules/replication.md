# Módulo Replication

Épicas: **E10 Export a disco externo** y **E11 Réplica** ([replication-s3.md](replication-s3.md)) · ADRs: [0002](../adr/0002-monolito-modular-hexagonal.md), [0004](../adr/0004-versionado-en-dominio-cas.md), [0005](../adr/0005-motor-s3-puerto-blobstore.md), [0006](../adr/0006-persistencia-metadatos-postgresql.md), [0007](../adr/0007-modelo-autorizacion-arbol-acl.md), [0014](../adr/0014-cifrado.md), [0015](../adr/0015-replica-nube-externa.md), [0016](../adr/0016-import-export-nubes.md), [0017](../adr/0017-estrategia-testing.md), [0019](../adr/0019-export-disco-externo.md) (ahora `Aceptado`), [0022](../adr/0022-once-modulos-con-notifications-y-settings.md), [0024](../adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md), [0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md), [0031](../adr/0031-agente-pc-como-proceso-del-usuario.md), [0032](../adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md), [0035](../adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md), [0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md), [0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md), [0038](../adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md), [0040](../adr/0040-puerto-minimo-de-destinos-de-export-y-replica.md), [0041](../adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md), [0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md), [0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md), [0044](../adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md), [0045](../adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md) · Issues: [10-export-disco](../../issues/README.md#e10-export-a-disco-externo-10-export-disco) y [11-replica](../../issues/README.md#e11-réplica-11-replica)

> Este documento es el contrato del módulo Replication para la épica E10. Las decisiones del usuario de la entrevista de E10 (2026-11-23, registro en [epica-10.md](../prompts/epica-10.md)) se aplican tal cual. Lo que no sale de ellas ni de los ADRs está marcado como **(decisión local)**; las cifras propias, como **propuesta local**. Lo que depende del spike **S4** (detección del disco en el contenedor, [0007](../../issues/00-spikes/0007-validar-propagacion-rslave-con-hot-plug-simulado-en-la-nube.md) y [0008](../../issues/00-spikes/0008-verificar-deteccion-de-disco-usb-en-docker-en-el-portatil-real.md), pendientes) está marcado **«a revisar con S4»**. Las preguntas abiertas de E10, [Q127 y Q128](../research/04-handoff-especificador.md#preguntas-abiertas), las resolvió el usuario en la revisión del PR #22 (U1 y U2), junto con la identidad del disco del servidor mientras S4 no dé el UUID (U3).

> **E11** (2026-11-23): la réplica cifrada a S3, la UI genérica de Destinos y la restauración desde la réplica se añaden en **[replication-s3.md](replication-s3.md)** (antes §18), sin cambiar lo de E10 salvo donde ese documento lo dice de forma explícita (tipos y columnas nuevas, motivos nuevos, la reconstrucción con dos orígenes).

## 1. Responsabilidad y límites

**Replication** copia el contenido del servidor a **Destinos** externos. En E10, el único tipo es el **disco externo** (`LocalDisk`), conectado al servidor o a un PC con el agente ([ADR-0019](../adr/0019-export-disco-externo.md)). Gestiona:
- Los **Destinos de export**: alta, perfil por defecto, disparo, verificación, papelera del disco, estado de conexión y baja.
- La **detección** de los discos en el punto de montaje del servidor y el estado que informa el agente de los discos del PC.
- Las **Ejecuciones de export**: inventario en una instantánea, copia incremental por hash contra el manifiesto del disco, papelera del disco, volcado de la base de datos (solo servidor completo), verificación, informe.
- El **puerto** de Destinos ([ADR-0040](../adr/0040-puerto-minimo-de-destinos-de-export-y-replica.md)), su suite de contrato y el adaptador `LocalDisk` del servidor sobre la biblioteca del **formato de disco v1**, que comparte con el agente.
- Los **endpoints del protocolo** para el agente ([ADR-0041](../adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md)).
- El **comando de reconstrucción** de un servidor desde un export completo con volcado ([ADR-0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md)).
- La operación aprobable `replication.configure` y las tools MCP del export.

**No** hace (y dónde se hace):

| Fuera de Replication | Dónde |
|---|---|
| Leer y escribir en el disco del PC | El agente PC ([agente-pc.md §20](agente-pc.md#20-ampliaciones-de-e10)) con la misma biblioteca de formato |
| Decidir quién puede leer cada Nodo | Authorization (`AuthorizeAsUserAsync`, [authorization.md §17](authorization.md#17-ampliaciones-de-e10)) |
| Recorrer el árbol, las Versiones y los Blobs | Storage, con la fachada `IStorageExportReads` ([storage.md §16](storage.md#16-ampliaciones-de-e10)) |
| Reautenticar | Identity (propósito `export_dump`, [identity.md §17](identity.md#17-ampliaciones-de-e10)) |
| Avisos | Notifications, que consume los eventos de §12 ([notifications.md §17](notifications.md#17-ampliaciones-de-e10)) |
| Réplica a nubes (S3, Drive, OneDrive), modo cifrado (`IContentCipher`) y UI genérica de Destinos | **E11** (ADR-0015): el S3, el cifrado y la UI genérica están en [replication-s3.md](replication-s3.md); Drive, OneDrive y Rclone siguen fuera |
| Importar un export parcial con su historial | Módulo **Migration** (MVP+1, decisión del usuario). Mientras, el árbol legible se sube como cualquier fichero |
| Retener Blobs en el GC | Nadie en E10: `LocalDisk` **no** implementa `IBlobHoldProvider` (decisión del usuario). Lo purgado mientras el disco estaba desconectado no llega al disco |
| Export desde la app Android | Fuera del MVP |

### Términos del módulo

Se usan los del [glosario](../research/01-glosario.md) (Espacio, Nodo, Versión, Versión actual, Blob, CAS, Dispositivo, Ejecución, Sesión). Además (añadidos al glosario en E10):

| Término | Definición |
|---|---|
| **Destino de export** | Disco externo registrado como Destino de tipo `LocalDisk`, conectado al servidor o a un PC con el agente. Se reconoce por su marcador. En el código, `ReplicationTarget` |
| **Marcador** | Fichero `DeviceCloud-Export/.devicecloud-target.json` que escribe el registro y que identifica el Destino al volver a conectar el disco. No contiene secretos |
| **Perfil de export** | Alcance (servidor completo, Espacios o una selección de carpetas y ficheros), Versiones (solo la actual o también las anteriores) y volcado de la base de datos. Cada Destino tiene uno por defecto; una Ejecución manual lo puede sobrescribir |
| **Ejecución de export** | Una pasada de export a un Destino: inventario, copia, papelera, verificación e informe. En el código, `ExportRun` |
| **Inventario** | Lista de carpetas, ficheros y Versiones de una Ejecución de export, tomada de una instantánea al empezar. Es lo único que la Ejecución puede copiar |
| **Manifiesto del export** | `DeviceCloud-Export/.devicecloud/manifest.sqlite`: lo que hay en el disco (ficheros, Versiones, hashes, nombres codificados, papelera) y sus Ejecuciones. Es el estado de réplica (`ReplicaState`) de `LocalDisk` |
| **Papelera del disco** | `DeviceCloud-Export/.devicecloud/trash/`: donde van los ficheros borrados en el servidor, sustituidos o fuera de alcance y las Versiones purgadas, hasta su purga (30 días por defecto) |
| **Volcado** | Copia de la base de datos (`db-dump/`) que solo lleva el export de servidor completo, sin las tablas con secretos (ADR-0042) |

## 2. Modelo de datos

Esquema PostgreSQL `replication` (ADR-0006, migraciones propias). Identificadores `uuid` v7; fechas UTC.

### 2.1 Tablas

```
ReplicationInstance(Id = 1, InstanceId uuid, CreatedAt)
     -- identificador estable de la instancia; va en los marcadores. Viaja en el volcado: un servidor
     -- reconstruido reconoce sus discos (decisión local)

ReplicationTarget(Id, Kind{LocalDisk}, Name, NormalizedName, Location{Server|Device}, DeviceId?, OwnerUserId,
                  State{PendingMarker|Active|Disabled|Retired}, DisabledReason?{device_revoked|owner_deactivated|
                  by_owner|scope_empty|server_restored}, RegistrationId uuid,
                  ScopeKind{FullServer|Nodes}, VersionsMode{Current|All}, IncludeDbDump bool, Encrypt bool,
                  Trigger{Manual|OnConnect|Scheduled}, CronExpression?, TimeZoneId?,
                  VerifyMode{Sample|Full}, VerifySamplePercent numeric, VerifyMinFiles int,
                  DiskTrashDays int, OverdueAfterDays int,
                  DiskIdentity jsonb? {fsUuid?, fsType, label?, totalBytes, nameProfile{WindowsCompatible|Posix}},
                  Connected bool, ConnectedAt?, LastSeenAt?, ServerMountPath?, FreeBytes?, TotalBytes?, MarkerStatus?,
                  RunRequestedAt?, RunRequestOverride jsonb?, RunRequestedByUserId?, RunRequestedVia?,
                  ScheduleDueSince?, LastRunId?, LastSuccessfulRunAt?, LastCommittedRunId?, OverdueSince?, DiskLowSince?,
                  CreatedAt, CreatedByUserId, UpdatedAt, UpdatedByUserId, Version int)
     -- único NormalizedName entre los no Retired con el mismo (Location, DeviceId) (decisión local)
     -- único (DeviceId) o (Location = Server) con el mismo DiskIdentity.fsUuid entre los no Retired
     -- Encrypt siempre false en E10 (decisión del usuario); el dominio rechaza true
     -- ServerMountPath: ruta relativa a MountRoot del disco conectado (solo Location = Server)
     -- owner_deactivated solo con Location = Device (los Destinos del servidor son de la instancia)
     -- como mucho MaxTargetsPerDevice (5) no Retired por Dispositivo (propuesta local)

ReplicationBinding(Id, TargetId, RootNodeId?, Mode{Current|WithVersions}, Position, CreatedAt)
     -- una fila por raíz del perfil por defecto; RootNodeId null ⇔ ScopeKind = FullServer (y es la única)
     -- todas las filas de un Destino LocalDisk tienen el Mode de VersionsMode (invariante de E10; E11 podrá variarlo)

ExportRun(Id, TargetId, Kind{Export|Verify}, Trigger{Manual|OnConnect|Scheduled|Mcp},
          RequestedByUserId?, RequestedVia{Pwa|Mcp|Agent|System}, ApprovalId?, ProfileSnapshot jsonb,
          State{Preparing|Running|Verifying|Completed|CompletedWithErrors|Failed|Interrupted|Cancelled},
          EndReason?, ConsistentAt?, StartedAt, LastActivityAt, FinishedAt?, InventoryItemCount, DumpIncluded bool,
          DumpBytes?, Stats jsonb, DiskFreeBytesAtEnd?, DiskTotalBytesAtEnd?, InventoryPurgedAt?, RowVersion)
     -- único (TargetId) donde State ∈ {Preparing, Running, Verifying} (índice parcial): una activa por Destino
     -- Stats: ficheros y bytes escritos, sin cambios, movidos, a la papelera, purgados, nombres codificados,
     --        Versiones en el CAS, errores por código, verificación {checked, mismatches, mode}

ExportRunItem(RunId, Seq, Kind{Folder|File|Version}, NodeId, VersionId?, SpaceId, PathSegments text[],
              Sha256?, Size?, SourceMTime?, IsCurrent bool, Trashed bool, Placement{Tree|Cas})
     -- inventario (§9.3); PK (RunId, Seq); índice (RunId, VersionId). Se borra al terminar la Ejecución
     -- (en la misma transacción que su estado final); nunca el de una Ejecución activa

ExportRunIssue(RunId, Seq, Code, Severity{Error|Warning}, RelativePath?, NodeId?, VersionId?, At)
     -- como mucho IssueListMax (1000) por Ejecución; las demás solo suman en Stats

ServerDiskCandidate(Id, MountPath, FsType, FsUuid?, Label?, TotalBytes, FreeBytes, MarkerTargetId?,
                    MarkerStatus{None|Valid|RegisteredElsewhere|Unknown|InstanceChanged|Stale|IdentityMismatch|Duplicate|Invalid},
                    FirstSeenAt, LastSeenAt)
RestoreProgress(Id = 1, DumpRunId, LastCompletedStep, StartedAt, UpdatedAt)
     -- progreso de restore-from-export (§8.1); copia también en un fichero junto a los datos del servidor
DeviceExportVolume(DeviceId, VolumeKey, Label?, FsType, FsUuid?, TotalBytes, FreeBytes, MarkerTargetId?,
                   MarkerStatus, ReportedAt)    -- PK (DeviceId, VolumeKey); lo reemplaza cada informe del agente

ReplicationMaintenanceRun(Id, Kind{ScanServerDisks|ScheduleExports|DetectOverdue|AbandonRuns|PurgeOrphanInventories},
                          StartedAt, FinishedAt?, Status{Running|Succeeded|Failed}, Stats jsonb)
```

`ReplicaState` de ADR-0015 **no** tiene tabla en E10: en `LocalDisk` es el manifiesto del disco (ADR-0040). E11 creó la suya para el S3 ([replication-s3.md §2](replication-s3.md#2-modelo-de-datos)).

### 2.2 Reglas del perfil

Decisiones del usuario y de ADR-0019, con los detalles que fija el agente **(decisión local)**:

| Regla | Código si no se cumple |
|---|---|
| `ScopeKind = FullServer` solo en `Location = Server` y solo lo registra un superadmin en Sesión `Pwa` | `invalid_profile` (`full_server_server_only`) |
| `IncludeDbDump` solo con `FullServer` (ADR-0019) y, por tanto, nunca en un PC (decisión del usuario) | `invalid_profile` (`dump_requires_full_server`) |
| `Nodes`: de 1 a `MaxScopeRoots` (50) raíces, cada una un Nodo `Active` (`Folder`, `File`, `DeviceRoot` o Nodo raíz de un Espacio); sin raíces anidadas (una dentro del subárbol de otra) | `invalid_profile` (`scope_empty`, `scope_too_many_roots`, `scope_node_not_found`, `scope_nested`) |
| Destino del PC: cada raíz legible (`read`) por el **usuario dueño** evaluado sin bases privilegiadas (ADR-0041) | `404 node_not_found` (regla del `404`, Q90) |
| `Encrypt = false` (E10 solo en claro) y el alta exige `acknowledgePlaintext: true` (la PWA muestra el aviso, decisión del usuario) | `invalid_profile` (`encryption_not_available`), `400 plaintext_not_acknowledged` |
| `Scheduled` exige `CronExpression` (cron de cinco campos, como los Jobs de E4) y `TimeZoneId` IANA; como mucho una ocurrencia cada hora | `invalid_schedule` |
| `VerifySamplePercent` 0,1–100; `VerifyMinFiles` 1–100 000; `DiskTrashDays` 0–3650 (0 = borrar sin papelera, «salvo que se configure lo contrario» de ADR-0019); `OverdueAfterDays` 1–365 | `invalid_profile` |
| Sobrescritura en una Ejecución manual: mismas reglas; añadir el volcado exige reautenticación (§7.4) | Los mismos |

Los valores por defecto (papelera 30 días, verificación 1 % con mínimo 100 ficheros, atraso a los 7 días) son **ajustes de negocio** (§13) que se copian al Destino al crearlo.

### 2.3 Estados del Destino

```
PendingMarker ──marcador escrito y confirmado──▶ Active ──baja──▶ Retired
      │                                       │  ▲
      └──caduca (MarkerPendingTimeout)──▶ Retired   └─┴── Disabled (device_revoked, owner_deactivated, by_owner, scope_empty) ◀──▶ Active (by_owner, owner reactivado)

Disabled(server_restored) ──AdoptDisk (marcador InstanceChanged, §5.2)──▶ Disabled(server_restored)  [el disco se readopta; el Destino no se reactiva]
Disabled(server_restored) ──reactivar a mano (el dueño)──▶ Active
```

- `PendingMarker`: registrado, falta escribir el marcador (el servidor lo escribe en el acto; en el PC, el agente en su siguiente consulta). Caduca a las 24 h (**propuesta local**).
- `Disabled(device_revoked)` es definitivo (un Dispositivo revocado no vuelve, E1); `owner_deactivated` (solo Destinos de un PC) vuelve a `Active` al reactivar al usuario; `scope_empty` cuando todas las raíces se purgaron (`NodePurged`) o se eliminó su Espacio; `server_restored` lo pone la reconstrucción a **todos** los Destinos (§8.1) y solo se sale de él reactivando a mano.
- `Connected` y `MarkerStatus` se actualizan con cada detección (servidor, §9.1) o informe del agente (§9.4).

### 2.4 Estados de la Ejecución de export

```
Preparing ──inventario listo──▶ Running ──copia terminada──▶ Verifying ──▶ Completed | CompletedWithErrors
    │                              │                              │
    └──────────────┬───────────────┴──────────────────────────────┴──▶ Failed(reason) | Interrupted(reason) | Cancelled
```

- `Failed`: no se pudo hacer la Ejecución (`disk_full`, `marker_mismatch`, `dump_failed`, `dump_timeout`, `dump_tool_too_old`, `unsupported_format`, `disk_locked`, `inventory_failed`, `unexpected`).
- `Interrupted`: se cortó a mitad sin culpa del contenido (`disk_disconnected`, `server_restarted`, `agent_stopped`, `inactivity`, `max_duration`). Lo escrito y registrado en el manifiesto queda; la siguiente Ejecución sigue de forma incremental (§9.7).
- `CompletedWithErrors`: terminó, pero algún elemento falló (`blob_missing`, `file_too_large_for_fs`, `unsafe_path`, `verify_mismatch`, `content_not_found` en el PC…).
- `Cancelled`: la canceló su dueño (PWA, agente o, en el servidor, un superadmin) con el disco conectado. Con el disco extraído, `cancel` termina en `Interrupted(disk_disconnected)` (§6, §10.2).

## 3. Puertos

### 3.1 Puerto de Destinos

`IReplicationTarget` e `IReplicaSession` en `DeviceCloud.Replication.Application`, con la firma de [ADR-0040](../adr/0040-puerto-minimo-de-destinos-de-export-y-replica.md). `TargetLocation` es la ruta de montaje del disco (servidor) validada por la detección (§9.1). Suite de contrato `ReplicationTargetContract` (§16) con un adaptador en memoria.

### 3.2 Otros puertos de salida (en `DeviceCloud.Replication.Application`)

```csharp
public interface IReplicationRepository { /* Destinos, vínculos, Ejecuciones, inventario, incidencias, candidatos, volúmenes */ }
public interface IReplicationUnitOfWork { /* transacciones del esquema replication, reintentos de 40001/40P01 */ }

// Detección de discos en el servidor (§9.1). Linux en el contenedor; a revisar con S4.
public interface IServerDiskScanner
{
    Task<IReadOnlyList<DetectedDisk>> ScanAsync(CancellationToken ct);
    // DetectedDisk(MountPath, FsType, FsUuid?, Label?, TotalBytes, FreeBytes, Marker: MarkerRead?)
    // MarkerRead = Parsed(ExportMarker) | Invalid(reason) | None
}

// Volcado de la base de datos (§7). Adaptador: proceso pg_dump / pg_restore.
public interface IDatabaseDumper
{
    Task<DumpToolInfo> GetToolInfoAsync(CancellationToken ct);           // versiones de pg_dump y del servidor PostgreSQL
    Task<DumpResult> DumpAsync(string snapshotId, IReadOnlyCollection<string> excludedTableData,
                               Stream destination, CancellationToken ct);
}
public interface IDatabaseRestorer { Task RestoreAsync(Stream dump, CancellationToken ct); Task<bool> IsDatabaseEmptyAsync(CancellationToken ct); }

// Limitador de lectura para no degradar los backups (§9.8).
public interface IExportThrottle { ValueTask WaitAsync(long bytes, CancellationToken ct); }

public interface IReplicationEventPublisher { Task PublishAsync(IReplicationEvent e, CancellationToken ct); }
```

### 3.3 Fachadas públicas (`DeviceCloud.Replication.Contracts`)

```csharp
// Para Notifications (reconciliación, notifications.md §7.5) y el panel de salud.
public interface IReplicationQueries
{
    Task<IReadOnlyList<ExportTargetHealth>> GetHealthAsync(CancellationToken ct);
    Task<IReadOnlyList<FailedExportRunInfo>> ListFailedRunsAsync(DateTimeOffset finishedAfter, CancellationToken ct);
    Task<IReadOnlyList<OverdueExportTargetInfo>> ListOverdueTargetsAsync(CancellationToken ct);
    Task<IReadOnlyList<DiskLowTargetInfo>> ListDiskLowTargetsAsync(CancellationToken ct);
    // Destinatarios: OwnerUserId del Destino del PC, o null si es del servidor (avisos a los superadmins)
}

// Catálogo de tablas con secretos (ADR-0042). Cada módulo aporta las suyas en su Infrastructure.
public interface IDumpExclusionContribution { IEnumerable<DumpExclusion> Exclusions { get; } }   // DumpExclusion(Schema, Table, Reason)

// Pasos de reinicio tras reconstruir (ADR-0042). Cada módulo aporta los suyos en su Application.
public interface IPostRestoreStep { string Name { get; } int Order { get; } Task<PostRestoreStepResult> RunAsync(CancellationToken ct); }

// 0449 (aditivo, sin cambiar la firma de IPostRestoreStep): servicio con ámbito que dice a los pasos de dónde viene el reinicio
// (SourceKind = Disk | Replica | KeyRingReset); los pasos que escriben un motivo usan `key_ring_reset` cuando es KeyRingReset.
public interface IRestoreContext { SourceKind SourceKind { get; } }

public interface IReplicationEventHandler<in TEvent> where TEvent : IReplicationEvent { Task HandleAsync(TEvent e, CancellationToken ct); }
```

Más los eventos de §12 y las constantes `ReplicationAuditActions`.

### 3.4 Fachadas de otros módulos que usa Replication

| Fachada | Módulo | Uso | Quién la crea |
|---|---|---|---|
| `IStorageExportReads` (nueva) | Storage | Instantánea, inventario, contenido de un Blob por hash, nombres de Espacios | 0356 |
| `IStorageQueries` | Storage | Ubicación de Nodos al validar el perfil | E2 (0048) |
| `IStorageEventHandler<SpaceDeleted>`, `<NodePurged>` | Storage | Quitar raíces que ya no existen | E2 |
| `IAuthorizationQueries.AuthorizeAsUserAsync` / `AuthorizeManyAsUserAsync` (nuevas) | Authorization | `read` y `history` como el usuario sin bases (PC) | 0357 |
| `IAuthorizationExportReads.ReadAclEntriesAsync` (nueva) | Authorization | ACL informativa en el manifiesto del servidor (§5.3) | 0365 |
| `IIdentityQueries` | Identity | Dueño, plataforma y estado del Dispositivo; nombres de usuario del panel | E2 (0048) |
| `IReauthenticationVerifier` (propósito nuevo `export_dump`) | Identity | Reautenticación para el volcado (§7.4) | E8 (0303), ampliado en 0358 |
| `IIdentityEventHandler<DeviceRevoked>`, `<UserDeactivated>`, `<UserReactivated>` | Identity | Deshabilitar y rehabilitar Destinos | E1 |
| `IBackupQueries.CountActiveUploadingRunsAsync` (nueva, aditiva) | Backup | Bajar la velocidad del export si hay backups subiendo (§9.8) | 0367 |
| `IApprovalOperation` | Approvals | `replication.configure` (§11) | E8 (0271) |
| `ISettingsReader`, `ISettingCatalogContribution` | Settings | Valores por defecto (§13) | E5 (0136–0138) |
| `IAuditLog`, `IAuditContext` | Audit | §12.2 | E1, E3, E8 |

`Replication.Application` referencia solo `Contracts` de otros módulos. Ningún módulo referencia `Replication.Contracts` salvo Notifications (eventos y consultas), el Host (pasos de reinicio y exclusiones) y los adaptadores de entrada (test de arquitectura de 0350).

## 4. Adaptadores previstos

| Proyecto | Implementa | Notas |
|---|---|---|
| `src/Shared/DeviceCloud.Export.LocalDisk` (nuevo) | **Formato de disco v1** (§5): rutas, marcador, manifiesto SQLite, codificación de nombres, planificador puro, escritura atómica, papelera, bloqueo y verificación, sobre el puerto `IExportFileSystem` | Biblioteca compartida por el servidor y el agente, sin referencias a código de servidor ni del agente; única dependencia `Microsoft.Data.Sqlite` (aprobada en Q94 para el agente; ADR-0019 exige `manifest.sqlite`) **(decisión local)** |
| `DeviceCloud.Adapters.Replication.LocalDisk` (existe vacío) | `IReplicationTarget` e `IServerDiskScanner`; `IExportFileSystem` para Linux con `openat`/`O_NOFOLLOW` (`LibraryImport`) | Solo Linux (el contenedor) |
| `DeviceCloud.Replication.Infrastructure` | Repositorio, unidad de trabajo, `IDatabaseDumper`/`IDatabaseRestorer` (procesos `pg_dump`/`pg_restore`), `IExportThrottle` | El cliente de PostgreSQL de la imagen (§7.3) |
| `DeviceCloud.Adapters.Replication.S3` (existe vacío) | E11 | - |
| En memoria (tests) | `IReplicationTarget` de referencia de la suite | `tests/Contracts` |

## 5. Formato del disco (versión 1)

### 5.1 Estructura

ADR-0019, con los nombres fijados aquí **(decisión local)**:

```
<raíz del disco>/DeviceCloud-Export/
  .devicecloud-target.json            # marcador (§5.2)
  .devicecloud/
    manifest.sqlite                   # manifiesto del export (§5.3)
    lock                              # bloqueo con latido (§5.5)
    tmp/                              # temporales de escritura; se vacía al abrir la sesión
    trash/<aaaammdd-runId>/<ruta>     # papelera del disco (§5.5)
    versions/{hh}/{hash}              # CAS: Versiones anteriores, Versiones de Nodos en la papelera, contenido sin sitio en el árbol
    db-dump/devicecloud.dump          # volcado confirmado (solo servidor completo con volcado)
    db-dump/dump-info.json            # versiones, instantánea, suma SHA-256 del volcado, Ejecución
    recovery-kit.txt                  # instrucciones de reconstrucción, sin secretos (§8.3)
    README.txt                        # qué es esta carpeta, en español, para quien la abra sin la app
  <Espacio>/<árbol legible con la Versión actual de cada fichero>
```

- **Servidor completo y Espacios**: cada Espacio en `<nombre del Espacio>/` (los nombres de Espacio son únicos en la instancia, [storage.md §2.3](storage.md#23-nombres-y-normalización)).
- **Selección de carpetas y ficheros**: cada raíz en `<Espacio>/<ruta desde la raíz del Espacio>`; en un **Destino del PC**, la ruta se recorta como las migas de E5 ([storage.md §12.2](storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55)): los antepasados que el usuario no puede leer no se nombran y la raíz cuelga de `Compartido/<nombre de la raíz>` (con ` (n)` si colisiona) **(decisión local: no revelar nombres sin `read`)**.
- `{hh}` son los dos primeros caracteres hexadecimales del SHA-256.

### 5.2 Marcador

```json
{ "format": "devicecloud-export-target", "formatVersion": 1,
  "targetId": "…", "registrationId": "…", "instanceId": "…",
  "location": "server" | "device", "deviceId": "…" | null,
  "name": "Disco azul", "createdAt": "2026-11-23T10:00:00Z" }
```

- Sin secretos (decisión del usuario): todo lo que contiene lo puede copiar quien tenga el disco. JSON estricto, como mucho 64 KiB; campos desconocidos se ignoran; `formatVersion` mayor que la admitida → `Invalid(unsupported_format)`.
- **Validación** al detectarlo (§9.1, §9.4) **(decisión local)**:

| Resultado | Condición | Efecto |
|---|---|---|
| `Valid` | `targetId` de un Destino no `Retired` de esta instancia, mismo `registrationId`, misma ubicación (servidor, o el Dispositivo que lo informa) y misma identidad del sistema de ficheros (`fsUuid`, o tipo y tamaño si no hay UUID) | Conectado; disparo «al conectar» si toca (en el servidor, solo con `fsUuid`, §9.1) |
| `RegisteredElsewhere` | Marcador `Valid` de **otro** Destino no `Retired` de esta instancia, en otra ubicación (otro Dispositivo, o el servidor frente a un PC) | Ni se exporta ni se puede registrar: `409 disk_registered_elsewhere`. El nombre de ese otro Destino solo se muestra a quien lo puede ver |
| `Unknown` | Otra instancia (sin las condiciones de `InstanceChanged`) o un Destino que no existe | Se muestra como candidato con marcador ajeno; registrarlo pide confirmación y reescribe el marcador |
| `InstanceChanged` | Mismo `targetId` de un Destino en `Disabled(server_restored)` de esta instancia, mismo `registrationId` y misma identidad del sistema de ficheros (`fsUuid`, o tipo y tamaño si no hay UUID), pero **`instanceId` distinto** del actual: el caso de `restore-from-export --new-instance-id` (ADR-0049, D5) | **No se exporta** (el Destino sigue `Disabled(server_restored)`). Se muestra como disco readoptable. El dueño lo puede **adoptar** desde la PWA (§6), con confirmación y la prueba de reautenticación `export_dump` si el perfil lleva volcado. Si la identidad del sistema de ficheros no coincide, el marcador se trata como `IdentityMismatch` o `Unknown`, no como `InstanceChanged` |
| `Stale` | `registrationId` distinto o Destino `Retired` | Igual que `Unknown` |
| `IdentityMismatch` | Todo coincide salvo la identidad del sistema de ficheros: un **marcador copiado o falsificado** en otro disco | **No se exporta**. Se audita `replication.target.marker_mismatch`, el Destino lo muestra y, si había un disparo, la Ejecución acaba `Failed(marker_mismatch)` (aviso). El dueño puede **adoptar** el disco desde la PWA (§6) |
| `Duplicate` | Dos volúmenes conectados a la vez con el mismo `targetId` | Ninguno se exporta hasta que quede uno |
| `Invalid` | No se puede leer, demasiado grande, JSON no válido, enlace simbólico | Se ignora y se registra en el log |

### 5.3 Manifiesto del export

`manifest.sqlite`, `journal_mode=DELETE` y `synchronous=FULL` (más robusto que WAL en un disco extraíble) **(decisión local)**. Tablas:

```
format(key PK, value)              -- manifestFormat = 1, layoutFormat = 1, createdBy, instanceId, targetId
runs(runId PK, kind, trigger, startedAt, consistentAt, finishedAt?, state, profile json, committed bool, stats json)
spaces(spaceId PK, name, diskName)
nodes(nodeId PK, spaceId, parentId?, kind, name, trashed)                  -- metadatos de lo exportado
versions(versionId PK, nodeId, sha256, size, sourceMTime, uploadedAt, isCurrent, placement{tree|cas|none})
tree_files(diskPath PK, nodeId, versionId, sha256, size, mtime, writtenAt, verifiedAt?, corrupt bool)
cas_blobs(sha256 PK, size, writtenAt, verifiedAt?, corrupt bool)
name_encodings(diskPath PK, originalPath, reason)                          -- §5.4
trash(trashPath PK, originalPath, sha256?, reason{deleted|replaced|out_of_scope|purged_on_server|moved}, movedAt, purgeAfter)
dump_blobs(sha256 PK)                                                      -- Blobs que referencia el volcado confirmado
acl(nodeId, principalType, principalId, principalName, allow, deny, inheritanceCut)   -- solo en Destinos del servidor
```

- **Versión del formato**: `manifestFormat` y `layoutFormat` enteros. Una versión **mayor** que la del lector → `UnsupportedFormat`: no se escribe nada y la Ejecución acaba `Failed(unsupported_format)` (un agente antiguo no estropea un disco que actualizó un servidor nuevo). Una versión menor se migra en la misma sesión, dentro de una transacción, después de copiar el manifiesto a `manifest.sqlite.bak-<versión>` **(decisión local)**.
- **ACL** solo en los Destinos del servidor y **informativa**: la reconstrucción exacta sale del volcado (§8). En un Destino del PC no hay ACL: revelaría principales a quien quizá no tiene `share` **(decisión local, decisión del usuario «no se revela»)**.
- El manifiesto es el **estado de réplica** de `LocalDisk` (ADR-0040): la Ejecución compara su inventario con `tree_files` y `cas_blobs`.

### 5.4 Nombres y rutas en el disco

Decisión de ADR-0019: los nombres no válidos en el sistema de ficheros destino se **codifican** y se **registran** en el manifiesto. Reglas **(decisión local)**:
- **Perfil de nombres** fijado al registrar el disco según su sistema de ficheros, y guardado en el Destino y en el manifiesto (no cambia entre Ejecuciones): `WindowsCompatible` para NTFS, exFAT y FAT; `Posix` para ext4, btrfs y xfs.
- `WindowsCompatible`: cada carácter de `\ : * ? " < > |` y de control se sustituye por `%XX` (bytes UTF-8 en hexadecimal); el punto o espacio finales, por `%2E`/`%20`; los nombres reservados (`CON`, `PRN`, `AUX`, `NUL`, `COM0`–`COM9`, `LPT0`–`LPT9`, con o sin extensión) llevan `_` delante. A diferencia del ZIP de E5, la codificación es **reversible** y queda en `name_encodings`.
- `Posix`: Storage ya prohíbe `/` y NUL; no se codifica nada.
- **Unicode**: se escribe en **NFC** (el `NormalizedName` de Storage ya es NFC); al leer el disco, un nombre que solo difiere en la normalización (NFD, por ejemplo copiado desde macOS) se trata como el mismo fichero.
- **Mayúsculas**: Storage ya impide dos hermanos activos que solo difieran en mayúsculas (`NormalizedName`), pero la codificación puede crear una colisión (`a:b` → `a%3Ab` junto a un `a%3Ab` real) o el sistema de ficheros puede plegar distinto que `ToUpperInvariant`. Ante cualquier colisión en el disco, el segundo (orden de `NodeId`) recibe ` (~n)` antes de la extensión; la asignación se guarda y se mantiene en las Ejecuciones siguientes.
- **Longitud de un segmento**: si tras codificar supera 255 unidades UTF-16 (o 255 bytes en `Posix`), se recorta la base y se añade `~<8 hex del SHA-256 del nombre original>` conservando la extensión.
- **Longitud de la ruta**: los Destinos del servidor (Linux) admiten hasta `PATH_MAX` (4096 bytes); el agente de Windows escribe con rutas extendidas (`\\?\`). Una ruta relativa de más de `WindowsReadablePathChars` (240, **propuesta local**, para que `X:\DeviceCloud-Export\` + ruta quepa en `MAX_PATH`) se escribe igual pero se anota como aviso `path_long_for_windows` en el informe. Si la ruta no cabe en el sistema de ficheros, el contenido va al CAS (`versions/{hh}/{hash}`) con `placement = cas` y el aviso `path_too_long`; con perfil «solo la Versión actual» también, para no perder el fichero.
- **Tamaño máximo de fichero** (FAT32: 4 GiB − 1): un fichero que el sistema de ficheros no admite no se intenta escribir; se registra `file_too_large_for_fs` (error) y se omite en esta y en las siguientes Ejecuciones mientras no cambie su hash o el disco, sin reintentos sin fin. No hay hueco en el CAS (está en el mismo sistema de ficheros) **(decisión local)**.

### 5.5 Escritura, papelera y bloqueo

- **Escritura atómica**: cada fichero se escribe en `.devicecloud/tmp/<aleatorio>.part` (creado con `O_CREAT|O_EXCL|O_NOFOLLOW`), se calcula su SHA-256 mientras se escribe y se compara con el esperado, `fsync`, se fija su `mtime` a la `SourceMTime` de la Versión y se **renombra** a su sitio dentro del mismo manejador de carpeta; después se registra en el manifiesto (en lotes de 100 ficheros o 30 s, **propuesta local**). Un fichero renombrado y no registrado (corte entre los dos pasos) se reconoce en la siguiente Ejecución por su hash (§9.7).
- **Sin escapar de la carpeta**: toda ruta se recorre desde el manejador de `DeviceCloud-Export/` por segmentos, sin seguir enlaces simbólicos, *junctions* ni puntos de montaje (`openat` con `O_NOFOLLOW|O_DIRECTORY` en Linux; `FILE_FLAG_OPEN_REPARSE_POINT` en Windows, como la restauración de E6). Un segmento que resulte ser un enlace o un fichero donde se esperaba una carpeta → incidencia `unsafe_path` y ese elemento no se escribe.
- **Papelera del disco** (decisión del usuario): lo que deja de estar en el inventario (borrado o movido en el servidor, fuera del alcance, sin `read` en un PC) y la Versión actual que se sustituye con perfil «solo la actual» se **mueven** (renombrado, sin copia) a `.devicecloud/trash/<aaaammdd-runId>/<ruta>`; con perfil «también las anteriores», la Versión sustituida pasa al CAS en vez de a la papelera. Los Blobs del CAS que ya no referencia ninguna Versión del inventario (purgadas en el servidor) también van a la papelera. Se purgan pasados `DiskTrashDays` (30 por defecto, por Destino) en un **único momento**: al final de una Ejecución confirmada, después de reescribir `dump_blobs`, y nunca si el hash está en `dump_blobs`. Con `DiskTrashDays = 0` se purga todo lo que no está en `dump_blobs` en ese mismo momento (no «en el acto» al moverlo) **(decisión local)**.
- **Movidos y renombrados en el servidor**: si un `NodeId` cambia de ruta con el mismo hash, el fichero se **renombra** en el disco en vez de copiarse otra vez **(decisión local)**.
- **Bloqueo del disco**: `.devicecloud/lock` creado con `O_EXCL`, con la Ejecución, el equipo y un latido cada 60 s; uno sin latido desde `DiskLockStaleAfter` (10 min, **propuesta local**) se puede tomar. Junto con el índice único de §2.1, impide dos exports a la vez sobre el mismo disco, también desde dos procesos o dos equipos.

## 6. Casos de uso

`CurrentPrincipal` de Identity. «Superadmin Pwa» = rol `superadmin` en Sesión `Pwa` (ADR-0025). «Dueño Pwa» = el dueño del Dispositivo en Sesión `Pwa`. Los admins **no** tienen permiso especial de export (decisión del usuario). Una Sesión `Device` en estas rutas → `403 session_kind_not_allowed`; un Token o una Sesión `OAuthClient` → `403 interactive_session_required` (MCP usa sus propios casos de uso, §11).

| Caso de uso | Entrada | Salida | Errores | Permiso |
|---|---|---|---|---|
| `ListExportTargets` | - | Destinos visibles: del servidor (superadmin) y de sus Dispositivos. Cada raíz del perfil se filtra con `AuthorizeManyAsUserAsync` como el usuario que llama: las que no puede leer salen como «sin acceso» (solo el id, sin nombre ni ruta) **(decisión local)** | - | Superadmin Pwa: todos los del servidor y los suyos; resto: los de sus Dispositivos |
| `ListServerDiskCandidates` | - | Candidatos del servidor (§9.1) | `export_disks_not_configured` | Superadmin Pwa |
| `ListDeviceDiskCandidates` | `deviceId` | Volúmenes que informó el agente | `device_not_found` | Dueño Pwa |
| `RegisterServerTarget` | nombre, `candidateId`, perfil, disparo, verificación, papelera, atraso, `acknowledgePlaintext`, `reauthProof?` | Destino `Active` (marcador escrito) | `candidate_not_found`, `disk_not_connected`, `disk_already_registered`, `disk_registered_elsewhere`, `target_name_taken`, `foreign_marker_not_confirmed`, `invalid_profile`, `invalid_schedule`, `plaintext_not_acknowledged`, `reauthentication_required`, `reauthentication_invalid`, `marker_write_failed` | Superadmin Pwa; con volcado, reautenticación `export_dump` (§7.4) |
| `RegisterDeviceTarget` | `deviceId`, `candidateId`, nombre, perfil (sin volcado), disparo, verificación, papelera, atraso, `acknowledgePlaintext` | Destino `PendingMarker` | Los anteriores, `device_not_eligible` (revocado, `relink_required`, Android), `too_many_targets` (`MaxTargetsPerDevice`) y `404 node_not_found` | Dueño Pwa; `read` sobre cada raíz como el usuario sin bases (ADR-0041) |
| `UpdateTarget` | `targetId`, `If-Match`, cambios | Destino | `target_not_found`, `412 precondition_failed`, los de validación | Superadmin Pwa (servidor) / dueño Pwa (PC); activar el volcado exige reautenticación |
| `UnregisterTarget` | `targetId` | `204`; Destino `Retired`. No toca el disco (el marcador queda `Stale`) | `target_not_found`, `export_run_active` | Igual |
| `DisableTarget` / `EnableTarget` | `targetId` | Destino | `target_not_found`, `target_retired`, `device_not_eligible` | Igual |
| `AdoptDisk` | `targetId`, `candidateId` (o volumen del PC) con marcador `IdentityMismatch` **o** `InstanceChanged`, `confirm` (obligatorio en `InstanceChanged`), `reauthProof?` | `IdentityMismatch`: la identidad del disco pasa a ser la del candidato. `InstanceChanged` (ADR-0049): se **reescribe el `instanceId` del marcador** con el actual y se conservan el export, su manifiesto y la papelera del disco; el Destino **sigue** `Disabled(server_restored)` hasta que su dueño lo reactive. Se audita como cualquier `AdoptDisk` | `candidate_not_found`, `marker_not_mismatched` (el marcador no está en ninguno de los dos estados), `target_not_restored` (409, `InstanceChanged` con un Destino que no está `Disabled(server_restored)`), `adoption_not_confirmed` (400), `reauthentication_required` y `reauthentication_invalid` si el perfil lleva volcado, `marker_write_failed`, `412 precondition_failed` | Igual: superadmin Pwa para los Destinos del servidor, dueño Pwa para los de un PC |
| `RequestExportRun` | `targetId`, `override?` (perfil), `verifyFull?` | `202` con la Ejecución (servidor) o `RunRequestedAt` (PC) | `target_not_found`, `target_disabled`, `disk_not_connected` (servidor), `export_run_active`, `invalid_profile`, reautenticación si el *override* añade el volcado | Igual |
| `RequestVerifyRun` | `targetId` | Ejecución `Verify` (relee y comprueba todo el manifiesto) | Los anteriores | Igual |
| `CancelExportRun` | `runId` | Ejecución `Cancelled`; **excepción**: si en ese momento el disco no está conectado (extraído, o el volumen ya no lo informa el agente), la Ejecución termina `Interrupted(disk_disconnected)` y no `Cancelled`, porque no se puede cerrar limpiamente un export en un disco que ya no está | `run_not_found`, `export_run_not_active` | Igual |
| `ListExportRuns` / `GetExportRun` / `ListExportRunIssues` | `targetId` / `runId` / `runId`, cursor | Ejecuciones, informe, incidencias | `target_not_found`, `run_not_found`, `invalid_cursor` | Igual (lectura) |
| `GetReplicationHealth` | - | §12.3 | - | Superadmin Pwa |
| Protocolo del agente (§10.2) | - | - | - | Sesión `Device` del Dispositivo del Destino |

- **Superadmin y Destinos del PC**: un superadmin ve y gestiona los Destinos de **sus** Dispositivos como cualquier usuario; los Destinos de los PCs de otros usuarios los ve solo en el panel de salud (nombre, estado y recuentos, sin rutas) **(decisión local: el export del PC es del usuario; el superadmin no tiene acceso de gestión a él)**.
- **Lectura del superadmin de Ejecuciones del servidor**: las incidencias llevan rutas relativas; las ve un superadmin en Sesión `Pwa` (que puede leer todo), auditado como `storage.superadmin.access` agregado.

## 7. Volcado de la base de datos

### 7.1 Cuándo
Solo en un Destino del servidor con perfil «servidor completo» y volcado (decisión de ADR-0019 y del usuario). Nunca desde un PC.

### 7.2 Cómo
[ADR-0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md): misma instantánea que el inventario (`pg_export_snapshot` en la transacción de Storage y `pg_dump --snapshot`), formato *custom*, `--exclude-table-data` con el catálogo de exclusiones (`IDumpExclusionContribution` de cada módulo; test que falla con columnas con secretos sin clasificar; todos los módulos aportan sus **columnas permitidas** con justificación, [ADR-0048](../adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md): en E10, Replication declara `DeviceExportVolume.VolumeKey` (C2) y E11 añade las de [replication-s3.md §8](replication-s3.md#8-cifrado-y-custodia-de-la-clave)), proceso en baja prioridad (`nice 19`, `ionice -c3`), salida a `.devicecloud/tmp/dump-<runId>.part` con su SHA-256; se coloca en `db-dump/` solo al confirmar la Ejecución (§9.3, paso 8), sustituyendo de forma atómica al anterior, junto con `dump-info.json`:

```json
{ "format": 1, "runId": "…", "consistentAt": "…", "sha256": "…", "bytes": 123,
  "postgres": {"server": "17.6", "pgDump": "17.6"}, "app": {"version": "1.3.0", "migrations": {"identity": "…", "storage": "…"}},
  "excludedTables": ["identity.DataProtectionKeys", "…"], "blobCount": 1234, "missingBlobs": ["<sha256>", "…"] }
```

- **Certificado del anillo** (nota de referencia al catálogo de ADR-0042; [Q133](../research/04-handoff-especificador.md#preguntas-abiertas), [ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md)): está fuera de la base de datos y del volumen, montado como secreto. **Nunca** va al volcado, al disco de export ni a la réplica, y el código del export no lee `/run/secrets`. No es una entrada de `IDumpExclusionContribution` porque no hay tabla que excluir. El servidor reconstruido genera el suyo al instalarse ([identity.md §19.6](identity.md#196-volcado-exports-y-réplica)). Lo prueba 0450.
- **Blobs que faltan**: el volcado se confirma cuando se han intentado copiar **todos los Blobs del inventario**, aunque alguno falte en el servidor (`blob_missing`); los que faltan van en `missingBlobs` y la restauración los trata como Versiones sin contenido (§8.1, paso 5) **(decisión local)**.
- **Límites** (ADR-0042, punto 4): `nice`/`ionice` solo afectan al proceso `pg_dump`, no al proceso del servidor de PostgreSQL que lee los datos; la transacción de la instantánea retiene el horizonte de VACUUM y la cortaría un `idle_in_transaction_session_timeout` del servidor (la transacción del inventario hace una consulta trivial cada minuto mientras espera al volcado). `DumpMaxDuration` (2 h, **propuesta local**, tiempo propio del volcado, que se suma al de la construcción del inventario, §9.8) → `Failed(dump_timeout)`.

### 7.3 Versión de `pg_dump`
- La imagen del servidor lleva el cliente de PostgreSQL de la **misma versión mayor** que la imagen `postgres` del compose (hoy 17) **(decisión local; lo añade 0363 al Dockerfile de 0012)**.
- Antes de cada volcado, `GetToolInfoAsync`: si la versión mayor de `pg_dump` es **menor** que la del servidor, `Failed(dump_tool_too_old)`; si es mayor, se admite (`pg_dump` vuelca servidores anteriores). El panel de salud lo muestra.

### 7.4 Reautenticación
Registrar con volcado, activarlo, lanzar con un *override* que lo añade o adoptar un disco cuyo perfil lo lleva exige `reauthProof` de `POST /api/auth/reauthenticate` con `purpose: "export_dump"` y `targetId` = el Destino (o el `candidateId` al registrar) ([identity.md §17](identity.md#17-ampliaciones-de-e10)). Sin prueba, `403 reauthentication_required`; con una prueba no válida, `403 reauthentication_invalid` con su `reason`. Las Ejecuciones de un Destino que ya lleva el volcado no la piden.

## 8. Reconstrucción del servidor

### 8.1 Comando
`devicecloud-server restore-from-export <ruta a DeviceCloud-Export> [--dry-run] [--json] [--new-instance-id]`, en el contenedor del servidor con el disco montado, como `identity recover` (no levanta la API). Pasos ([ADR-0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md)):

**Progreso y reanudación** **(decisión local)**: el comando guarda el `runId` del volcado y el último paso terminado en un fichero de progreso (`restore-progress.json` junto a los datos del servidor, escrito de forma atómica) y, desde el paso 2, también en `RestoreProgress`. Al arrancar: sin progreso, o con progreso de **otro** volcado, aplica la comprobación de destino vacío del paso 1; con progreso del **mismo** volcado, se salta esa comprobación y sigue desde el paso siguiente al último terminado (los pasos 3–6 son idempotentes). Al terminar, el progreso queda como `completed` y una segunda ejecución no hace nada.

1. **Comprobaciones** (sin escribir nada): estructura y marcador; `manifestFormat` admitido; Ejecución del volcado confirmada; SHA-256 del volcado; si no hay progreso del mismo volcado, base de datos **vacía** (sin esquemas de la aplicación) y almacén de Blobs **vacío** (`restore_target_not_empty`); versión de la aplicación del volcado ≤ la actual (`export_from_newer_version`); versión mayor de PostgreSQL del servidor ≥ la del volcado y `pg_restore` ≥ la del volcado (`restore_postgres_too_old`). Con `--dry-run` termina aquí con un informe de lo que haría (Blobs encontrados y que faltan).
2. `pg_restore --single-transaction --exit-on-error --no-owner --no-privileges`.
3. Migraciones pendientes de cada módulo (las mismas del arranque).
4. **Blobs**: por cada `Blob` `Present`, busca su contenido por hash en el disco con el manifiesto (árbol, `versions/`, papelera del disco), lo lee comprobando el SHA-256 y lo guarda con `IBlobStore.PutAsync`. 4 en paralelo; reanudable (lo ya guardado se salta con `ExistsAsync`).
5. **Lo que falta** ([storage.md §16.3](storage.md#163-reconstrucción)): Versiones sin Blob se borran (si era la actual, pasa a serlo la siguiente por la clave de §2.4 de Storage; un `File` sin Versiones se purga), miniaturas sin Blob se reencolan, Blobs sin contenido se borran del índice, contadores recalculados. Todo queda en el informe.
6. **Pasos de reinicio** (`IPostRestoreStep`, en orden): Identity (Tokens revocados con motivo `restored_from_export`, Dispositivos en `relink_required` con ese motivo y `CredentialId = null`, Invitaciones invalidadas; sin credenciales de usuario, que no viajan), Approvals (`Pending` → `Expired`, `Executing` → `Interrupted`), Backup (Ejecuciones activas → `Abandoned(server_restored)`, reservas liberadas), Ingest (subidas → caducadas), Notifications (canales webhook `Disabled(secret_unreadable)`, canales Web Push borrados, entregas pendientes descartadas), Replication (Ejecuciones activas → `Interrupted(server_restored)`; **todos** los Destinos → `Disabled(server_restored)`, también el del disco de origen, para que ningún disparo pise su volcado bueno; con `--new-instance-id`, `InstanceId` nuevo y los marcadores de los discos pasan a `InstanceChanged` (§5.2), que el dueño readopta con `AdoptDisk`), Storage (tareas de miniaturas).
7. Informe `restore-report.json` (también en la salida) y auditoría `replication.restore.completed` (principal Sistema) con los recuentos. El anillo de Data Protection, las claves de OpenIddict y las claves VAPID se generan en el primer arranque normal.

### 8.2 Qué cambia para los usuarios
Las contraseñas **no** viajan (decisión del usuario U1, revisión del PR #22, resuelve [Q127](../research/04-handoff-especificador.md#preguntas-abiertas)): el superadmin entra con `identity recover --user <superadmin>` (enlace de restablecimiento en la salida estándar, [identity.md §9](identity.md#9-seguridad)) y emite desde la PWA Invitaciones `PasswordReset` al resto de usuarios; cada uno fija su contraseña nueva con su enlace. Los Dispositivos se revinculan (aviso `device.relink_required` por la reconciliación de E9); los Tokens y las conexiones de IA se emiten de nuevo; los webhooks se reconfiguran y Web Push se vuelve a activar; los Destinos de export se reactivan a mano; los cursores y tickets antiguos no valen. Las ACL, los Jobs, los Espacios, las cuotas, los ajustes y la auditoría se conservan.

### 8.3 Kit de recuperación
`recovery-kit.txt` (y `docs/setup/recuperacion-desde-export.md`, que crea 0373): qué es el disco, fecha y Ejecución del volcado, versión de la aplicación y de PostgreSQL con las que se hizo, pasos para levantar un servidor nuevo con esa versión, montar el disco y ejecutar el comando (y cómo repetirlo si se corta), qué no incluye (claves, Sesiones, **contraseñas**, secretos de canales) y qué hacer después: `identity recover` para el superadmin, Invitaciones `PasswordReset` para el resto, revincular los Dispositivos, reactivar los Destinos, rotar los secretos de los clientes OAuth confidenciales. Advierte de que, si el servidor original sigue en marcha, hay que usar `--new-instance-id` para no tener dos servidores con el mismo `InstanceId` reclamando los mismos discos. **Sin secretos.**

## 9. Flujos

### 9.1 Detección de discos en el servidor (a revisar con S4)
- El contenedor monta el directorio del host `MountRoot` (`/media` por defecto) con propagación `rslave` y en lectura y escritura (ADR-0019, issue 0012, spike S4). `ScanServerDisks` (cada 30 s, **propuesta local**) lee `/proc/self/mountinfo` y toma los puntos de montaje **bajo** `MountRoot` (prefijo con separador, tras decodificar los escapes `\040`), de los tipos admitidos (`ext4`, `exfat`, `ntfs`, `ntfs3`, `fuseblk`, `vfat`, `btrfs`, `xfs`; `tmpfs` solo en tests).
- **Solo puntos de montaje**: nunca un directorio vacío de `MountRoot` (si el disco se desmonta, su carpeta suele quedarse y escribir en ella llenaría el disco del host) **(decisión local)**. `MountRoot` se resuelve una vez al arrancar y no puede ser `/`.
- Cada candidato se abre desde `MountRoot` por segmentos sin seguir enlaces; `DeviceCloud-Export` tiene que ser una carpeta real y el marcador un fichero regular.
- **Identidad** (decisión del usuario U3, revisión del PR #22): `fsUuid` del sistema de ficheros si el contenedor lo puede obtener; si no, la **identidad de reserva** (tipo y tamaño). Cómo obtener el UUID dentro del contenedor lo decide **S4** (0008 probará montar `/dev/disk/by-uuid` en solo lectura). Con la identidad de reserva, un marcador copiado a otro disco del mismo tipo y tamaño pasa por `Valid` (**riesgo residual**, §14 y §15). Por eso, **mientras un Destino del servidor no tenga `fsUuid`, su disparo «al conectar» queda desactivado**: el manual y el programado sí funcionan (exigen un humano o una pauta, no basta con enchufar un disco).
- Actualiza `ServerDiskCandidate` y, para los marcadores `Valid`, `Connected`, `ServerMountPath`, `FreeBytes`, `TotalBytes` del Destino. Un Destino que deja de verse pasa a `Connected = false`.

### 9.2 Registro
- **Servidor**: el superadmin elige un candidato sin marcador, o con uno `Unknown`/`Stale` confirmando que lo sustituye (`foreign_marker_not_confirmed` si no lo confirma); un candidato `RegisteredElsewhere` se rechaza con `disk_registered_elsewhere`. El caso de uso escribe el marcador de forma atómica, crea el manifiesto vacío y deja el Destino `Active`.
- **`marker_write_failed`** (409) es un **error síncrono del registro** (y de `AdoptDisk`): si el servidor no puede escribir el marcador o el manifiesto vacío (disco de solo lectura, lleno, extraído a medias), el Destino **no se crea** (o la adopción no cambia nada), no hay aviso de Notifications (no hay Destino al que avisar ni tipo de aviso) y el error lo ve quien lo pidió en la PWA al momento ([pwa.md §18.4](pwa.md#184-errores-nuevos-tabla-de-6)). Queda en la auditoría: la entrada `replication.target.registered` (o `.adopted`) con resultado `failed` y `Details.reason = marker_write_failed` **(decisión local)**.
- **Carpeta ajena** **(decisión local)**: nunca se reutiliza un manifiesto con otro `targetId`. Si el disco ya tiene un `DeviceCloud-Export/` que no es de este Destino (marcador `Unknown` o `Stale`, o manifiesto de otro `targetId`), se **renombra** a `DeviceCloud-Export.previo-<aaaammdd-hhmmss>/` y se crea uno nuevo; la carpeta renombrada no se purga nunca de forma automática (la PWA lo avisa al registrar).
- **PC**: el dueño elige un volumen que informó el agente; el Destino queda `PendingMarker` y el agente escribe el marcador y lo confirma (§10.2), con la identidad del volumen.
- **Aviso en claro** (decisión del usuario): la PWA muestra «El export se guarda sin cifrar: cualquiera con el disco podrá leer los ficheros. Cifra el volumen con BitLocker, VeraCrypt o LUKS» y el alta exige `acknowledgePlaintext`.

### 9.3 Ejecución de export en el servidor
1. **Arranque**: `RequestExportRun` (o un disparo, §9.5) crea la Ejecución `Preparing` si el Destino está `Active`, conectado con marcador `Valid` y sin otra activa; `ExportWorker` (en `DeviceCloud.Jobs`, como mucho `MaxConcurrentServerExports` = 1, **propuesta local**) la toma.
2. **Sesión**: `OpenSessionAsync` (bloqueo del disco, formato, temporales borrados).
3. **Inventario** en una transacción `REPEATABLE READ` de solo lectura de Storage (`IStorageExportReads.BeginSnapshotAsync`): Espacios del alcance (servidor completo: todos los `Active`), carpetas y `File` activos con su Versión actual y, con «también las anteriores», todas las Versiones no actuales y las de los Nodos en la papelera (al CAS). Sin filtro de permisos (lo pidió un superadmin). Se guarda en `ExportRunItem` por lotes; `ConsistentAt` = hora de la instantánea. Con volcado, `pg_dump --snapshot` arranca dentro de esa transacción, que sigue abierta hasta que termina el volcado.
4. *(Sin paso: la purga de la papelera del disco se hace una sola vez, al final del paso 8, §5.5.)*
5. **Copia** por orden: Versiones actuales del árbol, después el CAS, y dentro de cada grupo por Espacio y ruta. Para cada elemento: si el manifiesto ya tiene esa ruta con ese hash → nada; mismo `NodeId` en otra ruta con el mismo hash → renombrar; si no, leer el Blob (`OpenBlobAsync`, con el `IExportThrottle` de la instancia) y escribirlo (§5.5); la Versión sustituida va al CAS o a la papelera.
6. **Lo que sobra**: rutas del manifiesto que no están en el inventario → papelera del disco con su motivo. Con un ***override* más estrecho** que el perfil por defecto, solo se consideran las rutas que caen **dentro de las raíces del *override***: lo que cubre el perfil por defecto y queda fuera del *override* no se toca **(decisión local)**.
7. **Metadatos**: `spaces`, `nodes`, `versions` y (servidor) `acl` en el manifiesto; `recovery-kit.txt` y `README.txt`.
8. **Confirmación**: si hay volcado, cuando se han intentado copiar **todos los Blobs del inventario** (los que faltan en el servidor quedan en `missingBlobs`, §7.2), se coloca `db-dump/` y se reescribe `dump_blobs`; `CommitAsync` marca la Ejecución confirmada en el manifiesto; después se purga la papelera vencida respetando `dump_blobs`. Sin la confirmación, el volcado anterior sigue siendo el bueno (sus Blobs siguen en el disco: nada de lo que referencia se ha purgado) y el panel de salud muestra `dumpStaleSince`. Un *override* sin volcado nunca toca el volcado anterior.
9. **Verificación** (§9.6) y **informe**; estado final, evento `ExportRunFinished`, auditoría.

Una Versión que cambia **durante** la Ejecución no entra en esta: la instantánea fija lo que se copia y el siguiente export lo recoge. Un Blob purgado y recogido por el GC entre la instantánea y su copia (solo si la Ejecución dura más que la gracia de 7 días del GC; `MaxRunDuration` es de 72 h, **propuesta local**) da `blob_missing` y la Ejecución termina `CompletedWithErrors`.

### 9.4 Ejecución de export en el PC (ADR-0041)
1. El agente consulta sus Destinos con sus Jobs (§10.2) e informa de los volúmenes que ve (con el marcador que encuentre).
2. Con el disco conectado y un disparo (§9.5), abre la Ejecución: `POST /api/replication/device/runs`. El servidor la crea `Preparing` y un trabajo construye el **inventario** como en §9.3 pero **filtrado** por `read` como el usuario sin bases (`AuthorizeManyAsUserAsync`, por niveles, una carpeta sin `read` corta su subárbol, regla de E5) y con las Versiones anteriores solo donde tiene `history`. Sin volcado ni ACL.
3. El agente pide el inventario por páginas, abre su sesión sobre el disco con la biblioteca de formato y aplica los pasos 4–8 de §9.3 descargando cada contenido por `GET …/content/{versionId}` (que **vuelve a autorizar**: si perdió `read` → `404`, incidencia `content_not_found`, el fichero no se escribe y, si estaba en el disco, va a la papelera del disco con `out_of_scope`).
4. Envía progreso (latido) y al final `complete` con los recuentos, las incidencias y el espacio libre. Sin latido en `DeviceRunInactivity` (30 min, **propuesta local**) → `Interrupted(inactivity)`.

### 9.5 Disparos
Decisión del usuario: manual, al conectar o programado («en la siguiente ventana con el disco conectado»), por disco.
- **Manual**: PWA o MCP (§11). En el servidor, la Ejecución se crea en el acto; en el PC, `RunRequestedAt` llega al agente en su siguiente consulta.
- **Al conectar**: cuando el disco pasa a conectado con marcador `Valid` y la última Ejecución empezó hace más de `OnConnectMinInterval` (1 h, **propuesta local**, para no repetir con conexiones intermitentes). En los Destinos del **servidor**, solo si el Destino tiene `fsUuid` (U3, §9.1); sin él, el alta y la edición rechazan `Trigger = OnConnect` con `invalid_profile` (`on_connect_requires_fs_uuid`) y la PWA muestra la opción desactivada con la explicación.
- **Programado**: cada ocurrencia del cron (zona del Destino) fija `ScheduleDueSince` si estaba vacío; con el disco conectado y `ScheduleDueSince` fijado, se lanza **una** Ejecución (las ocurrencias perdidas no se acumulan) y al terminar `Completed` o `CompletedWithErrors` se limpia. En el servidor lo hace `ScheduleExports` (cada minuto); en el PC lo calcula el agente con la pauta que recibe (como los Jobs de E4) y el servidor solo calcula el atraso.
- **Atrasado** (decisión del usuario: «disco sin conectar desde hace N días»): `DetectExportOverdue` (cada hora) marca `OverdueSince` en los Destinos programados con `ScheduleDueSince` más antiguo que `OverdueAfterDays` (7, **propuesta local**) y publica `ExportOverdue` una vez por episodio; se cierra al completar una Ejecución.

### 9.6 Verificación
Decisión del usuario: por defecto, releer y comprobar el hash del **1 % de lo escrito en la Ejecución, como mínimo 100 ficheros** (todos si hay menos); la verificación completa se lanza a mano (`RequestVerifyRun`) o se configura por disco (`VerifyMode = Full`). El 1 % y el mínimo de 100 son **decisión del usuario** (D9 de la auditoría de coherencia, 2026-11-24); los rangos admitidos son **propuesta local**.
- La muestra se elige al azar entre los ficheros y Blobs escritos en la Ejecución, más el volcado si se escribió (siempre se verifica entero).
- Se relee **después** del `fsync` y, en Linux, tras `posix_fadvise(DONTNEED)` para no leer la caché; en Windows no hay forma barata de saltarse la caché (limitación documentada: la verificación completa de una Ejecución posterior lee del disco) **(decisión local)**.
- Un fallo → incidencia `verify_mismatch`, `corrupt = 1` en el manifiesto (la siguiente Ejecución lo reescribe) y `CompletedWithErrors`. La verificación completa recorre todo el manifiesto (árbol, CAS y volcado) y puede tardar horas: es una Ejecución `Verify` con su propio informe.

### 9.7 Fallos y reanudación
| Caso | Qué pasa |
|---|---|
| **Disco lleno** | Antes de copiar se estima lo que falta (suma de lo nuevo) contra el espacio libre menos `MinFreeBytesMargin` (1 GiB, **propuesta local**): si no cabe, se avisa en el informe y se copia igualmente por orden (§9.3, paso 5) hasta que el libre baja del margen o llega `ENOSPC`: el temporal se borra, se confirma lo registrado y la Ejecución acaba `Failed(disk_full)` (aviso). El volcado no se coloca si su Ejecución no se completa |
| **Disco desconectado a mitad** | Error de E/S en el disco → `Interrupted(disk_disconnected)`; el manifiesto (transacciones SQLite) queda con lo registrado. La siguiente Ejecución es otra, incremental: lo ya escrito se salta por hash |
| **Corte entre renombrar y registrar** | Al abrir la sesión se vacía `tmp/`; en la copia, una ruta que existe en el disco sin fila (o con otro hash) en el manifiesto se rehashea: si coincide con el inventario se registra, si no se reescribe |
| **Caída del servidor o del agente** | `AbandonExportRuns` (cada 5 min) marca `Interrupted(server_restarted)` las Ejecuciones del servidor sin latido de su trabajador y `Interrupted(inactivity)` las del PC; el bloqueo del disco caduca a los 10 min |
| **Marcador cambiado mientras se exporta** | La sesión relee el marcador al confirmar; si cambió, `Failed(marker_mismatch)` sin colocar el volcado |
| **Manifiesto corrupto** | `PRAGMA quick_check` al abrir: si falla, se renombra a `manifest.sqlite.corrupt-<fecha>`, se crea uno nuevo y la Ejecución reconstruye el estado rehasheando el árbol (lento pero seguro); nada se borra del disco por ello |

### 9.8 Prioridad y límites (DoS)
Decisión del usuario: un export enorme no puede degradar los backups. **Propuestas locales**:
- **Un único limitador para toda la instancia** (`IExportThrottle`, cubo de fichas *singleton*), compartido por el export del servidor y por el endpoint de contenido del PC: `MaxReadBytesPerSecond` (64 MiB/s) en total, que baja a `ThrottledReadBytesPerSecond` (8 MiB/s) mientras haya Ejecuciones de backup en `Uploading` (`IBackupQueries.CountActiveUploadingRunsAsync`, consultado cada 30 s). Así varios PCs exportando a la vez no suman más que un export del servidor **(decisión local)**.
- Un export del servidor a la vez; como mucho `MaxActiveDeviceExportRuns` (8) Ejecuciones del PC activas en la instancia, `MaxActiveExportRunsPerUser` (2) por usuario, una por Destino y `MaxRunOpensPerTargetPerHour` (6) aperturas por Destino y hora (`429 too_many_export_runs` con `Retry-After`); como mucho `MaxTargetsPerDevice` (5) Destinos por Dispositivo (`409 too_many_targets`).
- El inventario se **borra al terminar** su Ejecución (no se guarda una semana); `PurgeOrphanInventories` (diario) borra los de Ejecuciones terminadas que quedaran por una caída.
- Inventario por lotes de 1000 con *keyset*; la **construcción del inventario** dura como mucho `InventoryMaxDuration` (2 h, `Failed(inventory_failed)` si se pasa) y no bloquea escrituras (solo lectura `REPEATABLE READ`). El **volcado** tiene su tiempo propio, `DumpMaxDuration` (2 h, §7.2), que se cuenta aparte: la transacción de la instantánea se mantiene abierta mientras el volcado espera su turno y corre, así que dura como mucho `InventoryMaxDuration + DumpMaxDuration` (4 h con los valores por defecto), siempre dentro de `MaxRunDuration` (72 h).
- `pg_dump` con `nice 19` e `ionice -c3`.
- Endpoints del PC: `ExportContentRequestsPerMinute` (600 por Dispositivo, partición propia del limitador de 0126), `MaxConcurrentExportDownloadsPerDevice` (4), páginas de inventario de como mucho 1000 en las 60 peticiones por minuto de `/api/backup/*`. El agente exporta en baja prioridad de CPU y E/S (ADR-0031).
- `MaxRunDuration` 72 h → `Interrupted(max_duration)`.

## 10. API REST

Problem Details con `code`. Fechas RFC 3339. `If-Match` con la `Version` del Destino en `PATCH`.

### 10.1 PWA (Sesión `Pwa`)

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/exports/targets` | - | `200 {targets: [{id, name, location, deviceId?, deviceName?, state, disabledReason?, connected, markerStatus?, freeBytes?, totalBytes?, profile: {scope: {kind, roots: [{nodeId, name, path}]}, versions, dbDump}, trigger, schedule?, verification, diskTrashDays, overdueAfterDays, lastRun?, lastSuccessfulRunAt?, overdueSince?, diskLow, version}]}` | `403` |
| `GET /api/exports/candidates?location=server` / `?deviceId=` | - | `200 {candidates: [{candidateId, label?, fsType, totalBytes, freeBytes, nameProfile, hasFsUuid, markerStatus, registeredTargetName?}]}`; `registeredTargetName` solo si quien llama puede ver ese Destino | `403 superadmin_required`, `404 device_not_found`, `409 export_disks_not_configured` |
| `POST /api/exports/targets` | `{name, location: {kind: "server"} \| {kind: "device", deviceId}, candidateId, profile, trigger, schedule?, verification?, diskTrashDays?, overdueAfterDays?, acknowledgePlaintext, reauthProof?}` | `201` Destino | §6 |
| `PATCH /api/exports/targets/{id}` | cambios, `reauthProof?` | `200` | §6 |
| `DELETE /api/exports/targets/{id}` | - | `204` | §6 |
| `POST /api/exports/targets/{id}/disable` · `/enable` | - | `200` | §6 |
| `POST /api/exports/targets/{id}/adopt` | `{candidateId, reauthProof?}` | `200` | §6 |
| `POST /api/exports/targets/{id}/runs` | `{override?: profile, verifyFull?}` | `202 {runId?, requested: true}` | §6 |
| `POST /api/exports/targets/{id}/verify` | - | `202` | §6 |
| `GET /api/exports/targets/{id}/runs?cursor` | - | `200 {items: [{runId, kind, trigger, state, endReason?, startedAt, finishedAt?, stats}], nextCursor}` | §6 |
| `GET /api/exports/runs/{runId}` · `/issues?cursor` | - | Informe e incidencias (`{code, severity, relativePath?, at}`) | §6 |
| `POST /api/exports/runs/{runId}/cancel` | - | `200` | §6 |
| `GET /api/admin/health/replication` | - | §12.3 | `403 interactive_session_required`, `403 superadmin_required` |

### 10.2 Protocolo del agente (Sesión `Device`)

[ADR-0041](../adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md); contrato en [protocolo-backup.md §10](protocolo-backup.md#10-ampliaciones-de-e10) (DTOs en `DeviceCloud.Contracts.Export.V1`). Cabecera `DeviceCloud-Protocol: 1`; cualquier otra Sesión → `403 device_session_required`. Cada petición comprueba **antes de nada** que el Destino es de ese Dispositivo y no está `Retired` (si no, `404 target_not_found`), y en las de una Ejecución, que es de ese Destino; las de contenido, además, que la Versión está en el inventario de la Ejecución **activa**.

| Método y ruta | Uso |
|---|---|
| `GET /api/replication/device/targets` | Destinos del Dispositivo con su perfil resuelto (sin rutas de antepasados ilegibles), disparo, pauta, verificación, papelera, `runRequested` y, en `PendingMarker`, el contenido del marcador que debe escribir; `ETag` |
| `PUT /api/replication/device/volumes` | Volúmenes que ve el agente: `{volumes: [{volumeKey, label?, fsType, fsUuid?, totalBytes, freeBytes, removable, marker?: {targetId, registrationId, status}}]}` (como mucho 32) |
| `POST /api/replication/device/targets/{id}/marker` | Confirma el marcador escrito: `{volumeKey, fsUuid?, fsType, totalBytes, nameProfile}` → `Active` |
| `POST /api/replication/device/runs` | `{targetId, trigger, requestId}` (idempotente por `requestId`) → `202 {runId, state}`; `409 export_run_active` con el `runId` activo |
| `GET /api/replication/device/runs/{id}` | Estado (`Preparing` mientras se hace el inventario), recuentos |
| `GET /api/replication/device/runs/{id}/items?cursor&limit` | Inventario por páginas (≤ 1000): `{kind, nodeId, versionId?, pathSegments[], sha256?, size?, sourceMTime?, isCurrent, placement}` |
| `GET /api/replication/device/runs/{id}/content/{versionId}` | Contenido con `Range`, `ETag: "sha256:<hex>"`; reautoriza `read` o `history` |
| `POST /api/replication/device/runs/{id}/progress` | Latido con recuentos |
| `POST /api/replication/device/runs/{id}/issues` | Lotes de incidencias (`{code, severity, relativePath?, versionId?}`) |
| `POST /api/replication/device/runs/{id}/complete` | `{state, endReason?, stats, verification, diskFreeBytes, diskTotalBytes}` |
| `POST /api/replication/device/runs/{id}/cancel` | Cancelación desde el agente (`Ctrl+C` del CLI). **Un disco expulsado no es una cancelación**: el agente envía `complete` con `state: interrupted` y `endReason: disk_disconnected`; si aun así llega un `cancel` con el volumen desconectado, el servidor termina la Ejecución en `Interrupted(disk_disconnected)` |

### 10.3 Códigos nuevos

`target_not_found` (404), `run_not_found` (404), `candidate_not_found` (404), `target_name_taken` (409), `disk_already_registered` (409), `disk_not_connected` (409), `export_run_active` (409), `export_run_not_active` (409), `target_disabled` (409), `target_retired` (409), `marker_not_mismatched` (409), `target_not_restored` (409), `adoption_not_confirmed` (400), `marker_write_failed` (409), `export_disks_not_configured` (409), `device_not_eligible` (409), `invalid_profile` (400, con `reasons`), `invalid_schedule` (400), `plaintext_not_acknowledged` (400), `reauthentication_required` (403), `reauthentication_invalid` (403, prueba caducada, ya consumida, de otro propósito o de otro objetivo; con `reason`), `too_many_export_runs` (429), `content_not_in_inventory` (404, sin revelar si existe), `disk_registered_elsewhere` (409), `foreign_marker_not_confirmed` (409), `too_many_targets` (409), `target_not_pending` (409), `export_run_not_ready` (409), `invalid_volumes` (400), `invalid_cursor` (400), `invalid_purpose` (400, Identity), `precondition_failed` (412), `session_kind_not_allowed` (403), `device_session_required` (403), `interactive_session_required` (403), `superadmin_required` (403), `node_not_found` y `device_not_found` (404), `version_not_found` (404), `too_many_downloads` (429), `blob_missing` (500). Motivos de `invalid_profile`: `full_server_server_only`, `dump_requires_full_server`, `scope_empty`, `scope_too_many_roots`, `scope_node_not_found`, `scope_nested`, `encryption_not_available`, `on_connect_requires_fs_uuid`, `full_server_not_allowed_for_ai`. Códigos del comando de reconstrucción: `restore_target_not_empty`, `export_from_newer_version`, `restore_postgres_too_old`, `dump_checksum_mismatch`. Códigos de fin e incidencias: §2.4 y §9 (`disk_full`, `disk_disconnected`, `marker_mismatch`, `dump_failed`, `dump_timeout`, `dump_tool_too_old`, `unsupported_format`, `disk_locked`, `inventory_failed`, `server_restarted`, `inactivity`, `max_duration`, `server_restored`, `blob_missing`, `hash_mismatch`, `unsafe_path`, `path_too_long`, `path_long_for_windows`, `file_too_large_for_fs`, `verify_mismatch`, `content_not_found`, `dump_not_committed`).

## 11. MCP y aprobaciones

Decisión del usuario: tools para **consultar** los discos registrados y el estado o el historial de los exports y para **lanzar** el export de un disco ya registrado y conectado, con las reglas de alcance de E8 ([ADR-0035](../adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md)); registrar discos o cambiar el alcance o el perfil va por `configure_replication` con aprobación humana ([ADR-0024](../adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md)). Detalle en [mcp.md §14](mcp.md#14-ampliaciones-de-e10) y [approvals.md §15](approvals.md#15-ampliaciones-de-e10).
- **Qué Destinos ve una IA** (decisión del usuario U2, revisión del PR #22, resuelve [Q128](../research/04-handoff-especificador.md#preguntas-abiertas): **reglas de E8**). Un Destino no `Retired` es **visible** para una credencial de IA (Token `dc_ai_` o Sesión `OAuthClient` con concesión) si **todas** sus raíces están en el alcance de la credencial (ADR-0035) y son legibles por ella con su filtro, evaluadas como su usuario **sin bases privilegiadas** (ADR-0025), y además:
  - **Destino de un PC**: el Dispositivo es del dueño de la credencial (Q74);
  - **Destino del servidor de alcance parcial** (Espacios o selección): el dueño de la credencial es **superadmin**;
  - **Destino de servidor completo** (y por tanto con volcado): **nunca** visible ni lanzable por MCP, porque ningún alcance de IA cubre «servidor completo».
- **Lanzar**: `run_export` sobre un Destino visible, con el **perfil por defecto** y sin *override* (cambiarlo sería cambiar el alcance) **(decisión local)**. No hay aprobación: escribe en un disco que la IA no lee y no da acceso a nada nuevo.
- **`configure_replication`**: operación aprobable `replication.configure` (`ApprovalOnly`, `RequiresReauthentication = true`, ya en la lista cerrada de ADR-0037) con `register`, `update` y `unregister` sobre Destinos de PCs del dueño y, si el dueño es superadmin, Destinos del **servidor** de alcance parcial. Al pedirla, cada raíz (nueva y actual) tiene que estar en el alcance de la IA y serle legible; `FullServer` se rechaza al pedirla (`invalid_profile`: `full_server_not_allowed_for_ai`). Al aprobarla se ejecuta `RegisterServerTarget`/`RegisterDeviceTarget`/`UpdateTarget`/`UnregisterTarget` con el dueño en su Sesión `Pwa` (ADR-0036). Si la operación **añade el volcado**, la aprobación exige además una prueba `export_dump` para ese Destino (ADR-0037, ADR-0042); con la regla anterior es hoy inalcanzable (el volcado exige servidor completo), pero queda como defensa en profundidad. El resumen avisa: «El disco quedará sin cifrar» y «La IA que lo pide podrá lanzar este export».
- **Registrar un disco con volcado**: no es posible por MCP; en la PWA exige reautenticación (§7.4, ADR-0042): es la respuesta a «decide si registrar un disco con volcado es sensible».

## 12. Eventos y auditoría

### 12.1 Eventos (`DeviceCloud.Replication.Contracts`)

| Evento | Datos | Consumidores |
|---|---|---|
| `ExportTargetRegistered` / `ExportTargetRetired` | TargetId, Location, OwnerUserId, DeviceId? | Notifications (cierra episodios) |
| `ExportRunFinished` | TargetId, RunId, Location, OwnerUserId, DeviceId?, Kind, State, EndReason?, FilesWritten, ErrorCount, FinishedAt | Notifications (§12.4) |
| `ExportOverdue` | TargetId, Location, OwnerUserId, OverdueSince, Days | Notifications |
| `ExportDiskLow` | TargetId, Location, OwnerUserId, DiskLowSince, FreeBytes, TotalBytes, FreePercent | Notifications (`DiskLowSince` identifica el episodio en la deduplicación, `export.disk_low:<targetId>:<diskLowSince>:<userId>`; auditoría de coherencia, 2026-11-24, I10) |

Se publican tras el commit (Q36). **Disco casi lleno**: al terminar una Ejecución, o al detectar el disco, si el libre baja de `DiskLowFreePercent` (10 %) se abre un episodio (`DiskLowSince`) y se publica una vez; se cierra al superar el umbral más 5 puntos (histéresis, como Storage en E9). La reconciliación de Notifications usa `IReplicationQueries` (§3.3).

Consume: `DeviceRevoked` (→ `Disabled(device_revoked)`, cancela su Ejecución), `UserDeactivated`/`UserReactivated` (→ `owner_deactivated` y vuelta, solo en los Destinos de un PC; los del servidor no cambian), `SpaceDeleted` y `NodePurged` (quita las raíces; sin raíces → `Disabled(scope_empty)`).

### 12.2 Catálogo de auditoría (`ReplicationAuditActions`)

| Acción | Cuándo | Principal |
|---|---|---|
| `replication.target.registered` / `.updated` / `.retired` / `.disabled` / `.enabled` / `.adopted` | Gestión de Destinos (`Details`: ubicación, perfil, `dbDump`, `reauthenticated`; valores anterior y nuevo en `updated`) | Usuario (o aprobador con `approvalId`) |
| `<modulo>.restore.reset` (`backup`, `ingest`, `notifications`, `replication`, `storage`) | Cada paso de reinicio de §8.1 (6), uno por paso y también sin cambios, con los recuentos (y el `InstanceId` nuevo en el de Replication) | Sistema (comando) |
| `replication.target.marker_mismatch` | Detección de un marcador `IdentityMismatch` o `Duplicate` | Sistema / Dispositivo |
| `replication.export.started` | Inicio de una Ejecución (`trigger`, `requestedVia`, perfil, `dbDump`) | Usuario, Dispositivo o Sistema |
| `replication.export.finished` | Fin (estado, motivo, recuentos, bytes, verificación) | Igual |
| `replication.export.cancelled` | Cancelación | Quien la cancela |
| `replication.export.content_read` | Descargas del agente, **agregadas** por Ejecución y ventana (`count`, `bytes`) | Dispositivo |
| `replication.access.denied` | Petición fuera de su Destino, Ejecución o inventario; ruta de la PWA sin permiso (agregado) | Cualquiera |
| `replication.restore.completed` / `.failed` | Comando de reconstrucción (recuentos) | Sistema (operador del host) |

Una Ejecución de export del servidor no audita cada fichero: la entrada `started`/`finished` es la de toda la Ejecución (decisión del usuario: «auditoría de cada export»).

### 12.3 Panel de salud
`GET /api/admin/health/replication` (superadmin en Sesión `Pwa`): `{targets: [{targetId, name, location, ownerUserName?, deviceName?, state, connected, markerStatus?, lastRun?: {runId, state, endReason?, finishedAt, errorCount}, lastSuccessfulRunAt?, overdueSince?, diskLow, freeBytes?, hasFsUuid, dumpStaleSince?}], failing, overdue, diskLow, dumpTool: {pgDump, server, compatible}}`. `dumpStaleSince`: en un Destino con volcado, el fin de la primera Ejecución no confirmada desde el último volcado confirmado (el disco guarda un volcado más viejo que lo exportado después). Sin rutas ni nombres de ficheros. Lectura sin auditoría. Lo compone la PWA con el resto del panel ([backup.md §19](backup.md#19-ampliaciones-de-e10)).

### 12.4 Avisos
Tipos nuevos del catálogo de Notifications ([notifications.md §17](notifications.md#17-ampliaciones-de-e10)): `export.run_failed` (fallido, con errores o **interrumpido**, nunca cancelado: `Failed`, `CompletedWithErrors` o `Interrupted`, no `Cancelled`; decisión del usuario D10 de la auditoría de coherencia del 2026-11-24, como ya decía [notifications.md §17.1](notifications.md#171-tipos-nuevos)), `export.overdue`, `export.disk_low` y `export.run_completed` (el éxito, **solo en el centro de avisos**, decisión del usuario). Destinatarios: el dueño del Dispositivo para los Destinos del PC; los superadmins activos para los del servidor.

## 13. Ajustes

**Ajustes de negocio** (Settings, [settings.md §15](settings.md#15-ampliaciones-de-e10)), copiados al Destino al crearlo:

| Clave | Por defecto | Rango | Origen |
|---|---|---|---|
| `Replication:Export:DefaultDiskTrashDays` | 30 | 0–3650 | Decisión del usuario (30 días, configurable por disco) |
| `Replication:Export:DefaultVerifySamplePercent` / `DefaultVerifyMinFiles` | 1 / 100 | 0,1–100 / 1–100 000 | Decisión del usuario (1 % y 100); rangos: propuesta local |
| `Replication:Export:DefaultOverdueAfterDays` | 7 | 1–365 | Propuesta local |
| `Replication:Export:DiskLowFreePercent` | 10 | 1–50 | Propuesta local |

**Configuración** (sección `Replication`, propuestas locales salvo que se diga): `LocalDisk:MountRoot` (`/media`; vacío = sin discos en el servidor), `LocalDisk:AllowedFsTypes`, `LocalDisk:ScanInterval` (30 s), `MaxScopeRoots` (50), `MarkerPendingTimeout` (24 h), `OnConnectMinInterval` (1 h), `MaxConcurrentServerExports` (1), `MaxActiveDeviceExportRuns` (8), `MaxActiveExportRunsPerUser` (2), `MaxRunOpensPerTargetPerHour` (6), `MaxTargetsPerDevice` (5), `MaxReadBytesPerSecond` (64 MiB/s, para toda la instancia), `ThrottledReadBytesPerSecond` (8 MiB/s), `MinFreeBytesMargin` (1 GiB), `MaxRunDuration` (72 h), `DeviceRunInactivity` (30 min), `InventoryMaxDuration` (2 h), `DumpMaxDuration` (2 h), `IssueListMax` (1000), `DiskLockStaleAfter` (10 min), `WindowsReadablePathChars` (240), `ExportContentRequestsPerMinute` (600), `MaxConcurrentExportDownloadsPerDevice` (4), `PgDumpPath`/`PgRestorePath`.

## 14. Riesgos y casos límite

| Caso | Tratamiento | Dónde |
|---|---|---|
| Versiones que cambian durante el export | Instantánea al empezar; lo posterior va en el siguiente export | §9.3; 0362 |
| Volcado coherente con los Blobs exportados | Misma instantánea; volcado colocado solo al confirmar; purga de la papelera del disco que respeta `dump_blobs`; restauración que busca en árbol, CAS y papelera y descarta lo que falte | §7, §8; 0363, 0365, 0371 |
| Blob purgado y recogido por el GC antes de copiarlo | Sin retención (decisión del usuario); gracia del GC de 7 días > `MaxRunDuration`; si aun así falta, `blob_missing` | §9.3; 0364 |
| Disco desconectado a mitad y reanudación | `Interrupted`; manifiesto transaccional; incremental por hash; rehash de lo no registrado | §9.7; 0368, 0381 |
| Disco lleno | Estimación previa, orden de copia, parada limpia con margen, `Failed(disk_full)` y aviso; `export.disk_low` | §9.7, §12.1; 0368, 0386 |
| Dos exports a la vez sobre el mismo disco | Índice único por Destino + bloqueo con latido en el disco + un Destino por disco | §2.1, §5.5; 0354, 0366 |
| Marcador falsificado o copiado a otro disco | Identidad del sistema de ficheros y `registrationId`; `IdentityMismatch` no exporta y se audita; adopción explícita del dueño. Riesgo residual: una copia completa del disco (con su UUID) se acepta; quien la tiene ya tiene los datos | §5.2; 0360, 0379, 0392 |
| **Disco del servidor sin `fsUuid`** (U3, mientras S4 no lo resuelva) | **Riesgo residual**: con la identidad de reserva (tipo y tamaño), un marcador copiado a otro disco del mismo tipo y tamaño pasa por `Valid`. Mitigación: el disparo «al conectar» de esos Destinos queda desactivado; manual y programado siguen. 0008 probará montar `/dev/disk/by-uuid` en solo lectura | §9.1, §9.5; 0360 |
| Disco ya registrado en otra ubicación | `RegisteredElsewhere`: ni se exporta ni se registra (`disk_registered_elsewhere`); nunca se reutiliza un manifiesto de otro `targetId`; una carpeta ajena se renombra a `DeviceCloud-Export.previo-<fecha>/` sin purga automática | §5.2, §9.2; 0361 |
| Ejecución con *override* más estrecho | Solo manda a la papelera lo que cae dentro de las raíces del *override* | §9.3, paso 6; 0364 |
| Servidor reconstruido que pisa el volcado bueno del disco de origen | Todos los Destinos quedan `Disabled(server_restored)` hasta que el superadmin los reactiva | §8.1; 0398 |
| Restauración cortada a mitad | Progreso guardado (volcado y último paso); se reanuda sin volver a exigir el destino vacío | §8.1; 0370 |
| Path traversal o enlaces en `/media` | Solo puntos de montaje bajo `MountRoot`; recorrido por manejadores sin seguir enlaces; marcador fichero regular y acotado | §9.1, §5.5; 0360, 0392 |
| Usuario que pierde `read` entre dos exports | Inventario filtrado en cada Ejecución; contenido reautorizado en cada descarga; lo que ya estaba en el disco va a la papelera del disco (`out_of_scope`) | §9.4; 0376, 0377, 0383 |
| Dispositivo revocado | Destinos `Disabled(device_revoked)`; Ejecución cancelada; la Sesión recibe `401` | §12.1; 0383 |
| Nombres y rutas: `MAX_PATH`, reservados, mayúsculas, NFC/NFD | Perfil de nombres por disco, codificación reversible registrada, sufijos estables, NFC, CAS para lo que no cabe | §5.4; 0353, 0393 |
| Un export enorme degrada los backups | Un único cubo de fichas para toda la instancia (servidor y PCs) con bajada si hay backups subiendo, un export de servidor a la vez, cupos por usuario y por Destino, `pg_dump` en baja prioridad (sin efecto sobre el proceso del servidor de PostgreSQL, documentado), inventarios borrados al terminar | §9.8; 0367, 0376, 0377 |
| Auditoría de cada export | `started`/`finished` por Ejecución, descargas agregadas, gestión y marcadores | §12.2; 0396 |
| Versión de `pg_dump` frente al servidor | Misma versión mayor en la imagen; comprobación antes de cada volcado y al restaurar | §7.3, §8.1; 0363, 0370 |
| Formato y versión del manifiesto | `manifestFormat`/`layoutFormat`; uno mayor no se toca; migración con copia de seguridad | §5.3; 0352 |
| Disco desmontado con su carpeta vacía en `/media` | Se exige punto de montaje: nunca se escribe en el disco del host | §9.1; 0360 |
| Disco que se abre y se modifica a mano entre exports | Un fichero del árbol con otro hash se reescribe desde el servidor (la copia del usuario va a la papelera del disco); `quick_check` del manifiesto | §9.7; 0364 |
| Secretos en el disco | Catálogo de exclusiones con test; sin ACL en PCs; marcador sin secretos; kit sin secretos | §5, §7; 0359, 0392 |

## 15. Seguridad

| Amenaza | Mitigación |
|---|---|
| Robo del disco | Export en claro (decisión del usuario): aviso al registrar y recomendación de cifrar el volumen; sin secretos ni hashes de contraseña en el disco (ADR-0042, U1) |
| Disco ajeno con un marcador copiado conectado al servidor | `fsUuid` cuando lo hay; sin él, **riesgo residual** aceptado (U3) y sin disparo «al conectar»: hace falta además una orden manual o una pauta, y acceso físico al servidor |
| Credencial de Dispositivo robada | Solo lee el alcance de sus Destinos, por Ejecución e inventario, con los permisos actuales del usuario (ADR-0041); sin API REST; auditado |
| Sesión `Pwa` robada del superadmin que ordena un volcado | Reautenticación `export_dump` (§7.4) y aviso de seguridad en la auditoría; además hace falta acceso físico al disco |
| IA que exfiltra por un export | MCP solo lanza, con el perfil por defecto, los Destinos visibles para la credencial (reglas de E8, U2/Q128, §11): los de un PC del dueño y los Destinos del servidor de alcance parcial cuyo dueño es superadmin, con todas las raíces en su alcance y legibles sin bases privilegiadas; un Destino de servidor completo nunca es visible ni lanzable. Configurar va por aprobación con contraseña (§11); la IA nunca lee el disco |
| Disco hostil (nombres, enlaces, manifiesto manipulado) | Recorrido sin seguir enlaces; manifiesto con `quick_check` y valores validados; un `diskPath` del manifiesto se valida como ruta relativa segura antes de usarla; nunca se borra fuera de `DeviceCloud-Export/` |
| Escritura en el disco del host | Solo puntos de montaje bajo `MountRoot`; `MountRoot` ≠ `/` |
| Reconstrucción sobre un servidor en uso | Exige base de datos y almacén vacíos; comando del operador del host, auditado |

## 16. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Issues |
|---|---|---|
| Dominio | Reglas del perfil (tabla de §2.2), estados del Destino y de la Ejecución, disparos y atraso con reloj falso (cron con zona y cambio de hora), validación del marcador (tabla de §5.2) | 0349, 0366, 0386 |
| Biblioteca de formato | Codificación de nombres (tabla de verdad de §5.4, propiedades: reversible, sin colisiones, ≤ 255), planificador puro (inventario contra manifiesto), escritura interrumpida en cada paso, papelera y purga con `dump_blobs`, bloqueo, migración y versión mayor del manifiesto | 0352–0354 |
| Contrato por puerto | `ReplicationTargetContract` (en memoria, `LocalDisk` del servidor sobre `tmpfs`/directorio, y el acceso a disco del agente en Windows y Linux) e `IExportFileSystem` | 0351, 0355, 0380 |
| Aplicación | Casos de uso con *fakes*: permisos (superadmin Pwa, dueño, admin, otro usuario, Token, Sesión `Device`), reautenticación, *override*, `export_run_active` | 0361, 0366, 0375 |
| Integración | PostgreSQL de Testcontainers: inventario en instantánea con escrituras concurrentes, `pg_dump --snapshot` con exclusiones, catálogo de tablas con secretos sobre los modelos de EF Core de todos los módulos, protocolo del agente con Sesiones `Device` reales, límites, auditoría | 0359, 0362, 0363, 0376, 0377 |
| Detección (S4) | Montaje en caliente con `tmpfs` y `rslave` (mecanismo de 0007), punto de montaje vacío, enlaces | 0360 |
| Recuperación (E2E) | Servidor con datos y un Dispositivo vinculado → export completo con volcado → servidor nuevo vacío → `restore-from-export` (también cortado y reanudado) → mismos usuarios, árbol, Versiones, ACL y Jobs; contraseñas por `identity recover` e Invitaciones; credenciales reiniciadas; Destinos `Disabled(server_restored)`; volcado sin secretos | 0370, 0372, 0373, 0398 |
| Agente | Motor de export contra el servidor en contenedor con un disco simulado; Windows (rutas largas, reservados, *junctions*) | 0381, 0393, 0394 |
| PWA | Playwright: alta con aviso en claro y contraseña, lanzar, informe, panel de salud | 0395 |
| Seguridad | Marcador copiado, `IdentityMismatch`, enlaces en `/media`, nombres hostiles, Sesión `Device` fuera de su Destino, pérdida de `read` a mitad, secretos en el disco | 0392 |
| Arquitectura | Referencias de Replication, biblioteca compartida sin código de servidor ni del agente, `Microsoft.Data.Sqlite` solo donde toca | 0350, 0352 |

## 17. Preguntas abiertas y dependencias

| Pregunta | Efecto en E10 |
|---|---|
| [Q127](../research/04-handoff-especificador.md#preguntas-abiertas) | **Resuelta** (U1, revisión del PR #22): los hashes de contraseña (`UserCredential`, todos los `Kind`) se **excluyen**; tras reconstruir, `identity recover` y Invitaciones `PasswordReset` (0359, 0372, 0373) |
| [Q128](../research/04-handoff-especificador.md#preguntas-abiertas) | **Resuelta** (U2, revisión del PR #22): reglas de E8; Destinos del servidor de alcance parcial visibles para credenciales de un superadmin; servidor completo nunca por MCP (§11; 0384, 0385) |
| S4 sin `fsUuid` | **Decisión del usuario U3** (revisión del PR #22): identidad de reserva como riesgo residual y sin disparo «al conectar» en los Destinos del servidor sin `fsUuid` (§9.1; 0360) |
| [Q28](../research/04-handoff-especificador.md#preguntas-abiertas), [Q29](../research/04-handoff-especificador.md#preguntas-abiertas), [Q45](../research/04-handoff-especificador.md#preguntas-abiertas) | Resueltas antes de E10; E10 las aplica en ADR-0042, ADR-0040 y §1 (sin `IBlobHoldProvider`) |

**Spike S4** (0007, 0008, pendientes): la detección en el servidor (0360) usa el mecanismo de 0007 en sus tests; el procedimiento real, la identidad del disco dentro del contenedor y el bloque `rslave` del compose (0012) dependen de 0008, y la validación en el portátil real es 0397. Por las dependencias declaradas, de las fases C en adelante todo depende de forma transitiva de 0007 (a través de 0360, que se ejecuta en la nube), pero **solo 0397 espera a 0008**, el spike local: el export del PC y la reconstrucción se pueden implementar y probar antes de que el usuario ejecute S4 en el portátil.

## 18. Réplica a S3 (E11)

La ampliación de E11 (Destino `S3`, cifrado y clave maestra, vínculos de réplica, papelera remota, retención en el GC, restauración y relevo) está en [replication-s3.md](replication-s3.md). Sus secciones conservan el orden de la antigua §18: §18.N pasa a ser §N de ese fichero.
