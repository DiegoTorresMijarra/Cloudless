# Módulo Replication

Épicas: **E10 Export a disco externo** y **E11 Réplica** (§18) · ADRs: [0002](../adr/0002-monolito-modular-hexagonal.md), [0004](../adr/0004-versionado-en-dominio-cas.md), [0005](../adr/0005-motor-s3-puerto-blobstore.md), [0006](../adr/0006-persistencia-metadatos-postgresql.md), [0007](../adr/0007-modelo-autorizacion-arbol-acl.md), [0014](../adr/0014-cifrado.md), [0015](../adr/0015-replica-nube-externa.md), [0016](../adr/0016-import-export-nubes.md), [0017](../adr/0017-estrategia-testing.md), [0019](../adr/0019-export-disco-externo.md) (ahora `Aceptado`), [0022](../adr/0022-once-modulos-con-notifications-y-settings.md), [0024](../adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md), [0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md), [0031](../adr/0031-agente-pc-como-proceso-del-usuario.md), [0032](../adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md), [0035](../adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md), [0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md), [0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md), [0038](../adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md), [0040](../adr/0040-puerto-minimo-de-destinos-de-export-y-replica.md), [0041](../adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md), [0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md), [0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md), [0044](../adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md), [0045](../adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md) · Issues: [10-export-disco](../../issues/README.md#e10-export-a-disco-externo-10-export-disco) y [11-replica](../../issues/README.md#e11-réplica-11-replica)

> Este documento es el contrato del módulo Replication para la épica E10. Las decisiones del usuario de la entrevista de E10 (2026-11-23, registro en [epica-10.md](../prompts/epica-10.md)) se aplican tal cual. Lo que no sale de ellas ni de los ADRs está marcado como **(decisión local)**; las cifras propias, como **propuesta local**. Lo que depende del spike **S4** (detección del disco en el contenedor, [0007](../../issues/00-spikes/0007-validar-propagacion-rslave-con-hot-plug-simulado-en-la-nube.md) y [0008](../../issues/00-spikes/0008-verificar-deteccion-de-disco-usb-en-docker-en-el-portatil-real.md), pendientes) está marcado **«a revisar con S4»**. Las preguntas abiertas de E10, [Q127 y Q128](../research/04-handoff-especificador.md#preguntas-abiertas), las resolvió el usuario en la revisión del PR #22 (U1 y U2), junto con la identidad del disco del servidor mientras S4 no dé el UUID (U3).

> **E11** (2026-11-23): la réplica cifrada a S3, la UI genérica de Destinos y la restauración desde la réplica se añaden en **§18**, sin cambiar lo de E10 salvo donde §18 lo dice de forma explícita (tipos y columnas nuevas, motivos nuevos, la reconstrucción con dos orígenes).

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
| Réplica a nubes (S3, Drive, OneDrive), modo cifrado (`IContentCipher`) y UI genérica de Destinos | **E11** (ADR-0015): el S3, el cifrado y la UI genérica están en §18; Drive, OneDrive y Rclone siguen fuera |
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

`ReplicaState` de ADR-0015 **no** tiene tabla en E10: en `LocalDisk` es el manifiesto del disco (ADR-0040). E11 creó la suya para el S3 (§18.2).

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
[ADR-0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md): misma instantánea que el inventario (`pg_export_snapshot` en la transacción de Storage y `pg_dump --snapshot`), formato *custom*, `--exclude-table-data` con el catálogo de exclusiones (`IDumpExclusionContribution` de cada módulo; test que falla con columnas con secretos sin clasificar; todos los módulos aportan sus **columnas permitidas** con justificación, [ADR-0048](../adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md): en E10, Replication declara `DeviceExportVolume.VolumeKey` (C2) y E11 añade las de §18.8), proceso en baja prioridad (`nice 19`, `ionice -c3`), salida a `.devicecloud/tmp/dump-<runId>.part` con su SHA-256; se coloca en `db-dump/` solo al confirmar la Ejecución (§9.3, paso 8), sustituyendo de forma atómica al anterior, junto con `dump-info.json`:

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

## 18. Ampliaciones de E11: réplica a S3

> **Ampliado por E11** (2026-11-23; issues [0399](../../issues/11-replica/0399-modelar-el-dominio-de-la-replica-s3.md)–[0447](../../issues/11-replica/0447-cubrir-la-auditoria-de-e11.md)). Decisiones del usuario de la entrevista de E11 (registro en [epica-11.md](../prompts/epica-11.md)) aplicadas tal cual; ADRs nuevos [0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md) (cifrado y clave maestra; sustituye parcialmente a [ADR-0014](../adr/0014-cifrado.md)), [0044](../adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md) (réplica S3, estado en el servidor, papelera remota, retención en el GC, destinos salientes; con ADR-0043, sustituye parcialmente a [ADR-0015](../adr/0015-replica-nube-externa.md)) y [0045](../adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md) (restauración y relevo). Lo que no sale de ellos está marcado **(decisión local)**; las cifras propias, **propuesta local**. Las preguntas Q129–Q132 las resolvió el usuario en la revisión del PR #23 (U1–U6, registro en [epica-11.md](../prompts/epica-11.md#revisión-del-pr-23-2026-11-23)); [Q133](../research/04-handoff-especificador.md#preguntas-abiertas) (proteger el anillo de Data Protection en reposo) la resolvió el usuario después, el mismo día, con [ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md): el anillo va cifrado con un certificado de la instalación (§18.8, §18.24; issues 0449 y 0450). Lo que depende del **spike S1** (motor S3 local, 0001 y 0002, pendientes) está marcado **«a revisar con S1»**.

### 18.1 Responsabilidad y límites

E11 añade a Replication el tipo de Destino **`S3`** (réplica a un servicio compatible con S3), con:
- **Destinos de réplica**: alta con clave maestra y kit de recuperación, conexión (endpoint, región, estilo de direcciones, contenedor del proveedor, prefijo y credenciales), test de conexión, papelera remota, Object Lock, ventana horaria y ancho de banda, habilitar, reconectar, conectar una réplica existente (tomando el relevo o **solo lectura**, para explorar, restaurar y hacer simulacros, U5) y baja (conservando o borrando lo remoto).
- **Vínculos de réplica** por Espacio o carpeta (o servidor completo con volcado), cada uno con su modo y su pauta.
- **Ejecuciones de réplica**: inventario en una instantánea (el de E10), subida incremental al CAS cifrado, manifiesto cifrado, papelera remota, volcado cifrado, verificación y confirmación.
- El **estado de réplica** en el servidor, la **reconciliación** con el proveedor y el **relevo** entre servidores.
- La **retención en el GC** (`IBlobHoldProvider`) acotada.
- La **restauración** de Nodos sueltos desde la PWA y la **reconstrucción completa** desde la réplica.
- El **cifrado** (`IContentCipher`) y la **custodia** de la clave.
- La **UI genérica** de Destinos por tipo de adaptador.

**No** hace: Drive, OneDrive ni Rclone (fuera de E11, decisión del usuario); pruebas contra proveedores reales (decisión del usuario: los perfiles quedan documentados sin probar, §18.22); cifrado del export a disco (`LocalDisk` sigue en claro, §1); rotación de la clave maestra en sitio (§18.8). `LocalDisk` no cambia.

**Quién** (decisión del usuario): solo el **superadmin en su Sesión `Pwa`** (ADR-0025) crea y gestiona Destinos S3 (sus credenciales son de la instancia) y sus vínculos. Los admins no tienen permiso especial: la acción `admin` sobre un Nodo **no** configura su réplica (discrepancia con el glosario registrada y resuelta en [Q131](../research/04-handoff-especificador.md#preguntas-abiertas)). **Restaurar** Nodos desde la réplica lo puede hacer cualquier usuario con `restore` y `read` sobre el Nodo (U3, resuelve Q132; §18.16). MCP: §18.19.

**Solo `LocalDisk` en las superficies de E10** **(decisión local, revisión del PR #23)**: las rutas `/api/exports/targets…`, las tools del export (`list_export_targets`, `run_export`, `list_export_candidates`) y la parte de E10 de `configure_replication` (`register`, `update`, `unregister`) solo aceptan Destinos `LocalDisk`; con un Destino de otro tipo responden `404 target_not_found` y los listados lo filtran. Los Destinos S3 solo se gestionan por `/api/replication/targets…` y sus tools propias (§18.19). Las rutas de Ejecuciones (`/api/exports/runs/{runId}`, `list_export_runs`, `get_export_run`) admiten ambas con la autorización de su tipo.

#### Términos

Se usan los del glosario y los de §1. Añadidos al [glosario](../research/01-glosario.md) en E11:

| Término | Definición |
|---|---|
| **Destino de réplica** | (Ya estaba.) En E11, un Destino de tipo `S3`: un prefijo dentro de un contenedor del proveedor de un servicio compatible con S3. En el código, `ReplicationTarget` con `Kind = S3` |
| **Contenedor del proveedor** | El recurso de un servicio S3 que agrupa los objetos (lo crea el usuario en su proveedor). Es un término técnico del proveedor, **no** un Espacio. En el código, `ContainerName` **(decisión local: evitar el término inglés de S3, que el glosario reserva para explicar el Espacio)** |
| **Vínculo de réplica** | Qué se replica a un Destino S3 y cuándo: una raíz (Espacio, carpeta o servidor completo), un modo (solo la Versión actual o también las anteriores) y una pauta. En el código, `ReplicationBinding` |
| **Ejecución de réplica** | Una pasada de un vínculo a su Destino: inventario, subida, papelera remota, metadatos, verificación y confirmación. En el código, `ExportRun` con `Kind = Replicate` |
| **Estado de réplica** | Lo que el servidor sabe que hay en el proveedor (objetos, Nodos, Versiones, confirmaciones). En el código, las tablas `Replica*` (§18.2) |
| **Papelera remota** | Marca en el manifiesto y en el estado de réplica de lo borrado, purgado, sustituido o fuera de alcance; sus objetos se borran al vencer (30 días por defecto, por Destino) |
| **Retención de Blobs** | Anotación de Replication que impide al GC borrar un Blob que el servidor purgó antes de que llegara a un Destino S3, durante 14 días como mucho |
| **Clave maestra del Destino** | Clave aleatoria de 256 bits de la que se derivan las claves de cifrado y de nombres de un Destino S3 (ADR-0043) |
| **Kit de recuperación de la réplica** | Texto y QR con la clave maestra y los datos del Destino que se entrega una sola vez al superadmin. **No** confundir con el `recovery-kit.txt` del export a disco, que no lleva secretos |
| **Conexión en solo lectura** | Destino S3 conectado a una réplica existente sin relevo, sin Ejecuciones y sin escribir en el proveedor (U5). En el código, `AccessMode = ReadOnly` |
| **Relevo** | Paso de una réplica a otro servidor: identificador de registro nuevo en el marcador; las confirmaciones del anterior dejan de aceptarse (§18.7) |

### 18.2 Modelo de datos

Esquema `replication` (ADR-0006). Cambios en las tablas de E10 y tablas nuevas:

```
ReplicationTarget(… E10 …)
     -- Kind{LocalDisk|S3}; State añade PendingKit (alta sin kit confirmado), Reconciling (conectar o reconectar) y Retiring (borrado remoto en curso)
     -- DisabledReason añade remote_taken_over (otro servidor conectó la réplica, §18.15) y secrets_unreadable
     --   (la clave o las credenciales no se pueden leer con el anillo de Data Protection, §18.14)
     -- AccessMode{ReadWrite|ReadOnly} (S3): ReadOnly = conexión en solo lectura, sin relevo, sin vínculos activos,
     --   sin Ejecuciones de réplica y sin escribir nada en el proveedor (U5, §18.15)
     -- Location = Server en los S3; las columnas de disco (DiskIdentity, Connected, ServerMountPath…) quedan nulas
     -- VersionsMode, IncludeDbDump, ScopeKind y Trigger del Destino no se usan en S3: van por vínculo
     -- Encrypt = true siempre en S3 (cifrado obligatorio, decisión del usuario); el dominio rechaza false; LocalDisk sigue en false
     -- como mucho MaxS3Targets (10) S3 no Retired por instancia (propuesta local)

S3TargetSettings(TargetId PK, Profile{Generic|Aws|BackblazeB2|Wasabi|CloudflareR2|SeaweedFs|RustFs},
                 Endpoint, Region, AddressingStyle{Path|VirtualHost}, ContainerName, Prefix,
                 RemoteRegistrationId uuid, KeyId int, KeyCheck bytea(16), KitIssuedAt?, KitConfirmedAt?,
                 ObjectLockMode{Off|Governance|Compliance}, LastProbe jsonb?, RemoteTrashDays int,
                 ConditionalWrites bool (del test de conexión), ChecksumMode{WhenRequired|WhenSupported},
                 UploadBytesPerSecond bigint?, WindowStartLocal time?, WindowEndLocal time?, TimeZoneId,
                 VerifySampleObjects int, VerifyDeepSampleObjects int, VerifyRotationDays int, VerifyCursor text?,
                 ReconcileEveryDays int, LastReconciledAt?, ReconcileRequired bool, ManualRunRequired bool,
                 CredentialsRejectedSince?, ProviderBehindSince?, HoldCapReachedSince?, NextSeq bigint, LastSnapshotSeq bigint?)
     -- único (Endpoint normalizado, ContainerName, Prefix) entre los no Retired: dos Destinos no comparten prefijo
     -- KeyId y KeyCheck no son secretos (columnas permitidas del catálogo de ADR-0042, §18.8)

ReplicationTargetSecret(TargetId PK, MasterKeyProtected bytea, AccessKeyIdProtected bytea,
                        SecretAccessKeyProtected bytea, SessionTokenProtected bytea?, ProtectedAt)
     -- protegido con Data Protection; EXCLUIDA del volcado (ADR-0042, ADR-0043)

ReplicationBinding(… E10 …)
     -- en S3, por fila: Mode{Current|WithVersions} propio, IncludeDbDump (solo con RootNodeId null = servidor completo),
     -- ScheduleKind{Interval|Cron}, IntervalHours?, CronExpression?, TimeZoneId?, State{Active|Paused|Detached},
     -- ScheduleDueSince?, RunRequestedAt?, RunRequestedByUserId?, RunRequestedVia?, LastRunId?, LastSuccessfulRunAt?,
     -- OverdueSince?, ConsecutiveFailures int, RetryNotBefore? (espera tras un fallo, §18.13),
     -- ManualRunRequired bool, DetachedLabel? (raíz de un vínculo importado, §18.15), Version int
     -- la invariante de E10 «todas las filas con el Mode del Destino» sigue solo para LocalDisk (ADR-0040 lo preveía)

ExportRun(… E10 …)
     -- Kind añade Replicate, Reconcile y RemoteDelete; BindingId? (Replicate); Stats añade requests{put,get,head,list,delete,
     -- multipart}, bytesUploaded, objectsUploaded, revived, holdsUploaded, metadataSegments, retries, throttledSeconds

ReplicaObject(TargetId, Sha256, ObjectName, PlainSize, StoredSize, UploadedAt, ProviderVersionId?, RetainUntil?,
              State{Live|Trashed|Purging|Missing}, TrashedAt?, PurgeAfter?, VerifiedAt?, Corrupt bool)   -- PK (TargetId, Sha256)
ReplicaStrayObject(TargetId, ObjectName, FirstSeenAt, StoredSize)          -- objetos remotos desconocidos (§18.15)
ReplicaStaleVersion(TargetId, ObjectName, ProviderVersionId, RetainUntil?) -- versiones antiguas por borrar con Object Lock
ReplicaSpace(TargetId, SpaceId, Name)
ReplicaNode(TargetId, NodeId, BindingId, SpaceId, ParentNodeId?, Kind, Name, TrashedAt?, PurgeAfter?, TrashReason?)
ReplicaVersion(TargetId, VersionId, NodeId, Sha256, Size, SourceMTime, UploadedAt, IsCurrent, TrashedAt?, PurgeAfter?, TrashReason?)
ReplicaAcl(TargetId, NodeId, PrincipalType, PrincipalId, PrincipalName, Allow, Deny, InheritanceCut)    -- informativa
ReplicaCommit(TargetId, Seq, RunId?, BindingId?, RegistrationId uuid, Kind{Run|Snapshot|Reconcile|Attach}, ObjectName,
              CommittedAt, DumpObjectName?, SnapshotSeq?)                 -- PK (TargetId, Seq)
ReplicaDumpBlob(TargetId, Sha256)                                         -- Blobs del último volcado confirmado
ReplicaLease(TargetId PK, RunId, Holder, AcquiredAt, HeartbeatAt, ExpiresAt)
ReplicaMultipartUpload(TargetId, ObjectName, UploadId, Salt bytea(32), ChunksPerPart int, PlainSize, PartsDone jsonb,
                       RunId, StartedAt)                                  -- la sal no es secreta (va en la cabecera)
ReplicaBlobHold(TargetId, VersionId, BindingId, Sha256, NodeId, SpaceId, AncestorIds uuid[], Name, WasCurrent, Size,
                Reason, HeldSince, ExpiresAt)                             -- PK (TargetId, VersionId)
ReplicaRestoreJob(Id, TargetId, RequestedByUserId, RequestedAsSuperadmin bool, Items jsonb, DestinationFolderId, State{Queued|Running|Completed|
                  CompletedWithErrors|Failed|Cancelled}, EndReason?, Stats jsonb, CreatedAt, StartedAt?, LastActivityAt?, FinishedAt?)
ReplicaRestoreIssue(JobId, Seq, Code, NodeId?, VersionId?, At)            -- como mucho IssueListMax
RestoreProgress(… E10 …)  -- añade SourceKind{Disk|Replica|KeyRingReset} y SourceDescriptor jsonb (sin secretos); `KeyRingReset` lo añade 0449 (certificado perdido, ADR-0046)
```

- Las tablas `Replica*` **viajan en el volcado** (no tienen secretos): un servidor reconstruido sabe qué había en el proveedor en el momento del volcado y lo corrige reconciliando (§18.15).
- Los nombres de `ReplicaNode` y `ReplicaSpace` están en claro **en la base de datos del servidor**, que ya los tiene; en el proveedor solo van cifrados.

### 18.3 Estados

```
Destino S3:
  PendingKit ──kit confirmado──▶ Active ──baja (conservar)──▶ Retired
      │                          │  ▲   └──baja (borrar lo remoto)──▶ Retiring ──vacío──▶ Retired
      └──caduca (PendingKitTimeout)──▶ Retired
                                 ▼  │
       Disabled(by_owner | server_restored | remote_taken_over | secrets_unreadable) ──reconectar (los tres últimos) o habilitar (by_owner)──▶ Reconciling ──▶ Active
  Conectar una réplica existente: Reconciling ──▶ Active (ReadWrite, vínculos Detached, tras el relevo) | Active (ReadOnly, sin relevo)
Vínculo:  Active ◀──▶ Paused (lo pausa el superadmin) ; Detached (importado, sin raíz aquí) ──quitar──▶ (borrado; lo suyo a la papelera remota)
```

- `PendingKit` caduca a las 24 h (**propuesta local**) sin subir nada; su secreto se borra.
- `Disabled(server_restored)` lo ponen los pasos de reinicio tras **cualquier** reconstrucción (§18.16); sale solo por **reconectar** (credenciales y kit), nunca con «habilitar», porque los secretos ya no se pueden leer.
- `remote_taken_over`: el marcador remoto tiene otro identificador de registro (§18.15). Sale por reconectar, que vuelve a tomar el relevo tras una confirmación.
- `secrets_unreadable`: al abrir una sesión, `IReplicaSecretStore` devuelve `Unreadable` (anillo de Data Protection perdido o cambiado) o `Missing`. El Destino se deshabilita, se avisa con gravedad `Critical` y solo sale por reconectar **(decisión local, revisión del PR #23)**.
- Un Destino `ReadOnly` no tiene Ejecuciones de réplica ni retenciones; se puede pasar a `ReadWrite` reconectándolo con relevo.
- **Motivos de fin** nuevos de una Ejecución de réplica: `Failed` con `credentials_rejected`, `secrets_unreadable`, `container_not_found`, `remote_taken_over`, `provider_behind` (§18.7; añadido en la auditoría de coherencia del 2026-11-24, I13), `remote_format_unsupported`, `clock_skew`, `key_mismatch` (el `keycheck` remoto no descifra con la clave del Destino), `staging_full` (no cabe el temporal del volcado), `dump_failed`, `dump_timeout`, `dump_tool_too_old`, `inventory_failed` o `unexpected`; `Interrupted` con `provider_throttled`, `provider_unavailable`, `window_closed`, `lease_lost`, `server_restarted` o `max_duration`; `CompletedWithErrors` con `blob_missing`, `blob_hash_mismatch` o `verify_mismatch`.

### 18.4 Reglas de configuración

| Regla | Código si no se cumple |
|---|---|
| Endpoint absoluto `https`, sin credenciales en la URL ni fragmento, y que cumpla la política de destinos salientes (§18.17) | `invalid_endpoint` (con `reason`), `destination_not_allowed` |
| `ContainerName` con las reglas de nombres de S3 (3–63, minúsculas, dígitos, `-` y `.`); `Prefix` relativo, sin `..`, como mucho 256 caracteres, terminado en `/` (se añade) | `invalid_connection` (`container_name`, `prefix`) |
| `(Endpoint, ContainerName, Prefix)` no solapado con otro Destino no `Retired` (ni prefijo dentro de otro) | `409 replica_prefix_in_use` |
| Credenciales obligatorias; nunca se devuelven (solo «configuradas» y el identificador de clave de acceso enmascarado) | `invalid_connection` (`credentials`) |
| `RemoteTrashDays` 1–3650 (sin `0`: siempre hay papelera remota); con Object Lock en modo `Compliance`, `RemoteTrashDays + ObjectLockRenewSlack` ≤ `ComplianceMaxRetentionDays` (90, **propuesta local**, U1), es decir, **`RemoteTrashDays` ≤ 83** con los valores actuales (ADR-0049, D4). Se comprueba al activar `Compliance`, al pasar de `Governance` a `Compliance` y al cambiar `RemoteTrashDays` con `Compliance` activo | `invalid_replica_settings` (`compliance_retention_too_long`) |
| Object Lock: `Off` por defecto; `Governance` por defecto al activarlo; `Compliance` como opción avanzada (U1). Solo si el test de conexión lo ve activo en el contenedor y la función está disponible en esta versión (U2, §18.11). Activarlo, cambiar de modo o subir `RemoteTrashDays` con Object Lock activo exige reautenticación `replica_key` | `object_lock_not_supported`, `object_lock_unavailable`, `403 reauthentication_required` |
| `UploadBytesPerSecond` nulo o 64 KiB/s–10 GiB/s; ventana: las dos horas o ninguna, distintas, en la zona del Destino (puede cruzar la medianoche) | `invalid_replica_settings` |
| Vínculos: raíz `Active` de tipo Nodo raíz de Espacio, `Folder` o `DeviceRoot` (no `File`, decisión del usuario: «por Espacio o carpeta»), o servidor completo; como mucho `MaxBindingsPerTarget` (50); sin raíces anidadas en el mismo Destino | `invalid_binding` (`root_not_found`, `root_kind`, `too_many_bindings`, `nested`) |
| Servidor completo: único vínculo del Destino; `IncludeDbDump` solo con servidor completo; activar el volcado exige reautenticación `export_dump` (decisión del usuario) | `invalid_binding` (`full_server_exclusive`, `dump_requires_full_server`), `403 reauthentication_required` |
| Pauta: `Interval` de 1 a 168 horas o cron de cinco campos con zona IANA y como mucho una ocurrencia por hora; por defecto `Interval` de 24 h (decisión del usuario: diaria) | `invalid_schedule` |
| El Destino replica solo con el kit confirmado | `409 kit_not_confirmed` |

### 18.5 Puertos

```csharp
// DeviceCloud.Replication.Application (ADR-0043)
public interface IContentCipher
{
    int HeaderLength { get; }
    EncryptingStream CreateEncryptor(ReadOnlySpan<byte> masterKey, ObjectKind kind, string objectName, Stream plaintext,
                                     ReadOnlySpan<byte> salt = default, long startChunk = 0);   // sal aleatoria si no se da
    Stream CreateDecryptor(ReadOnlySpan<byte> masterKey, ObjectKind kind, string objectName, Stream ciphertext);
    string BlobObjectName(ReadOnlySpan<byte> masterKey, string sha256);                          // b/<hh>/<hmac>
    byte[] ComputeKeyCheck(ReadOnlySpan<byte> masterKey, Guid targetId);
}

// Custodia (§18.8). Adaptador: Data Protection, propósito "DeviceCloud.Replication.TargetSecret.v1".
public interface IReplicaSecretStore
{
    Task SaveAsync(Guid targetId, ReplicaSecrets secrets, CancellationToken ct);      // clave y credenciales
    Task<ReplicaSecretsResult> LoadAsync(Guid targetId, CancellationToken ct);        // Ok(secrets) | Missing | Unreadable
    Task DeleteAsync(Guid targetId, CancellationToken ct);
}

// Ampliación aditiva del puerto de ADR-0040 (ADR-0044, punto 4); la implementa el adaptador S3 (capacidad Readback).
public interface IReplicaReader : IAsyncDisposable
{
    Task<RemoteMarkerRead> ReadMarkerAsync(CancellationToken ct);
    IAsyncEnumerable<RemoteObjectInfo> ListObjectsAsync(RemoteArea area, string? startAfter, CancellationToken ct); // b/, m/, s/, c/, d/
    Task<Stream> OpenObjectAsync(string objectName, CancellationToken ct);                         // cifrado; descifra el llamante
    Task<RemoteHead?> HeadObjectAsync(string objectName, CancellationToken ct);                    // tamaño, checksum, versión
    // Lectura por versión (U2): con versionado, para recuperar la última versión que descifra (§18.16)
    IAsyncEnumerable<RemoteObjectVersion> ListObjectVersionsAsync(string objectName, CancellationToken ct);
    Task<Stream> OpenObjectVersionAsync(string objectName, string versionId, CancellationToken ct);
}
public interface IReplicaReaderFactory { Task<OpenReaderResult> OpenAsync(TargetLocation location, CancellationToken ct); }

// Comprobación de la conexión (§18.9, test de conexión).
public interface IReplicaConnectionProbe { Task<ConnectionProbeResult> ProbeAsync(S3ConnectionSpec spec, ReplicaSecrets secrets, CancellationToken ct); }

// Limitador de subida por Destino (§18.13); IExportThrottle de E10 sigue limitando la lectura de Blobs.
public interface IReplicaUploadThrottle { ValueTask WaitAsync(Guid targetId, long bytes, CancellationToken ct); }
```

- `TargetLocation` de un S3 lleva la especificación de conexión y los secretos ya leídos (nunca se registra en logs; `ToString` redactado).
- `IReplicationTarget.Capabilities` del S3: `ContentAddressedVersions`, `DbDump`, `Trash`, `Encryption` y `Readback`; **no** `ReadableTree`. El motor no llama a `PutTreeFileAsync` ni a `MoveTreeFileAsync` (`NotSupportedException`, cubierto por la suite).
- **Implementación de `IBlobHoldProvider`** (Storage, Q45; §18.12) en `Replication.Infrastructure`. Storage gana `FilterHeldAsync(IReadOnlyCollection<string>)` en el mismo contrato, aditivo, con implementación por defecto que llama a `IsHeldAsync` ([storage.md §17](storage.md#17-ampliaciones-de-e11)).

Fachadas de otros módulos que usa E11, además de las de §3.4:
- `IStorageIngestion` (`StoreBlobAsync`, `EnsureFolderPathAsync`, `CommitVersionAsync`, `ValidateName`) para restaurar Nodos (§18.16; el test de arquitectura de 0350 se amplía para permitirlo). **No** usa `IsBlobAvailableAsync` para restaurar: el contenido siempre sale de la réplica (U3).
- `IAuthorizationService` (Sesión `Pwa` normal, con las bases del superadmin y su auditoría `storage.superadmin.access`, ADR-0023/0025) y `AuthorizeManyAsUserAsync` para filtrar el explorador (§18.16).
- `IStorageEventHandler<FileVersionPurged>` (retenciones, con los campos nuevos del evento: `SpaceId`, `AncestorIds`, `Name` y `WasCurrent`).
- La política de destinos salientes de la biblioteca común (§18.17).

### 18.6 Adaptadores previstos

| Proyecto | Implementa | Notas |
|---|---|---|
| `DeviceCloud.Adapters.Replication.S3` (existe vacío) | `IReplicationTarget`, `IReplicaSession`, `IReplicaReaderFactory`, `IReplicaConnectionProbe` | SDK de AWS para .NET (`AWSSDK.S3`, el de ADR-0005; reintentos del SDK desactivados, los gestiona el adaptador, §18.14). Conexiones por la biblioteca común de destinos salientes. En el código, el nombre que el SDK impone para el contenedor solo aparece en la llamada al SDK, asignado desde `ContainerName` **(decisión local)**. **Compatibilidad con S3 no AWS** (revisión del PR #23): `RequestChecksumCalculation` y `ResponseChecksumValidation` en `WHEN_REQUIRED` por defecto, configurable por perfil (`ChecksumMode`); `Content-MD5` o checksum explícito donde la API lo exige (`DeleteObjects`, retención de Object Lock); la integridad de cada objeto se comprueba con el SHA-256 propio del contenido cifrado (enviado como checksum cuando el perfil lo admite y, si no, comprobado con el tamaño y la verificación profunda), **nunca** con el ETag, que en multiparte o con cifrado del proveedor no es un MD5 |
| `DeviceCloud.Replication.Infrastructure` | `IContentCipher` (`AesGcmContentCipher`), `IReplicaSecretStore` (Data Protection), `IBlobHoldProvider`, `IReplicaUploadThrottle`, repositorios de las tablas de §18.2, generador del QR del kit | El QR con `QRCoder` (MIT, salida SVG), aprobado por el usuario ([Q129](../research/04-handoff-especificador.md#preguntas-abiertas)); la licencia y la versión se comprueban al fijarla en `Directory.Packages.props` |
| `src/Server/Shared/DeviceCloud.OutboundHttp` (nuevo) | Política de destinos salientes y conector protegido de ADR-0038 | Extraído de Notifications (0402); lo usan `Adapters.Notifications.Http` y `Adapters.Replication.S3`. Sin referencias a módulos **(decisión local)** |
| En memoria (tests) | `IReplicationTarget` e `IReplicaReader` de referencia con capacidad `Readback` | `tests/Contracts` |

### 18.7 Formato remoto (versión 1)

ADR-0044 con los nombres fijados aquí **(decisión local)**:

```
<contenedor del proveedor>/<prefijo>/
  replica.json                # marcador en claro, sin secretos
  keycheck                    # objeto cifrado (tipo keycheck) con el identificador del Destino: valida la clave
  b/<hh>/<hmac>               # CAS cifrado: un objeto por Blob; <hmac> = HMAC-SHA256(clave de nombres, sha256) en hex
  m/<seq:012>-<runId>         # segmento cifrado del manifiesto (diario)
  s/<seq:012>-<runId>         # instantánea cifrada del manifiesto completo
  c/<seq:012>-<runId>         # confirmación cifrada; la última es la de <seq> mayor
  d/<runId>                   # volcado cifrado (solo vínculos de servidor completo)
  t/<aleatorio>               # objetos del test de conexión (se borran en el acto)
```

**Marcador** (`replica.json`, JSON estricto, ≤ 64 KiB):

```json
{ "format": "devicecloud-replica", "formatVersion": 1, "instanceId": "…", "targetId": "…",
  "registrationId": "…", "keyId": 1, "keyCheck": "<hex de 16 bytes>",
  "previousRegistrations": [{"registrationId": "…", "untilSeq": 41}],
  "cipher": "aes-256-gcm-chunked-v1", "createdAt": "2026-11-23T10:00:00Z", "updatedAt": "…" }
```

Sin nombre del Destino, sin Espacios, sin nada del usuario. `formatVersion` mayor que la admitida → `remote_format_unsupported` y no se escribe nada. `replica.json` y `keycheck` se escriben **al confirmar el kit**, no en el alta: un Destino `PendingKit` que caduca o regenera la clave no deja nada en el proveedor (§18.8).

**Relevo atómico** (revisión del PR #23): cada confirmación lleva dentro, cifrado, el `registrationId` de quien la escribió. Al tomar el relevo, el marcador pasa el registro anterior a `previousRegistrations` con `untilSeq` = la última confirmación remota en ese momento, y el nuevo registro escribe desde `untilSeq + 1`. Los lectores (reconciliación, restauración, reconstrucción) **solo aceptan** las confirmaciones del registro vigente y las de registros anteriores con `seq ≤ untilSeq`; el resto (las que escribiera un servidor relevado después del relevo) se ignoran y la reconciliación las manda a la papelera remota. Si el test de conexión detecta que el proveedor admite **escrituras condicionales** (`If-None-Match: *`), cada `c/<seq>` se sube condicionada y un `412` (otro escritor ya tiene ese número) termina la Ejecución con `remote_taken_over` sin confirmar.

**Manifiesto**: cada segmento es un JSON por línea comprimido con gzip (`System.IO.Compression`) y cifrado (tipo `meta`), de como mucho `MetadataSegmentMaxRecords` (50 000) registros. Registros: `space`, `node` (con `bindingId`, `parentId`, `kind`, `name`), `version` (`sha256`, `size`, `sourceMTime`, `uploadedAt`, `isCurrent`), `acl` (informativa), `binding` (raíz, ruta en el momento, modo), `trash` (Nodo, Versión u objeto, motivo, `trashedAt`, `purgeAfter`), `revive` y `purge`. Cada registro es una alta, un cambio o una baja; aplicar los segmentos en orden desde la última instantánea da el estado.

**Confirmación** (tipo `commit`): `{seq, registrationId, runId, bindingId?, kind, consistentAt, segments: [...], snapshot?, dump?: {object, sha256, bytes, dumpInfo}, dumpBlobsSegment?, stats}`. Una Ejecución está confirmada en el proveedor cuando existe su `c/` de un registro aceptado.

**Proveedor por detrás**: si al abrir la sesión la última `c/` remota aceptada es **menor** que la última `ReplicaCommit` (objetos borrados o restaurados a mano, otro contenedor), la sesión no escribe, la Ejecución termina `Failed(provider_behind)`, el Destino pasa a `ReconcileRequired` con `ProviderBehindSince`, se publica `ReplicaProviderBehind` y se avisa **solo** con `replica.provider_behind` (un aviso por hecho: `replica.run_failed` excluye ese motivo; auditoría de coherencia, 2026-11-24, I13).

**Instantánea**: cada `SnapshotEveryCommits` (20, **propuesta local**) confirmaciones, o cuando el diario desde la última supera en tamaño a la instantánea, la Ejecución escribe el estado completo en `s/` y su confirmación la referencia. Los segmentos, las **confirmaciones** y la instantánea anteriores a la **penúltima** instantánea van a la papelera remota (siempre queda una instantánea de reserva); así `c/` no crece sin límite y los `LIST` de `c/` empiezan con `start-after` en la última confirmación conocida.

**Volcado**: el anterior va a la papelera remota cuando se confirma uno nuevo (quedan los volcados de los últimos `RemoteTrashDays` días); `ReplicaDumpBlob` protege solo los Blobs del último.

### 18.8 Cifrado y custodia de la clave

[ADR-0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md): AES-256-GCM por trozos de 1 MiB, clave por objeto con HKDF y sal aleatoria, nonce por contador con marca de último trozo, cabecera y nombre del objeto como datos autenticados, comprobación del SHA-256 al descifrar un Blob, nombres de Blob con HMAC. Detalles **(decisión local)**:
- **Disposición byte a byte** (versión 1, revisión del PR #23):

  | Desplazamiento | Bytes | Campo |
  |---|---|---|
  | 0 | 4 | `DCRE` (ASCII) |
  | 4 | 1 | Versión del formato = `0x01` |
  | 5 | 1 | Tipo: `0x01` blob, `0x02` meta, `0x03` commit, `0x04` dump, `0x05` keycheck |
  | 6 | 4 | `KeyId`, entero sin signo *big-endian* |
  | 10 | 1 | log2 del tamaño de trozo; **solo** se admite `20` (1 MiB) en la versión 1, comprobado **antes** de reservar memoria |
  | 11 | 32 | Sal |
  | 43 | … | Trozos: `cifrado(n bytes) ‖ etiqueta(16)`, con `n` = 1 MiB salvo el último (0 a 1 MiB) |

  Nonce de 12 bytes = número de trozo (8 bytes *big-endian*) ‖ `0x01` si es el último o `0x00` ‖ `00 00 00`. Datos autenticados de cada trozo = los 43 bytes de cabecera ‖ nombre del objeto en UTF-8. Como el último trozo se autentica con su marca y su número, el **número de trozos queda autenticado**: faltar, sobrar o reordenar trozos falla. Cualquier byte **después** del trozo marcado como último es un error (`trailing_data`), no se ignora. Tamaño cifrado = 43 + tamaño en claro + 16 × max(1, ⌈tamaño / 1 MiB⌉) (un objeto vacío tiene un trozo vacío con su etiqueta).
- **Claves derivadas** de la maestra con `HKDF-SHA256` y etiquetas `devicecloud/replica/v1/content/<tipo>` (con la sal del objeto), `…/names` y `…/keycheck` (sin sal).
- **Qué ve el proveedor** (corregido en la revisión del PR #23, U6, riesgo residual aceptado): no ve nombres, rutas, hashes ni contenido, pero el tamaño cifrado delata el tamaño exacto en claro, así que puede **confirmar con alta probabilidad** que la réplica contiene un fichero conocido de tamaño poco común; y como el nombre HMAC es determinista por contenido dentro del Destino, ve la **deduplicación**: que un mismo contenido no se vuelve a subir aunque aparezca en otra Ejecución o en otro vínculo. Sin relleno, por coste (decisión del usuario).
- **Kit** (`text/plain`, UTF-8):

  ```
  Device Cloud · Kit de recuperación de la réplica
  Destino: <nombre>   Proveedor: <host del endpoint>   Contenedor: <contenedor>   Prefijo: <prefijo>
  Instancia: <instanceId>   Destino: <targetId>   Creado: <fecha>
  Clave: DCRK1-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX-XX-CCCC
  Comprobación: <8 primeros hex de KeyCheck>
  Sin esta clave no se puede leer la réplica. Guárdala fuera del servidor (gestor de contraseñas, papel en un sitio seguro).
  Para reconstruir: devicecloud-server restore-from-replica … --kit-file <este fichero>
  ```

  La clave en Base32 de Crockford: 256 bits = 52 caracteres (los 4 bits sobrantes a cero), en 10 grupos de 5 caracteres y un undécimo de 2, seguidos del bloque `CCCC`: 4 caracteres de suma de control (CRC-32 truncado) que detectan una errata al teclearla. El QR codifica `dcrk1:<clave>:<targetId>:<comprobación>`, nunca credenciales.
- **«Grupo de confirmación»** (revisión del PR #23): el **décimo** grupo de 5 caracteres de la clave, el último completo (no el de la suma de control, que se puede deducir del resto, ni el undécimo, de 2). La PWA lo señala en el kit como «grupo 10».
- **Entrega con el alta** (revisión del PR #23, para no pedir la contraseña dos veces seguidas): la respuesta de `POST /api/replication/targets` (que ya lleva la prueba `replica_key`) **incluye el kit** (texto y QR en SVG) con `Cache-Control: no-store`; es la entrega única. `POST /api/replication/targets/{id}/kit` solo sirve si esa respuesta se perdió y el kit no se ha confirmado: con una prueba `replica_key` **regenera la clave** y entrega el kit nuevo (nunca vuelve a mostrar la anterior), y la PWA dice «Descarta cualquier copia del kit anterior: ya no sirve». `POST …/kit/confirm {group10}` compara en tiempo constante y pasa a `Active` (`400 kit_confirmation_mismatch`; 5 fallos → la clave se regenera, con el mismo mensaje). Sin confirmar no se escribe nada en el proveedor: `replica.json` y `keycheck` se suben al confirmar.
- **«Comprobar mi kit»** (revisión del PR #23): `POST /api/replication/targets/{id}/kit/check {kit}` (sin prueba; límite de 5 por hora y Destino) dice si un kit guardado corresponde a este Destino comparando su comprobación con `KeyCheck` en tiempo constante; no revela nada más. Sirve para revisar las copias guardadas sin que el servidor vuelva a mostrar la clave.
- **Custodia**: la clave y las credenciales, en `ReplicationTargetSecret` protegidas con Data Protection; en memoria, en un `byte[]` fijado que se borra con `CryptographicOperations.ZeroMemory` al terminar cada Ejecución, restauración o lectura. El anillo de Data Protection se configura con un `SetApplicationName` **fijo** (`DeviceCloud`), para que reinstalar o mover el contenedor no deje ilegibles los secretos ([identity.md §18.3](identity.md#183-nombre-de-aplicación-fijo-de-data-protection)).
- **Robo de la base de datos o del host** (corregido en la revisión del PR #23 y resuelto con [Q133](../research/04-handoff-especificador.md#preguntas-abiertas) y [ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md)):
  - El **volcado** no da la clave (el anillo no viaja).
  - El anillo de Data Protection vive en la misma PostgreSQL, pero **cifrado con un certificado de la instalación**, montado como secreto fuera del volumen de PostgreSQL ([identity.md §19](identity.md#19-cifrado-del-anillo-en-reposo-q133)). Quien robe la base de datos, su volumen o un volcado hecho por otra vía **no** puede descifrar la clave maestra ni las credenciales; lo prueba 0450.
  - **Riesgo residual**: el robo del host entero con el disco sin cifrar (o `root` en el host en marcha) da la base de datos y el certificado juntos. La mitigación es el cifrado del disco del host (LUKS, ADR-0014).
- **Certificado del anillo perdido** (ADR-0046, punto 8; issue 0449):
  - El Host no arranca.
  - `keyring reset --lost-certificate` vacía las tablas del catálogo de exclusiones (salvo contraseñas y bloqueos) y ejecuta los pasos de reinicio.
  - Los Destinos S3 quedan como tras una reconstrucción (`Disabled(server_restored)`, §18.16) y se **reconectan con credenciales y kit**. Sin el kit, esa réplica ya no se puede leer y hay que crear un Destino nuevo.
  - El certificado nunca va al volcado, al disco de export ni a la réplica (§7.2).
- **Nunca** en logs, auditoría, volcado, avisos, MCP ni respuestas salvo la entrega única (con `Cache-Control: no-store`). Los cuerpos de **todas** las peticiones y respuestas que llevan el kit o credenciales (alta, `kit`, `kit/confirm`, `kit/check`, `reconnect`, alta en modo `attach` o `readonly`, cambio de credenciales) se excluyen del registro de peticiones, y la salida `--json` de `restore-from-replica` no los incluye. Un test captura logs y auditoría de una pasada completa (alta, kit, Ejecución, restauración, reconstrucción) y falla si aparece la clave en Base32, en hexadecimal o en Base64, o la clave secreta del proveedor.
- **Catálogo de ADR-0042**: `ReplicationTargetSecret` **excluida** (la fila que ADR-0042 reservaba para E11); `S3TargetSettings.KeyId`, `KeyCheck` y `CredentialsRejectedSince` en la lista de columnas **permitidas** (identificador, comprobación de 128 bits de un HMAC no invertible y fecha; [ADR-0048](../adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md), criterios C3 y C5); `ReplicaMultipartUpload.Salt` no coincide con los patrones y no es secreta.
- **Rotación**: credenciales del proveedor, sí (`PATCH` con prueba `replica_key` y test de conexión antes de guardar). Clave maestra, **no en sitio** (ADR-0043, punto 9): «Cambiar la clave» en la PWA guía a crear un Destino nuevo con los mismos vínculos y, cuando su primera Ejecución de cada vínculo termine `Completed`, dar de baja el antiguo borrando lo remoto.
- **Clave perdida**: con el servidor vivo, la réplica sigue funcionando (el servidor tiene la clave), pero no se podrá usar sin servidor: la PWA ofrece el mismo camino que la rotación. Sin servidor y sin kit, irrecuperable.

### 18.9 Casos de uso

Todos exigen **superadmin en Sesión `Pwa`** salvo los de MCP (§18.19) y los de restauración (`ListReplicaCopies`, `BrowseReplica`, `ListReplicaVersions`, `RequestReplicaRestore`, `GetReplicaRestore`, `CancelReplicaRestore`), que admiten a cualquier usuario en Sesión `Pwa` con las reglas de §18.16 (`GetReplicaRestore` y `CancelReplicaRestore`, solo quien pidió el trabajo y el superadmin); con otra Sesión, los códigos de §6 (`403 superadmin_required`, `403 interactive_session_required`, `403 session_kind_not_allowed`). «Prueba» = `reauthProof` de `POST /api/auth/reauthenticate` con el propósito indicado y `targetId` = el Destino (o un identificador de alta, `draftId`, generado por la PWA al empezar el alta).

| Caso de uso | Entrada | Salida | Errores | Prueba |
|---|---|---|---|---|
| `ListTargetKinds` | - | Descriptores por tipo (§18.18) | - | - |
| `TestReplicaConnection` | conexión y credenciales, o `targetId` para usar las guardadas | Resultado del test (§18.9.1) | `invalid_endpoint`, `destination_not_allowed`, `invalid_connection`, `too_many_probes`; con `targetId` y un endpoint, contenedor o prefijo distinto del guardado sin prueba → `403 reauthentication_required` | `replica_key` solo si usa las credenciales guardadas contra otra conexión (revisión del PR #23: si no, bastaría una Sesión robada para mandar las credenciales a otro endpoint) |
| `RegisterReplicaTarget` | nombre, conexión, credenciales, papelera remota, Object Lock (modo), ventana, ancho de banda, `mode: new \| attach \| readonly`, `kit?` (`attach` y `readonly`), `confirmForeign?`, `confirmRemoteAhead?` | `new`: Destino `PendingKit` **con el kit en la respuesta**; `attach`: `Reconciling`; `readonly`: `Active` en solo lectura | los de §18.4, `target_name_taken`, `replica_prefix_in_use`, `remote_not_empty` (`new` sobre un prefijo con marcador), `remote_not_found` (`attach`/`readonly` sin marcador), `kit_mismatch`, `foreign_replica_not_confirmed`, `remote_ahead_not_confirmed` (`attach`), `object_lock_not_supported`, `object_lock_unavailable`, `too_many_targets` | `replica_key` |
| `IssueKit` / `ConfirmKit` / `CheckKit` | `targetId` (`group10` en la confirmación; `kit` en la comprobación) | Kit nuevo con clave regenerada (si se perdió la respuesta del alta) / `Active` / `{matches}` | `kit_confirmation_mismatch`, `target_not_pending_kit`, `too_many_kit_checks` | `replica_key` en `IssueKit` |
| `UpdateReplicaTarget` | `If-Match`, cambios (nombre, papelera remota, Object Lock, ventana, ancho de banda, verificación; conexión o credenciales) | Destino | `412`, validación; cambiar conexión exige test correcto y que el marcador remoto sea el del Destino (`remote_marker_mismatch`) | `replica_key` si cambia conexión o credenciales, activa Object Lock, cambia su modo o sube `RemoteTrashDays` con Object Lock activo (U1) |
| `DisableTarget` / `EnableTarget` (E10, ampliados) | `targetId` | Destino | `target_requires_reconnect` (al habilitar uno `server_restored`, `remote_taken_over` o `secrets_unreadable`) | - |
| `ReconnectReplicaTarget` | `targetId`, credenciales, kit, `confirmTakeover`, `confirmRemoteAhead?` | `Reconciling` → `Active` | `kit_mismatch` (comprobación distinta), `remote_not_found`, `foreign_replica_not_confirmed`, `remote_ahead_not_confirmed` (U5) | `replica_key` |
| `UnregisterReplicaTarget` | `targetId`, `remote: keep \| delete`, `confirmName` (con `delete`) | `Retired` o `Retiring` | `export_run_active`, `confirm_name_mismatch` | `replica_key` con `delete` |
| `AddBinding` / `UpdateBinding` / `RemoveBinding` / `PauseBinding` / `ResumeBinding` | `targetId`, raíz, modo, pauta, `includeDbDump` | Vínculo | §18.4; quitar con Ejecución activa → `export_run_active` | `export_dump` si activa el volcado |
| `RequestReplicaRun` | `bindingId` o `targetId` (todos sus vínculos activos), `verifyFull?` | `202` con las Ejecuciones o `RunRequestedAt` | `target_disabled`, `kit_not_confirmed`, `export_run_active`, `too_many_export_runs` | - |
| `RequestReconcile` | `targetId` | `202` | `export_run_active` | - |
| `RequestVerifyRun` (E10, ampliado) | `targetId` | `202` con la Ejecución `Verify` completa y la estimación previa de bytes y peticiones | `target_disabled`, `export_run_active` | - |
| `CancelExportRun`, `ListExportRuns`, `GetExportRun`, `ListExportRunIssues` (E10) | - | También para Ejecuciones de réplica | - | - |
| `ListReplicaCopies` | `nodeId` (Nodo del servidor) | Destinos S3 con copias de ese Nodo y sus Versiones en la réplica (solo nombre del Destino) | `node_not_found` | `read` y `restore` sobre el Nodo |
| `BrowseReplica` / `ListReplicaVersions` | `targetId`, `spaceId?`, `parentNodeId?`, `cursor` / `nodeId` | §18.16 | `target_not_found`, `replica_node_not_found`, `invalid_cursor` | - |
| `RequestReplicaRestore` | `targetId`, `items[]`, `destinationFolderId` | `202` con el trabajo | `replica_node_not_found` (también sin permiso, regla del `404`), `restore_too_large`, `quota_exceeded`, `node_not_found`, `node_in_trash`, `too_many_restore_jobs` | - |
| `GetReplicaRestore` / `CancelReplicaRestore` | `jobId` | Estado e incidencias | `restore_not_found` (también para quien no lo pidió y no es superadmin: §18.16, I14) | - |

#### 18.9.1 Test de conexión

En este orden, con `ProbeConnectionTimeout` (30 s) y como mucho `ProbesPerMinute` (6) por superadmin **(propuesta local)**:
1. Política de destinos salientes (§18.17) y TLS.
2. Hora del servidor contra la cabecera `Date` (desfase de más de 5 min → `clock_skew`).
3. Credenciales y existencia del contenedor (listado de `<prefijo>` con una clave como mucho).
4. `PUT`, `GET` y `DELETE` de `t/<aleatorio>`.
5. Creación y aborto de una subida multiparte.
6. Versionado y configuración de Object Lock del contenedor.
7. **Escrituras condicionales**: `PUT` de `t/<aleatorio>-c` con `If-None-Match: *` dos veces; si la segunda responde `412`, el proveedor las admite (`ConditionalWrites`).
8. **Reglas de ciclo de vida** del contenedor (revisión del PR #23): si alguna expira o mueve a otra clase objetos bajo el prefijo, el test sale `lifecycle_expires_objects` y el alta o el cambio de conexión se **rechaza** (la réplica perdería objetos sin saberlo); si solo aborta subidas multiparte incompletas, es lo recomendado y sale bien. Si el proveedor no deja leerlas, aviso `lifecycle_unknown`.
9. Marcador existente en el prefijo (para `new` debe faltar, para `attach`, `readonly` y reconectar debe estar) y, si está, su última confirmación remota aceptada frente al estado local (`remoteAhead`, U5).

Devuelve `{ok, steps: [{step, status, code?}], objectLock: {supported, enabled, available, defaultRetention?}, versioning, conditionalWrites, lifecycle: {status, rules?}, marker: {present, instanceId?, foreign, lastSeq?, remoteAhead?}, latencyMs}`. Nunca devuelve credenciales ni cuerpos de error del proveedor en bruto (solo un código propio y el código S3).

### 18.10 Ejecución de réplica

Por **vínculo** (ADR-0044, punto 5). `ReplicaWorker` en `DeviceCloud.Jobs`, como mucho `MaxConcurrentReplicaRuns` (1, **propuesta local**) en la instancia; comparte el `IExportThrottle` de lectura con el export (§9.8).

1. **Arranque**: un disparo (§18.13) crea la Ejecución `Preparing` si el Destino está `Active` en `ReadWrite` con el kit confirmado, el vínculo `Active`, sin otra Ejecución activa en el Destino, dentro de la ventana y, si `ManualRunRequired`, solo si la pidió un humano.
2. **Sesión**: arrendamiento en `ReplicaLease` (inserción o toma de uno caducado; latido cada 60 s; caduca a los `LeaseTtl` 10 min). Lee los secretos (`Missing`/`Unreadable` → `Failed(secrets_unreadable)` y el Destino pasa a `Disabled(secrets_unreadable)`, §18.3). Lee el marcador: identificador de registro distinto → `Failed(remote_taken_over)`, el Destino pasa a `Disabled(remote_taken_over)`; formato mayor → `Failed(remote_format_unsupported)`. Un `LIST` de `c/` con `start-after` en la última confirmación conocida compara la remota con `ReplicaCommit`: si el proveedor va por delante con una confirmación de este registro (corte entre subir `c/` y confirmar en la base de datos), se aplica antes de seguir; si va **por detrás**, `ReconcileRequired` y no se escribe (§18.7). Un listado de las subidas multiparte del prefijo aborta las que no estén en `ReplicaMultipartUpload` y tengan más de 24 h.
3. **Inventario**: el de §9.3 (instantánea `REPEATABLE READ`, `ExportRunItem`), con la raíz del vínculo y su modo, sin filtro de permisos (superadmin). Con volcado, `pg_dump --snapshot` arranca en la misma transacción y escribe el volcado **cifrado** a un temporal del staging del servidor (`<staging>/replica-dump/<runId>.part`, contado en el espacio del staging y comprobado contra su margen libre antes de empezar); la subida a `d/<runId>` va **después y desacoplada** de `pg_dump`, para que la transacción de la instantánea no dependa de la velocidad del proveedor. El temporal se borra al confirmar o al terminar la Ejecución sin confirmar **(revisión del PR #23)**.
4. **Subida**, en este orden: Versiones actuales, Versiones anteriores (`WithVersions`) y Blobs retenidos (§18.12). Por cada Blob:
   - `Live` en `ReplicaObject` → nada.
   - `Trashed` → se **revive** (`Live`, sin `PurgeAfter`; con Object Lock, se renueva la retención) sin volver a subirlo.
   - Si no, se lee (`OpenBlobAsync` con `IExportThrottle`), se calcula el SHA-256 mientras se cifra y se sube (§18.14) con `IReplicaUploadThrottle`. Si el hash no coincide, se aborta esa subida (`blob_hash_mismatch`). Al terminar se registra `Live` (lotes de 100 o 30 s): una caída no lo vuelve a subir.
5. **Lo que sobra**: lo de `ReplicaNode`/`ReplicaVersion` **de este vínculo** que no está en el inventario se marca para la papelera remota con su motivo (`deleted`, `replaced`, `out_of_scope`, `purged_on_server`, `moved`). Un objeto pasa a `Trashed` cuando ninguna Versión viva de **ningún** vínculo del Destino lo referencia y no está en `ReplicaDumpBlob`. Lo movido dentro del vínculo es un cambio de `parentId` o `name` en el manifiesto, sin subir nada.
6. **Metadatos**: los cambios respecto a `ReplicaNode`/`ReplicaVersion`/`ReplicaSpace`/`ReplicaAcl` se escriben en segmentos `m/`.
7. **Confirmación**: con volcado, cuando se han intentado subir todos los Blobs del inventario, se sube `d/<runId>` desde el temporal (los que faltan van en `missingBlobs`, como en E10). Se relee el marcador (relevo) y se sube `c/<seq>` con el `registrationId` dentro y, si el proveedor lo admite, con `If-None-Match: *` (§18.7). Después, en **una transacción**, se aplican al estado de réplica los cambios de los pasos 5 y 6, se registra `ReplicaCommit`, se reescribe `ReplicaDumpBlob` y se marca la Ejecución. Luego se purga la papelera remota vencida (§18.11) y, si toca, se escribe una instantánea.
8. **Verificación** (§18.14) e **informe**; estado final, eventos y auditoría; se libera el arrendamiento y se borra el inventario (§9.8).

Una Ejecución `Interrupted` o `Failed` no confirma: los objetos subidos quedan registrados como `Live` (la siguiente no los vuelve a subir) y los segmentos sin confirmación los recoge la reconciliación. El estado del manifiesto en el proveedor y el de la base de datos solo cambian en la confirmación.

### 18.11 Papelera remota y Object Lock

- **Marcar** (decisión del usuario): lo borrado o purgado en el servidor, lo sustituido con modo `Current` y lo que sale del alcance (vínculo quitado o cambiado) se marca con `TrashedAt` y `PurgeAfter = TrashedAt + RemoteTrashDays` (30 por defecto) en el estado de réplica y en el manifiesto. Lo que vuelve (restaurado en el servidor, vínculo ampliado) se **revive** sin subirlo otra vez.
- **Purgar**: al final de cada Ejecución confirmada y en `PurgeReplicaTrash` (diario, **propuesta local**), los objetos `Trashed` con `PurgeAfter` vencido, que no estén en `ReplicaDumpBlob` ni los referencie una Versión viva, pasan a `Purging` y se borran con `DeleteObjects` en lotes de 1000 (con `Content-MD5` o checksum, o uno a uno si el perfil no lo admite); después se registran `purge` en el manifiesto y se borran las filas. Si el contenedor tiene **versionado** (con o sin Object Lock), se borra **por versión** (`ProviderVersionId`), para no dejar versiones antiguas que el proveedor sigue cobrando.
- **Object Lock** (ADR-0044, punto 8, precisado por la decisión del usuario U1 en la revisión del PR #23; opcional, desactivado por defecto; solo si el test de conexión ve versionado y Object Lock activos en el contenedor, si no `object_lock_not_supported`, y solo si la función está **disponible en esta versión**, U2):
  - **Modo `GOVERNANCE` por defecto**: protege de borrados accidentales y de credenciales sin el permiso de saltarse la retención. La guía (0410) pide que las credenciales del servidor **no** tengan ese permiso; si lo tienen, quien las robe puede borrar.
  - **Modo `COMPLIANCE`** como opción avanzada: nadie puede borrar antes de tiempo, ni el superadmin ni el proveedor; por eso su retención tiene un tope de `ComplianceMaxRetentionDays` (90, **propuesta local**) y la PWA lo explica.
  - Activar Object Lock, cambiar de modo o subir `RemoteTrashDays` con Object Lock activo exige reautenticación `replica_key`. La PWA muestra la **fecha de fin de la retención** de lo subido y avisa del coste (renovaciones y almacenamiento que no se puede liberar antes).
  - **Tope de la retención total** (ADR-0049, D4): con `Compliance`, `RemoteTrashDays + ObjectLockRenewSlack` ≤ `ComplianceMaxRetentionDays` (`RemoteTrashDays` ≤ 83). Si no se cumple, `invalid_replica_settings` con `compliance_retention_too_long`. `Governance` no tiene tope.
  - Cada `PUT` lleva retención en el modo del Destino hasta `ahora + RemoteTrashDays + ObjectLockRenewSlack` (7 días, **propuesta local**). Se guardan `ProviderVersionId` y `RetainUntil`.
  - `RenewObjectLock` (diario) alarga a `ahora + RemoteTrashDays + ObjectLockRenewSlack` la retención de lo que hace falta para recuperar la réplica cuya `RetainUntil` caiga dentro de los próximos `ObjectLockRenewSlack` días: los objetos vivos del CAS, el marcador y `keycheck`, las dos últimas instantáneas `s/`, las confirmaciones `c/` y los segmentos `m/` **desde la última instantánea** y el **último volcado** `d/`. Cada objeto se renueva más o menos una vez por periodo de papelera.
  - Al marcar un objeto para la papelera, su `PurgeAfter` es el mayor entre `TrashedAt + RemoteTrashDays` y su `RetainUntil`. La purga borra **por `ProviderVersionId`**. Si el proveedor la rechaza por retención (relojes distintos), se reintenta al día siguiente.
  - Volver a subir un objeto (corrupto, `Missing`) crea otra versión: la anterior va a `ReplicaStaleVersion` y se borra cuando vence su retención.
  - Garantía (`COMPLIANCE`): nada de lo necesario para recuperar la réplica se puede destruir antes de que pase su papelera remota, tampoco con las credenciales del servidor. Con `GOVERNANCE`, la misma garantía frente a todo el que no tenga el permiso de saltarse la retención. Consecuencias, que la PWA explica: renovar cuesta una petición por objeto y periodo; dar de baja con borrado remoto termina cuando vencen las retenciones.
  - Si un objeto vivo se borra o se sobrescribe a pesar de todo, el lector recupera **la última versión que descifra** con `ListObjectVersions` y la lectura por versión (U2, §18.16).
  - Activar Object Lock en un Destino con objetos ya subidos aplica la retención desde la siguiente Ejecución y `RenewObjectLock` la pone a los existentes por lotes. Desactivarlo no acorta las retenciones puestas.
- **Disponibilidad** (U2): Object Lock solo se ofrece cuando los casos de Object Lock de la suite de contrato (0411) pasan en verde contra el motor que elija S1. Mientras el motor no lo admita, la función queda apagada en el código (`ObjectLockAvailable = false`, constante de compilación que cambia el issue que deje la suite en verde) y la PWA la muestra como «No disponible en esta versión». No se añade ninguna imagen de pruebas nueva para probarlo.

### 18.12 Retención en el GC

ADR-0044, punto 6 (decisión del usuario: 14 días, Destino **activo**).
- **Cuándo**: Storage amplía `FileVersionPurged` de forma aditiva con `SpaceId`, `AncestorIds` (los antepasados del Nodo en el momento de la purga, incluido el Nodo raíz del Espacio), `Name` y `WasCurrent` ([storage.md §17.2](storage.md#172-evento-fileversionpurged)), en **todos** los puntos que lo publican. El manejador crea una fila `ReplicaBlobHold` por cada **vínculo** `Active` de un Destino S3 `Active` en `ReadWrite` que la cubre, si el Blob no está `Live` ni `Trashed` en su `ReplicaObject` y si el Destino no supera sus topes. `ExpiresAt = HeldSince + BlobHoldDays` (14).
- **Granularidad por vínculo** (revisión del PR #23, sustituye a la retención por Espacio): un vínculo cubre la Versión si su raíz está en `AncestorIds` (o es servidor completo) **y** su modo la incluía: con `Current`, solo si `WasCurrent`; con `WithVersions`, cualquiera. Así no se retiene nada fuera del alcance de la réplica.
- **`IsHeldAsync` / `FilterHeldAsync`**: un hash está retenido si tiene alguna fila con `ExpiresAt > ahora` de un Destino `Active`. El GC (§6.9 de Storage) cuenta la retención como una referencia en el *mark* y en el recuento bajo bloqueo del *sweep*. Tras liberarse, el Blob necesita aún la gracia completa del GC (7 días) para borrarse.
- **Subida**: la siguiente Ejecución de **ese** vínculo sube el Blob directamente como `Trashed` (motivo `purged_on_server`, `PurgeAfter = ahora + RemoteTrashDays`) con su Versión y su Nodo en el manifiesto. Si el Nodo ya no existe ni está en `ReplicaNode` (un fichero nuevo purgado antes de la primera Ejecución), se anota con el `Name` y los `AncestorIds` del evento bajo su antepasado más cercano que esté en la réplica **(decisión local)**. Después se borra la fila.
- **GC en modo seguro**: si la consulta de retenciones falla, el GC no borra nada en esa pasada ([storage.md §17.1](storage.md#171-retenciones-en-el-gc)). Tras `HoldProviderFailureAlertAfter` (3, **propuesta local**) pasadas seguidas con ese fallo, Storage publica un fallo de mantenimiento (`storage.gc.holds_unavailable`), que llega a los superadmins como aviso del sistema (E9) y aparece en el panel de salud.
- **Topes** (DoS; ajustes de negocio): `MaxHeldBytesPerTarget` (20 GiB) y `MaxHeldBlobsPerTarget` (100 000) por Destino, **propuesta local**. Por encima, la Versión purgada no se retiene, se abre un episodio `HoldCapReachedSince` y se publica `ReplicaBlobsReleased` con motivo `cap`.
- **Liberar**:
  - `ExpireReplicaHolds` (cada hora) borra las vencidas y publica `ReplicaBlobsReleased` (recuento y bytes, motivo `expired`) una vez por pasada y Destino.
  - Deshabilitar, retirar, pausar o quitar el vínculo y los pasos de reinicio tras restaurar liberan en el acto (motivos `target_disabled`, `target_retired`, `binding_removed`, `server_restored`), sin aviso.
  - Todo queda en el panel de salud.
- Un vínculo enorme no agota nada: solo se retiene lo purgado de su alcance, con tope; la subida de Blobs va en flujo, sin temporales; el único temporal es el volcado cifrado, contado en el staging (§18.10).

### 18.13 Disparos, pauta, ventana y ancho de banda

- **Pauta por vínculo** (decisión del usuario): `Interval` (cada N horas desde la última Ejecución terminada `Completed` o `CompletedWithErrors`) o `Cron` (zona del vínculo); **diaria por defecto** (`Interval` de 24 h). `ScheduleReplicas` (cada minuto) fija `ScheduleDueSince` al vencer y lanza **una** Ejecución cuando el Destino puede (las ocurrencias perdidas no se acumulan); se limpia al terminar `Completed` o `CompletedWithErrors`.
- **Orden entre vínculos** (revisión del PR #23): cuando hay varios vínculos con la pauta vencida y solo cabe una Ejecución, se elige el de `ScheduleDueSince` **más antiguo** (a igualdad, `Position`), para que ninguno se quede siempre detrás.
- **Espera tras un fallo** (revisión del PR #23): un vínculo cuya Ejecución termina `Failed` o `Interrupted` (salvo `window_closed`, `Cancelled` y `lease_lost`) no se vuelve a lanzar de forma automática hasta `RetryNotBefore = fin + min(15 min × 2^(ConsecutiveFailures − 1), 24 h)` (**propuesta local**); una Ejecución correcta pone `ConsecutiveFailures` a 0. «Ejecutar ahora» no espera.
- **Ejecutar ahora** (PWA o MCP): por vínculo o por Destino (todos sus vínculos activos, en orden de `Position`). `MaxRunOpensPerTargetPerHour` (6) de E10 también vale aquí.
- **Ventana horaria** (opcional, por Destino): fuera de la ventana no se arranca nada (el disparo queda pendiente). Al cerrarse con una Ejecución en curso, se dejan de empezar subidas, se esperan como mucho 2 min las partes en vuelo y la Ejecución acaba `Interrupted(window_closed)`. La siguiente sigue de forma incremental.
- **Ancho de banda** (opcional, por Destino): `IReplicaUploadThrottle`, cubo de fichas por Destino sobre los bytes cifrados que se suben. La **lectura** de Blobs pasa además por el `IExportThrottle` único de la instancia (§9.8), que baja a 8 MiB/s mientras haya backups subiendo (decisión del usuario).
- **Atraso**: `DetectReplicaOverdue` (cada hora) marca `OverdueSince` en los vínculos `Active` de Destinos `Active` cuya última Ejecución correcta (o su alta) es anterior a `max(3 × periodo, 48 h)` (**propuesta local**, como los Jobs atrasados de E4; el periodo de un cron es el intervalo entre sus dos próximas ocurrencias) y publica `ReplicaOverdue` una vez por episodio; se cierra con una Ejecución correcta.
- **Tras reconectar** (`ManualRunRequired`): las automáticas no arrancan hasta una Ejecución manual de cada vínculo, que la PWA presenta con el aviso de §18.15.

### 18.14 Fallos, reintentos, reanudación y costes

| Caso | Qué pasa |
|---|---|
| **429, 503, `SlowDown`, 500, 502, 504, tiempo agotado, conexión cortada** | Reintento del adaptador (los del SDK, desactivados) con espera exponencial desde 1 s, con *jitter* completo, hasta 5 min; se respeta `Retry-After` (hasta 15 min); como mucho `MaxAttemptsPerRequest` (8). Si la espera acumulada de la Ejecución supera `ThrottleGiveUpAfter` (30 min) → `Interrupted(provider_throttled)`; si se agotan los intentos de una petición por indisponibilidad → `Interrupted(provider_unavailable)`. **Propuestas locales** |
| **Credenciales rechazadas** (`InvalidAccessKeyId`, `SignatureDoesNotMatch`, `AccessDenied` al leer el marcador o al subir) | Sin reintentos: `Failed(credentials_rejected)`, `CredentialsRejectedSince` y evento `ReplicaCredentialsRejected` (aviso). Las automáticas siguen intentándolo según la pauta (como mucho una vez al día mientras dure el episodio, **propuesta local**) por si es transitorio; se cierra con una Ejecución correcta o al cambiar las credenciales |
| **Contenedor inexistente**, **desfase de reloj**, **formato remoto mayor**, **`keycheck` que no descifra** | `Failed` con `container_not_found`, `clock_skew`, `remote_format_unsupported` o `key_mismatch`; aviso |
| **Secretos ilegibles** (anillo de Data Protection perdido o cambiado) | `Failed(secrets_unreadable)`, Destino `Disabled(secrets_unreadable)`, aviso `Critical`; solo sale reconectando con credenciales y kit |
| **Subida multiparte cortada** | Objetos de más de `MultipartThreshold` (64 MiB) en partes de `ChunksPerPart` trozos (16 por defecto; más si el objeto superaría las 10 000 partes), hasta 4 en paralelo. `ReplicaMultipartUpload` guarda el `UploadId`, la sal y las partes hechas. **Solo se reanudan objetos de tipo `blob`**, y siempre con la **misma sal** (invariante con test): la siguiente Ejecución consulta `ListParts`, **relee el Blob entero** para comprobar su SHA-256 (las partes ya subidas se descartan del cálculo cifrado pero no de la comprobación del hash), vuelve a cifrar desde el trozo de la primera parte pendiente y completa. Cualquier otra subida multiparte cortada (volcado, segmentos, instantáneas) se **aborta** y se empieza de nuevo. Una subida reanudada cuyo Blob ya no hace falta se aborta. Al dar de baja un Destino se abortan sus subidas abiertas |
| **Caída del servidor** | `AbandonExportRuns` (E10, cada 5 min) marca `Interrupted(server_restarted)` las Ejecuciones sin latido; el arrendamiento caduca a los 10 min; lo registrado como `Live` no se repite |
| **Arrendamiento perdido** (latido que no se pudo renovar a tiempo) | Se deja de escribir en cuanto se detecta y la Ejecución acaba `Interrupted(lease_lost)` sin confirmar |
| **Idempotencia** | Nombres de objeto deterministas por hash (`PUT` repetido = mismo objeto); confirmaciones con número de secuencia; aplicar un segmento dos veces da el mismo estado; `requestId` en «ejecutar ahora» desde MCP |
| **Costes** | Sin `LIST` ni `HEAD` del CAS completo en una Ejecución normal. Lo que sí hace: 1 `GET` del marcador, 1 `LIST` de `c/` con `start-after`, 1 listado de multipartes, un `PUT` por Blob nuevo (o por parte), 1–N `PUT` de segmentos, 1 `PUT` de confirmación y la verificación (`VerifySampleObjects` `HEAD`, 100; la porción rotatoria; `VerifyDeepSampleObjects` descargas, 5, de como mucho 64 MiB; **propuestas locales**). La reconciliación hace un `LIST` por cada 1000 objetos cada 30 días. El informe cuenta las peticiones por tipo y la PWA estima el coste de una verificación completa (bytes a descargar) antes de lanzarla. La guía (0410) recomienda una regla de ciclo de vida `AbortIncompleteMultipartUpload` en el contenedor |

**Verificación** (§9.6, adaptada; ampliada en la revisión del PR #23):
- `HEAD` de `VerifySampleObjects` objetos subidos en la Ejecución: tamaño igual a `StoredSize` y, si el perfil devuelve checksum, igual al del contenido cifrado.
- **Porción rotatoria** de objetos antiguos: cada Ejecución hace `HEAD` de `⌈objetos vivos / VerifyRotationDays⌉` objetos siguiendo `VerifyCursor` por nombre, de modo que **todos** se comprueban al menos una vez cada `VerifyRotationDays` (30, **propuesta local**) con la pauta diaria.
- Descarga y descifrado de `VerifyDeepSampleObjects` objetos al azar de todo el Destino (comprueba la cadena entera, incluida la clave); el volcado subido se comprueba con `HEAD`.
- Un `HEAD` que responde **404** marca el objeto `Missing` y fuerza la reconciliación (`ReconcileRequired`) antes de la siguiente Ejecución.
- La **completa** (`RequestVerifyRun`, Ejecución `Verify`) descarga y descifra todo; la PWA muestra antes el volumen.
- Un fallo → `verify_mismatch`, `Corrupt = true` y la siguiente Ejecución lo vuelve a subir.

### 18.15 Reconciliación, conexión, relevo y baja

- **Reconciliación** (Ejecución `Reconcile`, con arrendamiento): cada `ReconcileEveryDays` (30, **propuesta local**), bajo demanda, al conectar y al reconectar.
  - Lista `b/`: los objetos de `ReplicaObject` que no aparecen pasan a `Missing` (la siguiente Ejecución los vuelve a subir si siguen haciendo falta; si no, se borran del estado).
  - Los objetos remotos desconocidos van a `ReplicaStrayObject` y se borran si siguen desconocidos pasados `RemoteTrashDays`.
  - Lee la última instantánea y los segmentos confirmados (de `c/`) y corrige `ReplicaNode`, `ReplicaVersion`, `ReplicaSpace`, `ReplicaAcl`, `ReplicaCommit` y `ReplicaDumpBlob`.
  - Los segmentos sin confirmación más antiguos que la última confirmación van a la papelera remota.
  - Coste: un `LIST` por cada 1000 objetos más la descarga del manifiesto.
- **Estado perdido tras una restauración** del servidor: las tablas `Replica*` del volcado describen el proveedor en el momento del volcado; la reconexión siempre reconcilia antes de nada.
- **Conectar una réplica existente** (`RegisterReplicaTarget` con `mode: attach`, ADR-0045): el test de conexión encuentra el marcador; el kit se valida contra `keyCheck` y descifrando `keycheck`; si el marcador es de otra instancia hay que confirmarlo (`foreign_replica_not_confirmed`). Se reconcilia desde el manifiesto y los vínculos de la réplica se crean `Detached` (sin raíz aquí, con su ruta de entonces como `DetachedLabel`). Sus Nodos se pueden restaurar (§18.16). Al quitar uno, lo suyo va a la papelera remota.
- **Conectar en solo lectura** (`mode: readonly`, decisión del usuario U5, revisión del PR #23): el kit se valida igual, pero **no** hay relevo, **no** se escribe el marcador ni nada en el proveedor, **no** hay vínculos activos, Ejecuciones de réplica, retenciones ni purgas; solo reconciliaciones de lectura (sin mandar nada a la papelera remota). Sirve para explorar, restaurar Nodos y hacer **simulacros de recuperación** mientras el servidor original sigue replicando. Pasar a `ReadWrite` es reconectar con relevo.
- **Réplica por delante** (U5): al reconectar o conectar con relevo, si la última confirmación remota aceptada es **posterior** al estado local (a la última `ReplicaCommit`, o al volcado del que se reconstruyó el servidor), tomar la réplica exige `confirmRemoteAhead` (`remote_ahead_not_confirmed` si falta). La PWA lo explica: «Otro servidor sigue escribiendo en esta réplica (última confirmación del {fecha}). Si la tomas, ese servidor dejará de replicar aquí. Si solo quieres consultar o restaurar, conéctala en solo lectura».
- **Relevo** (ADR-0045, punto 4; atómico desde la revisión del PR #23, §18.7): conectar y reconectar en `ReadWrite` escriben un `registrationId` nuevo en el marcador, pasan el anterior a `previousRegistrations` con su `untilSeq` (tras confirmación si era de otra instancia o de otro registro, y `confirmRemoteAhead` si toca). El servidor anterior falla su siguiente sesión con `remote_taken_over`, deshabilita el Destino, lo audita y avisa (`replica.run_failed`, `Critical`). Una Ejecución del servidor anterior ya en curso puede subir objetos y hasta una confirmación con `seq > untilSeq`, pero los lectores la **ignoran** (no es del registro vigente) y, con escrituras condicionales, ni siquiera puede ocupar un `seq` ya usado; sus objetos quedan como sueltos y la reconciliación los recoge.
- **Deshabilitado** (`by_owner`): no hay Ejecuciones, ni retenciones, ni atraso; lo remoto no cambia. Al habilitar, si pasó más de `ReconcileEveryDays`, reconcilia primero.
- **Baja conservando lo remoto** (por defecto): `Retired`; se borran los secretos y el estado de réplica (no los registros de Ejecuciones). El kit sigue sirviendo para conectar esa réplica desde otro servidor o reconstruir. La PWA recuerda que el proveedor sigue cobrando.
- **Baja borrando lo remoto** (prueba `replica_key` y nombre escrito): `Retiring`; una Ejecución `RemoteDelete` aborta las subidas multiparte abiertas y borra todo el prefijo por lotes (por versión si hay versionado). Con Object Lock, lo retenido se reintenta cada día hasta su vencimiento, y entonces el Destino pasa a `Retired` y se borran los secretos. Las retenciones de Blobs se liberan al pedirla. Un Destino `ReadOnly` solo se da de baja conservando lo remoto (nunca borra lo que no es suyo).

### 18.16 Restauración

**Nodos sueltos** (decisión del usuario; ADR-0045, punto 5; quién, **U3** de la revisión del PR #23, resuelve [Q132](../research/04-handoff-especificador.md#preguntas-abiertas)):
- **Quién puede restaurar un Nodo de la réplica** (Sesión `Pwa`, autorización normal de E3 con la regla del `404`):
  - **Nodo que sigue existiendo en el servidor** (activo o en su papelera): quien tenga `restore` **y** `read` efectivos sobre él. Para una carpeta, los descendientes que existen en el servidor se filtran como los listados de E5 (sin `read`, se corta el subárbol).
  - **Nodo purgado del servidor** **(decisión local, regla conservadora)**: si en la cadena de Nodos purgados entre él y su antepasado más cercano que **sigue existiendo** no hay ninguna ACE explícita en la ACL del manifiesto (es decir, heredaba los permisos de ese antepasado), vale `restore` y `read` efectivos sobre ese antepasado existente. Si hay alguna ACE explícita en esa cadena, o no queda ningún antepasado existente (Espacio eliminado), **solo el superadmin**. Justificación: sin ACE propia, los permisos que tenía son los que hoy da su antepasado; con una ACE propia ya no se pueden reevaluar con certeza, y la ACL del manifiesto es informativa.
  - **Superadmin**: explora y restaura todo con sus bases en Sesión `Pwa` (ADR-0025), auditado como `storage.superadmin.access` (ADR-0023) agregado por trabajo.
  - **Destino**: `write` sobre la carpeta de destino, cuota del Espacio y del usuario, como cualquier Versión nueva.
- **Encontrar copias**: `ListReplicaCopies(nodeId)` desde el detalle de un fichero o carpeta del servidor (`read` y `restore`): qué Destinos S3 tienen copia y qué Versiones (solo el nombre del Destino, nunca su conexión). Para Nodos purgados, el usuario parte de su carpeta antepasada existente.
- **Explorar**: `BrowseReplica` sobre el estado de réplica (sin peticiones al proveedor): Espacios, carpetas y ficheros con su estado frente al servidor (`present`, `trashed_on_server`, `missing_on_server`) y, si están en la papelera remota, `purgeAfter`. A un usuario solo se le muestran los Nodos que podría restaurar con la regla anterior; el resto no se nombra (regla del `404`). `ListReplicaVersions` da las Versiones de un fichero que hay en la réplica (con `history` además, para las no actuales).
- **Restaurar**: `items` = Nodos (fichero o carpeta, con su subárbol) o Versiones concretas; destino, una carpeta `Active` de un Espacio. Por cada fichero se restaura la **Versión actual en la réplica** (o la indicada) como Versión **nueva**; una carpeta recrea su subárbol bajo el destino. Nombres: los de la réplica, validados con `ValidateName`; si chocan, ` (restaurado)` y ` (restaurado n)` antes de la extensión **(decisión local)**.
- **Trabajo** (`ReplicaRestoreJob`, `ReplicaRestoreWorker`, uno a la vez en la instancia, **propuesta local**), con la principal de quien lo pidió. Un trabajo (solo lo ven y lo cancelan **quien lo pidió** y el **superadmin** en su Sesión `Pwa`; para cualquier otro usuario, `404 restore_not_found`, sin revelar que existe (regla del `404`; auditoría de coherencia, 2026-11-24, I14)), con su informe y sus incidencias; al empezar y en cada lote se **vuelve a autorizar** con la regla anterior (si perdió el permiso, el resto queda `node_not_found`). Por cada contenido:
  1. **Siempre** se descarga y se descifra de la réplica (U3): **nunca** se reutiliza un Blob local por hash, aunque exista. Reutilizarlo convertiría al servidor en un *confused deputy*: daría a quien restaura un contenido local por el mero hecho de conocer su hash, sin pasar por lo que la réplica guarda para esa Versión.
  2. Se guarda con `StoreBlobAsync` a través de un flujo que comprueba el SHA-256 y **falla en la última lectura** si no coincide, de modo que no se confirma nada con otro contenido (si el Blob ya existe en el almacén, `StoreBlobAsync` responde `AlreadyPresent` tras haberlo comprobado).
  3. `EnsureFolderPathAsync` y `CommitVersionAsync` aplican `write` sobre el destino, la cuota del Espacio y del usuario y los conflictos de siempre.
- **Versiones borradas en el proveedor**: si un objeto vivo falta o no descifra y el contenedor tiene versionado, el lector prueba sus versiones (`ListObjectVersions`, de la más reciente a la más antigua) y usa **la última que descifra y da el hash esperado** (U2); si ninguna, incidencia `blob_missing`.
- **Cuota** (reglas existentes): antes de empezar se compara el total con el hueco de las cuotas del destino (`quota_exceeded` si no cabe); durante, el primer `QuotaExceeded` detiene el trabajo con `CompletedWithErrors` y el resto queda sin restaurar en el informe.
- **Límites**: `MaxRestoreBytesPerJob` (200 GiB), `MaxRestoreItemsPerJob` (100 000) y `MaxQueuedRestoreJobs` (5), **propuestas locales**. La descarga pasa por un limitador de lectura del proveedor del Destino (el de subida, compartido) y la escritura por Storage.
- **Auditoría**: `replication.replica.restore.requested` y `.finished` (recuentos); cada Versión creada audita como una subida de Storage con `origin = replica_restore`; con las bases del superadmin, además `storage.superadmin.access`.

**Reconstrucción completa desde la nube** (decisión del usuario; ADR-0045, punto 1). Comando del contenedor, que comparte la tubería de §8.1 a través de un `IRestoreSource` con dos implementaciones (disco y réplica) **(decisión local)**:

```
devicecloud-server restore-from-replica --endpoint <url> --container <contenedor> --prefix <prefijo>
    [--region <r>] [--addressing path|virtual] [--profile <perfil>] [--commit <seq>]
    (--kit-file <ruta> | --kit-stdin) [--dry-run] [--json] [--new-instance-id]
    # credenciales: DEVICECLOUD_REPLICA_ACCESS_KEY_ID, DEVICECLOUD_REPLICA_SECRET_ACCESS_KEY, DEVICECLOUD_REPLICA_SESSION_TOKEN
```

1. **Comprobaciones**: la política de destinos salientes vale también aquí, con la lista permitida de la configuración del contenedor, porque la base de datos está vacía. Después, el marcador; el kit contra `keyCheck` y `keycheck` (`kit_mismatch`); la última confirmación con volcado **de un registro aceptado** (o `--commit`), descifrada; si hay confirmaciones aceptadas **posteriores** a esa (otro servidor sigue escribiendo, U5), el comando lo avisa y, con `--dry-run`, lo pone en el informe con su fecha; la suma del volcado tras descargarlo descifrado a `restore-dump.part` junto a los datos del servidor (la única copia temporal en disco, necesaria para `pg_restore`); y el resto de comprobaciones de §8.1, paso 1.
2. a 3. `pg_restore` y migraciones, como en §8.1.
4. **Blobs**: los de `dumpBlobs` de la confirmación, por nombre HMAC, descargados, descifrados, comprobados e importados con `IStorageDisasterRecovery.ImportBlobAsync`; 4 en paralelo y reanudable. Si un objeto falta o no descifra y hay versionado, se usa la última versión que descifra y da el hash (U2).

La reconstrucción **no escribe nada** en el proveedor: sirve también como **simulacro de recuperación** en un servidor de pruebas sin molestar al original (U5). Lo mismo el volcado descifrado: se borra al terminar.
5. a 7. Lo que falta, pasos de reinicio e informe, como en §8.1. La auditoría `replication.restore.completed` lleva `source = replica`.

Diferencias: el progreso guarda `SourceKind = Replica` y el descriptor (sin secretos); la clave vive solo en memoria del proceso; el kit nunca se acepta por argumento. **Pasos de reinicio de Replication** (amplía el de 0398; issue 0426): los Destinos S3 quedan `Disabled(server_restored)` con `ReconcileRequired` y `ManualRunRequired`; se borran sus arrendamientos, subidas multiparte (se abortarán al reconectar), retenciones y trabajos de restauración (`Failed(server_restored)`). Esto vale igual tras un `restore-from-export`. Guía `docs/setup/recuperacion-desde-replica.md` (la crea 0431).

### 18.17 Destinos salientes

ADR-0044, punto 9, sobre la política de [notifications.md §8.6](notifications.md#86-destinos-salientes-ssrf), extraída a `DeviceCloud.OutboundHttp` (0402) sin cambiar sus reglas:
- Solo `https` (como en Q121 para los webhooks; un S3 de casa sin TLS no sirve: decisión del usuario en [Q130](../research/04-handoff-especificador.md#preguntas-abiertas)), puerto de la URL o 443, IP literal canónica, sin credenciales en la URL, sin redirecciones, sin proxy.
- DNS resuelto y validado en **cada conexión**, con la conexión abierta contra la IP validada (contra el *DNS rebinding*).
- Públicas, sí. Privadas, CGNAT, ULA y *loopback*, solo con la lista permitida **propia** `Replication:Replica:S3PrivateAllowlist` (ajuste de negocio, el mismo tipo que la de Notifications, que edita el superadmin): un S3 en la red de casa es un Destino legítimo, pero hay que permitirlo de forma explícita. Enlace local, metadatos de nube y reservadas, nunca.
- **Servicios del despliegue, nunca**, ni con la lista permitida: la base de datos y el motor de Blobs propio (replicar al propio almacén no protege de nada) **(decisión local, que aplica U4 de E9)**.
- **Reutilización de conexiones**: a diferencia de los webhooks (B1 de E9), el cliente S3 reutiliza conexiones validadas con `PooledConnectionLifetime` de 5 min, para no pagar un saludo TLS por parte; un cambio de la lista permitida se aplica como mucho a los 5 min **(decisión local)**.
- Bloqueos auditados agregados (`replication.replica.connection.blocked`, con el host y el motivo).
- Los tests de contrato contra el motor local (HTTP en una red de Docker) inyectan un transporte de prueba; la política se prueba aparte con el conector falso de 0328 (§18.25).

### 18.18 API REST

Problem Details con `code`; `If-Match` en `PATCH`. Sesión `Pwa` de un superadmin salvo donde se indique (las de restauración, cualquier usuario con las reglas de §18.16). Las rutas de E10 `/api/exports/targets…` responden `404 target_not_found` a un Destino que no sea `LocalDisk` (§18.1).

| Método y ruta | Uso |
|---|---|
| `GET /api/replication/target-kinds` | Descriptores: `[{kind: "S3", label, fields: [{name, type: text\|url\|secret\|select\|number\|bool\|time\|timezone, required, options?, min?, max?, help, group}], capabilities, features: {objectLockAvailable}, profiles: [{id, label, defaults, tested: bool, notes}]}]`; `LocalDisk` aparece con `wizard: "export-disk"` (asistente de E10) |
| `POST /api/replication/targets/test-connection` | `{connection, credentials?, targetId?, mode}` → resultado de §18.9.1; con `targetId` y otra conexión, `reauthProof` |
| `GET /api/replication/targets` | Destinos S3 con estado, modo de acceso, conexión (credenciales enmascaradas), kit confirmado, Object Lock (modo y fin de la retención de lo subido), ventana, ancho de banda, vínculos con su última Ejecución y atraso, retenciones, `version` |
| `POST /api/replication/targets` | Alta (`mode: new \| attach \| readonly`), `reauthProof` (`replica_key`, `targetId` = `draftId`); con `new`, la respuesta incluye el kit (`no-store`) |
| `PATCH /api/replication/targets/{id}` | Cambios (`reauthProof` si toca la conexión, las credenciales u Object Lock, o sube la papelera con Object Lock) |
| `DELETE /api/replication/targets/{id}?remote=keep\|delete` | Baja (`{confirmName, reauthProof}` con `delete`) |
| `POST /api/replication/targets/{id}/kit` · `/kit/confirm` · `/kit/check` | §18.8 |
| `GET /api/replication/nodes/{nodeId}/copies` | `ListReplicaCopies` (§18.16), cualquier usuario con `read` y `restore` |
| `POST /api/replication/targets/{id}/disable` · `/enable` · `/reconnect` · `/reconcile` · `/verify` | §18.9 |
| `POST /api/replication/targets/{id}/runs` | «Ejecutar ahora» de todos los vínculos activos |
| `GET/POST /api/replication/targets/{id}/bindings` · `PATCH/DELETE …/bindings/{bindingId}` · `POST …/bindings/{bindingId}/runs` · `/pause` · `/resume` | Vínculos |
| `GET /api/replication/targets/{id}/browse?spaceId&parentNodeId&cursor` · `…/browse/{nodeId}/versions` | §18.16 |
| `POST /api/replication/targets/{id}/restores` · `GET /api/replication/restores/{jobId}` (`/issues?cursor`) · `POST …/{jobId}/cancel` | §18.16 |
| `GET /api/exports/runs/{runId}` (E10) | También Ejecuciones de réplica (mismo informe con `requests` y `bindingId`) |
| `GET /api/admin/health/replication` (E10) | Añade `replicas` (§18.20) |

**Códigos nuevos**: `invalid_endpoint` (400), `invalid_connection` (400, con `reason`), `invalid_replica_settings` (400), `invalid_binding` (400, con `reasons`), `destination_not_allowed` (400), `replica_prefix_in_use` (409), `remote_not_empty` (409), `remote_not_found` (409), `remote_marker_mismatch` (409), `foreign_replica_not_confirmed` (409), `remote_ahead_not_confirmed` (409), `object_lock_not_supported` (409), `object_lock_unavailable` (409), `lifecycle_expires_objects` (409), `kit_mismatch` (400), `too_many_kit_checks` (429), `kit_confirmation_mismatch` (400), `kit_not_confirmed` (409), `target_not_pending_kit` (409), `target_requires_reconnect` (409), `confirm_name_mismatch` (400), `replica_node_not_found` (404), `restore_not_found` (404), `restore_too_large` (400), `too_many_restore_jobs` (429), `too_many_probes` (429), `binding_not_found` (404), `manual_run_required` (409, solo desde MCP), `target_read_only` (409). Códigos de fin e incidencias: §18.3.

### 18.19 MCP y aprobaciones

Decisión del usuario: las **mismas reglas que E10 tras Q128** ([§11](#11-mcp-y-aprobaciones), [mcp.md §15](mcp.md#15-ampliaciones-de-e11), [approvals.md §16](approvals.md#16-ampliaciones-de-e11)).
- **Qué ve una IA**: un Destino S3 no `Retired` es visible para una credencial de IA si su dueño es **superadmin** y al menos uno de sus vínculos es **visible**. Un vínculo es visible si su raíz está en el alcance de la credencial (ADR-0035) y le es legible sin bases privilegiadas (ADR-0025). Los vínculos de **servidor completo** y los `Detached` **nunca** son visibles. La unidad es el vínculo porque cada Ejecución es de un vínculo, que es lo que hacía E10 con el Destino entero **(decisión local)**. Del Destino se ven nombre, estado, proveedor (solo el host) y los vínculos visibles; nunca credenciales, prefijo ni kit.
- **Tools nuevas**: `list_replicas` (Destinos y vínculos visibles con su estado, última Ejecución y atraso) y `run_replica` (`bindingId`; sin aprobación, como `run_export`: sube cifrado a un Destino que eligió un humano y no da a la IA acceso a nada nuevo). `list_export_runs` y `get_export_run` aceptan también Ejecuciones de réplica de vínculos visibles.
- **`configure_replication`** (operación `replication.configure`, `ApprovalOnly`, `RequiresReauthentication = true`): operaciones nuevas `add_binding`, `update_binding` y `remove_binding` sobre Destinos S3 existentes, si el dueño es superadmin. Cada raíz tiene que estar en el alcance y serle legible. Servidor completo → `invalid_binding` (`full_server_not_allowed_for_ai`), así que el volcado nunca llega por esta vía (y si llegara, la prueba `export_dump`, como en E10). Crear Destinos S3, cambiar su conexión o credenciales, el kit, reconectar, borrar lo remoto y restaurar **no** existen por MCP: las credenciales y la clave nunca pasan por una IA **(decisión local)**.
- **Restaurar desde la réplica** no se ofrece por MCP **(decisión local: la decisión del usuario la sitúa en la PWA)**.
- **Tools y operaciones de E10** (`list_export_targets`, `list_export_candidates`, `run_export` y `configure_replication` con `register`, `update` o `unregister`): solo `LocalDisk`; un `targetId` S3 → `target_not_found` y los listados no lo incluyen (§18.1). Un Destino S3 `ReadOnly` no es visible por MCP (no tiene vínculos activos).

### 18.20 Eventos, auditoría, avisos y panel de salud

**Eventos** (`DeviceCloud.Replication.Contracts`, tras el commit):

| Evento | Datos | Consumidores |
|---|---|---|
| `ReplicaRunFinished` | TargetId, BindingId, RunId, Kind, State, EndReason?, ObjectsUploaded, ErrorCount, FinishedAt | Notifications |
| `ReplicaOverdue` | TargetId, BindingId, OverdueSince, Hours | Notifications |
| `ReplicaCredentialsRejected` | TargetId, Since | Notifications |
| `ReplicaTargetDisabled` | TargetId, Reason{secrets_unreadable\|remote_taken_over}, At | Notifications (aviso `Critical`) |
| `ReplicaProviderBehind` | TargetId, LocalSeq, RemoteSeq, Since | Notifications |
| `ReplicaBlobsReleased` | TargetId, Reason{expired\|cap}, Count, Bytes, At | Notifications |
| `ReplicaTargetRetired` | TargetId | Notifications (cierra episodios) |

Consume además: `FileVersionPurged` (§18.12), `SpaceDeleted` y `NodePurged` (quita la raíz del vínculo; lo suyo va a la papelera remota en la siguiente Ejecución de mantenimiento del Destino) y `UserDeactivated` (si no queda ningún superadmin activo, nada cambia: los Destinos son de la instancia).

**Avisos** (decisión del usuario; [notifications.md §18](notifications.md#18-ampliaciones-de-e11)): `replica.run_failed` (fallida, con errores o interrumpida salvo `window_closed`; **un aviso por hecho**: excluye los motivos que ya tienen su propio aviso, `remote_taken_over` y `secrets_unreadable` → `replica.target_disabled`, `credentials_rejected` → `replica.credentials_rejected` y `provider_behind` → `replica.provider_behind`; auditoría de coherencia, 2026-11-24, I13, decisión del usuario), `replica.overdue`, `replica.credentials_rejected` y `replica.blobs_released`, a los **superadmins activos**; además (revisión del PR #23) `replica.target_disabled` (`Critical`, secretos ilegibles o relevo) y `replica.provider_behind`, y el aviso del sistema `system.maintenance_failed` con el trabajo `gc_holds_unavailable` (GC en modo seguro, §18.12). Sin aviso de éxito.

**Auditoría** (`ReplicationAuditActions`):

| Acción | Cuándo |
|---|---|
| `replication.replica.target.registered` / `.attached` / `.updated` / `.disabled` / `.enabled` / `.reconnected` / `.retired` / `.taken_over` | Gestión de Destinos S3 (`Details`: host del endpoint, contenedor, prefijo, perfil, Object Lock, `reauthenticated`; nunca credenciales) |
| `replication.replica.kit.issued` / `.confirmed` / `.regenerated` / `.confirm_failed` | Kit (solo la comprobación de 8 hex, nunca la clave) |
| `replication.replica.binding.added` / `.updated` / `.removed` / `.paused` / `.resumed` | Vínculos (raíz, modo, pauta, volcado) |
| `replication.replica.connection.tested` / `.blocked` | Test de conexión y bloqueos de la política (agregados) |
| `replication.replica.run.started` / `.finished` / `.cancelled` | Ejecuciones de réplica, de reconciliación y de borrado remoto (recuentos y peticiones) |
| `replication.replica.holds.released` | Retenciones liberadas (agregado por pasada) |
| `replication.replica.restore.requested` / `.finished` | Restauración de Nodos (con `asSuperadmin`; si lo es, también `storage.superadmin.access`) |
| `replication.replica.kit.checked` | «Comprobar mi kit» (resultado, sin el kit) |
| `replication.restore.completed` / `.failed` (E10) | Reconstrucción, con `source` |

**Panel de salud** (`GET /api/admin/health/replication`, aditivo): `replicas: [{targetId, name, host, state, accessMode, disabledReason?, kitConfirmed, objectLock: {mode, retainUntilMax?}, credentialsRejectedSince?, providerBehindSince?, lastReconciledAt?, reconcileRequired, holds: {count, bytes, capReachedSince?, releasedLast30Days: {count, bytes}}, bindings: [{bindingId, rootKind, spaceName?, state, lastRun?: {runId, state, endReason?, finishedAt, errorCount}, lastSuccessfulRunAt?, overdueSince?}], dumpStaleSince?}], gcHolds: {status: ok \| safe_mode, failingPasses}`. Sin rutas ni nombres de ficheros; el Espacio de la raíz sí (lo ve un superadmin).

### 18.21 Ajustes

**Ajustes de negocio** ([settings.md §16](settings.md#16-ampliaciones-de-e11)):

| Clave | Por defecto | Rango | Origen |
|---|---|---|---|
| `Replication:Replica:DefaultRemoteTrashDays` | 30 | 1–3650 | Decisión del usuario (30 días, configurable por Destino) |
| `Replication:Replica:BlobHoldDays` | 14 | 1–90 | Decisión del usuario (14 días); rango: propuesta local |
| `Replication:Replica:MaxHeldBytesPerTarget` | 20 GiB | 1 GiB–10 TiB | Propuesta local |
| `Replication:Replica:MaxHeldBlobsPerTarget` | 100 000 | 100–10 000 000 | Propuesta local |
| `Replication:Replica:DefaultBindingIntervalHours` | 24 | 1–168 | Decisión del usuario (diaria por defecto) |
| `Replication:Replica:DefaultVerifySampleObjects` / `DefaultVerifyDeepSampleObjects` | 100 / 5 | 0–10 000 / 0–100 | Propuesta local |
| `Replication:Replica:DefaultVerifyRotationDays` | 30 | 7–365 | Propuesta local (revisión del PR #23) |
| `Replication:Replica:S3PrivateAllowlist` | vacía | hasta 32 entradas CIDR con puertos | ADR-0044 (tipo de 0315) |

**Configuración** (sección `Replication:Replica`, **propuestas locales**): `MaxS3Targets` (10), `MaxBindingsPerTarget` (50), `PendingKitTimeout` (24 h), `MaxConcurrentReplicaRuns` (1), `LeaseTtl` (10 min), `LeaseHeartbeat` (60 s), `MultipartThreshold` (64 MiB), `ChunksPerPart` (16), `MaxConcurrentParts` (4), `MaxAttemptsPerRequest` (8), `BackoffMax` (5 min), `RetryAfterMax` (15 min), `ThrottleGiveUpAfter` (30 min), `RequestTimeout` (5 min por parte), `ProbeConnectionTimeout` (30 s), `ProbesPerMinute` (6), `MetadataSegmentMaxRecords` (50 000), `SnapshotEveryCommits` (20), `ReconcileEveryDays` (30), `ObjectLockRenewSlack` (7 días), `ComplianceMaxRetentionDays` (90), `HoldProviderFailureAlertAfter` (3 pasadas), `RetryBackoffBase` (15 min) y `RetryBackoffMax` (24 h) por vínculo, `KitChecksPerHour` (5), `PooledConnectionLifetime` (5 min), `MaxRestoreBytesPerJob` (200 GiB), `MaxRestoreItemsPerJob` (100 000), `MaxQueuedRestoreJobs` (5), `DeepVerifyMaxObjectBytes` (64 MiB).

### 18.22 Perfiles de proveedores (sin probar)

Decisión del usuario: adaptador genérico con perfiles **documentados sin probar**. Cada perfil solo rellena valores por defecto; el test de conexión (§18.9.1) dice lo que el contenedor admite de verdad. Datos de la documentación pública de cada proveedor, **a comprobar por el usuario** si lo usa; la guía `docs/setup/replica-s3.md` (la crea 0410) los amplía. Todos los perfiles usan `ChecksumMode = WhenRequired` salvo `Aws` (`WhenSupported`), configurable (§18.6).

| Perfil | Endpoint | Región | Direcciones | Object Lock | Notas |
|---|---|---|---|---|---|
| `Aws` | `https://s3.<región>.amazonaws.com` | La del contenedor | Host virtual | Sí, si el contenedor se creó con él | Sin probar |
| `BackblazeB2` | `https://s3.<región>.backblazeb2.com` | La de la cuenta | Host virtual o ruta | Sí, si el contenedor lo tiene activo | Sin probar |
| `Wasabi` | `https://s3.<región>.wasabisys.com` | La del contenedor | Ruta | Sí, si el contenedor lo tiene activo | Sin probar. Cobra un mínimo de almacenamiento por objeto (90 días según su política pública): una papelera remota más corta no ahorra coste; la PWA lo avisa |
| `CloudflareR2` | `https://<cuenta>.r2.cloudflarestorage.com` | `auto` | Ruta | No por la API de Object Lock de S3 (el test lo dirá) | Sin probar |
| `SeaweedFs` / `RustFs` | El del motor | `us-east-1` | Ruta | Según el motor (lo mide 0411); si no lo admite, Object Lock queda «no disponible en esta versión» (U2) | **Probado** el que elija S1 (a revisar con S1); el otro, informativo. Nunca el motor de Blobs del propio despliegue (§18.17) |
| `Generic` | El que se indique | La que se indique | Ruta por defecto | Lo dice el test | - |

### 18.23 Riesgos y casos límite

| Caso | Tratamiento | Dónde |
|---|---|---|
| `ReplicaState` que no coincide con el proveedor (objetos borrados a mano, otro cliente) | Reconciliación cada 30 días, bajo demanda, al conectar y al reconectar; `Missing` se vuelve a subir; desconocidos a `ReplicaStrayObject` | §18.15; 0424 |
| Estado perdido tras restaurar el servidor | Destinos `Disabled(server_restored)`; reconectar reconcilia y exige una Ejecución manual por vínculo con aviso de lo que irá a la papelera remota | §18.15, §18.16; 0426 |
| Dos servidores sobre la misma réplica (original vivo y reconstruido) | Relevo atómico: `registrationId` dentro de cada confirmación, `previousRegistrations` con `untilSeq` en el marcador, lectores que solo aceptan confirmaciones del registro vigente, `If-None-Match: *` en `c/` cuando el proveedor lo admite; `remote_taken_over` | §18.7, §18.15; 0417, 0425, 0444 |
| Tomar una réplica en la que otro servidor sigue escribiendo | Confirmación explícita (`remote_ahead_not_confirmed`); modo **solo lectura** para consultar, restaurar y hacer simulacros sin relevo; aviso en `restore-from-replica --dry-run` | §18.15, §18.16; 0425, 0426, 0430 |
| Proveedor «por detrás» del estado local | No se escribe, `ReconcileRequired` y aviso `replica.provider_behind` | §18.7; 0417, 0433 |
| Reglas de ciclo de vida que expiran objetos | El test de conexión las lee y rechaza las que expiran objetos bajo el prefijo; verificación rotatoria con `HEAD`; un 404 fuerza la reconciliación | §18.9.1, §18.14; 0410, 0423 |
| Dos Ejecuciones a la vez sobre un Destino | Arrendamiento en la base de datos con latido, índice único de Ejecución activa; `lease_lost` deja de escribir | §18.10, §18.14; 0416, 0422 |
| Subida multiparte cortada | `UploadId`, sal y partes en la base de datos; solo se reanudan Blobs, con la misma sal y releyendo el Blob entero para comprobar el hash; el resto se aborta; aborto de las huérfanas de más de 24 h y de las abiertas al dar de baja | §18.14; 0408, 0427 |
| SDK de AWS contra S3 compatibles (checksums por defecto, ETag que no es MD5) | `WHEN_REQUIRED` por defecto, configurable por perfil; `Content-MD5` o checksum donde la API lo exige; integridad por SHA-256 propio, nunca por ETag | §18.6; 0407, 0411 |
| Corte entre subir la confirmación y registrarla | `LIST` de `c/` al abrir la sesión; se aplica la confirmación pendiente | §18.10; 0417 |
| Proveedor que limita (429/503) | Espera exponencial con `Retry-After`, tope por petición y por Ejecución; `Interrupted(provider_throttled)` | §18.14; 0408, 0445 |
| Costes de `LIST`/`HEAD` | Estado en el servidor; ninguna petición de listado en una Ejecución normal salvo `c/`; reconciliación mensual; recuento de peticiones en el informe | §18.14; 0416, 0445 |
| Volcado incoherente con los Blobs replicados | Misma instantánea (E10); volcado cifrado a un temporal del staging y subido después, desacoplado de `pg_dump`; confirmación tras intentar todos los Blobs; `ReplicaDumpBlob` protege de la purga | §18.10, §18.11; 0419 |
| Rotación de credenciales | `PATCH` con prueba `replica_key` y test de conexión antes de guardar; probar las credenciales guardadas contra otro endpoint también pide la prueba | §18.8, §18.9; 0413 |
| Rotación de la clave maestra | No en sitio: Destino nuevo y baja del antiguo con borrado remoto | §18.8; 0438 |
| Clave maestra perdida | Con servidor: misma salida que la rotación. Sin servidor y sin kit: irrecuperable, documentado | §18.8; 0405, 0438 |
| Kit en logs, auditoría, volcado o avisos | Entrega única `no-store`; tabla excluida del volcado; test que busca la clave en logs y auditoría | §18.8; 0405, 0406, 0443 |
| Credenciales en el volcado | `ReplicationTargetSecret` excluida; Data Protection; test del catálogo | §18.8; 0406 |
| Robo de la base de datos entera, de su volumen o de un volcado ajeno | Anillo cifrado con el certificado de la instalación, fuera del volumen ([Q133](../research/04-handoff-especificador.md#preguntas-abiertas), ADR-0046): no da la clave ni las credenciales | §18.8, §18.24; 0450 |
| Robo del host entero con el disco sin cifrar | **Riesgo residual** (ADR-0046, punto 10): base de datos y certificado juntos; cifrado del disco del host (ADR-0014) | §18.24 |
| Certificado del anillo perdido o equivocado | El Host no arranca y nunca regenera en silencio; `keyring reset --lost-certificate` y reconexión de los Destinos con su kit | §18.8; 0448, 0449 |
| Anillo de Data Protection perdido o cambiado | `secrets_unreadable`: Destino deshabilitado, aviso `Critical`, reconexión; `SetApplicationName` fijo | §18.3, §18.8; 0422, 0405 |
| Superficies de E10 usadas con un Destino S3 | Solo `LocalDisk`: `404 target_not_found` y listados filtrados | §18.1; 0412, 0434 |
| Destino deshabilitado o retirado | Sin Ejecuciones ni retenciones; remoto intacto (o borrado a petición con prueba) | §18.15; 0427 |
| Object Lock frente a la papelera y la purga | `GOVERNANCE` por defecto y `COMPLIANCE` como opción avanzada con tope de 90 días; renovación de lo necesario para recuperar (CAS vivo, `m/` desde la última instantánea, último `d/`); `PurgeAfter` = máximo de papelera y retención; borrado por versión; baja con borrado que espera; reautenticación para activarlo o alargarlo | §18.11; 0409, 0418, 0427, 0413 |
| Object Lock que el motor local no admite | «No disponible en esta versión» hasta que la suite pase en verde; lectura por versión para recuperar la última que descifra | §18.11, §18.16; 0409, 0411 |
| Un vínculo enorme agota la retención del GC o el disco | Solo se retiene lo purgado **dentro del alcance del vínculo** (antepasados y modo), con topes por Destino y 14 días; subida de Blobs en flujo; volcado contado en el staging; inventario borrado al terminar | §18.12; 0415, 0420 |
| GC sin poder consultar las retenciones | Modo seguro (no borra) y, tras 3 pasadas seguidas, aviso del sistema y panel de salud | §18.12; 0420, 0432, 0433 |
| Retención que caduca sin subirse | Liberada con `ReplicaBlobsReleased`, aviso y panel de salud | §18.12; 0420, 0433 |
| Ventana horaria corta para una subida grande | Cada Ejecución avanza; lo subido queda `Live`; `window_closed` sin aviso; el atraso avisa si no se completa | §18.13; 0421 |
| Un vínculo que falla siempre acapara el trabajador | Espera exponencial por vínculo tras un fallo; el siguiente vínculo se elige por la antigüedad de su pauta vencida | §18.13; 0421 |
| Backups degradados por la réplica | `IExportThrottle` único de la instancia con bajada si hay backups subiendo; límite de subida por Destino | §18.13; 0421 |
| Endpoint hacia la red de casa o los servicios del despliegue (SSRF) | Política de ADR-0038 con lista permitida propia; servicios del despliegue nunca; DNS por conexión | §18.17; 0402, 0443 |
| Proveedor que cambia o cambia de sitio objetos | AEAD con el nombre del objeto como dato autenticado, número de trozos autenticado, datos sobrantes rechazados y hash comprobado al descifrar | §18.8; 0403, 0444 |
| Proveedor que ve qué ficheros tenemos | Nombres HMAC, manifiesto cifrado. **Riesgo residual aceptado** (U6): por el tamaño exacto puede confirmar con alta probabilidad un fichero conocido, y ve la deduplicación; sin relleno | §18.8; 0403 |
| `server_restored` de E10 sobre los Destinos S3 | Mismos efectos que tras restaurar desde la réplica | §18.16; 0426 |
| Restaurar Nodos con la cuota llena | Comprobación previa y parada al primer `QuotaExceeded` | §18.16; 0429 |
| Usuario que restaura lo que no puede leer (*confused deputy*) | `restore` + `read` sobre el Nodo (o su antepasado existente, sin ACE propia en la cadena purgada); reautorización por lote; contenido siempre descargado de la réplica, nunca reutilizado por hash | §18.16; 0428, 0429, 0444 |
| Blob restaurado corrupto o manipulado | AEAD más comprobación del hash en flujo que falla antes de confirmar; última versión que descifra si hay versionado | §18.16; 0429, 0444 |
| Fichero nuevo purgado antes de replicarse | Retenido con su nombre y antepasados del evento y subido bajo su antepasado más cercano en la réplica | §18.12; 0415, 0420 |
| Reloj del servidor desfasado | `clock_skew` en el test y en la Ejecución | §18.9.1; 0410 |

### 18.24 Seguridad

| Amenaza | Mitigación |
|---|---|
| Proveedor curioso o comprometido | Cifrado obligatorio de contenido, nombres, rutas y metadatos; nombres de Blob con HMAC. Ve número, tamaño exacto y fechas de los objetos y la deduplicación: con un fichero conocido de tamaño poco común, puede confirmar con alta probabilidad que está (riesgo residual aceptado, U6) |
| Robo del volcado | No da la clave ni las credenciales: el anillo de Data Protection no viaja |
| Robo de la base de datos entera, de su volumen o de un volcado ajeno | **No** da la clave ni las credenciales: el anillo de Data Protection está cifrado con un certificado de la instalación montado como secreto fuera del volumen de PostgreSQL ([Q133](../research/04-handoff-especificador.md#preguntas-abiertas), resuelta; [ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md); prueba en 0450). Corrige el riesgo que ADR-0043 (punto 5) dejaba documentado como provisional |
| Robo del host entero | Con el disco **sin cifrar**, **sí** da la clave y las credenciales, porque la base de datos y el certificado están en el mismo disco (riesgo residual, ADR-0046, punto 10). Mitigación de despliegue: cifrado del disco del host (LUKS, ADR-0014) |
| Sesión `Pwa` robada del superadmin | Reautenticación `replica_key` para crear Destinos, ver el kit, cambiar la conexión, reconectar y borrar lo remoto; `export_dump` para el volcado |
| Credenciales del proveedor robadas | Con Object Lock `COMPLIANCE`, nada se destruye antes de la papelera remota; con `GOVERNANCE`, tampoco si las credenciales no tienen el permiso de saltarse la retención (la guía lo pide); sin Object Lock, el atacante puede borrar la réplica (el servidor sigue teniendo los datos) |
| Usuario que intenta restaurar sin permiso | Regla de §18.16 con la regla del `404`, reautorización por lote y contenido siempre desde la réplica |
| IA que exfiltra | MCP solo lanza y configura vínculos de raíces en su alcance hacia Destinos ya creados con clave que la IA no conoce; nunca crea Destinos ni ve credenciales |
| SSRF por el endpoint | §18.17 |
| Réplica manipulada que intenta romper la restauración | Marcador y manifiesto con tamaños acotados y JSON estricto; AEAD; nombres validados al restaurar; rutas solo dentro del destino |
| Servidor relevado que sigue escribiendo | Relevo atómico (§18.7): sus confirmaciones posteriores al relevo se ignoran y, con escrituras condicionales, no puede ocupar un número ya usado |

### 18.25 Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Issues |
|---|---|---|
| Dominio | Estados del Destino S3 y del vínculo, reglas de §18.4, pauta, espera tras fallos y atraso con reloj falso, papelera remota con Object Lock (modos y tope), retenciones por vínculo con topes | 0399, 0418, 0420, 0421 |
| Cifrado | Vectores conocidos de la disposición byte a byte, ida y vuelta de 0 B a varios GiB en flujo, trozo alterado, reordenado, truncado, sobrante o de otro objeto, tamaño de trozo no admitido, clave errónea, reanudación desde un trozo, nombres HMAC estables | 0403 |
| Contrato | `ReplicationTargetContract` (ampliada con `Readback` y lectura por versión) y la suite S3 contra el motor local de S1 con Testcontainers, con checksums y escrituras condicionales; lo que el motor no admita (Object Lock) se omite con `Skip` explícito y motivo, y queda «no disponible» | 0401, 0411 |
| Aplicación | Permisos (superadmin Pwa, admin, user, Token, OAuthClient, Device), reautenticaciones, kit con el alta y confirmación, `ManualRunRequired`, relevo, solo lectura, superficies de E10 solo `LocalDisk` | 0405, 0412, 0413, 0414, 0425, 0426, 0434 |
| Integración | Motor de réplica con PostgreSQL y el motor S3 local: incremental, papelera, volcado, retenciones y GC, reconciliación, conectar, baja con borrado; fallos inyectados (429, 503, cortes, credenciales) con un manejador HTTP de prueba | 0416–0427, 0445 |
| Restauración | Permisos de usuario (`restore` + `read`, Nodos purgados), contenido siempre desde la réplica, cuota y conflictos; reconstrucción completa desde la réplica, cortada y reanudada, con versiones | 0428, 0429, 0430, 0431 |
| Seguridad | Secretos fuera de logs, auditoría y volcado; SSRF del endpoint (0443). Objetos manipulados, carrera del relevo, matriz de permisos de toda la API con las superficies de E10 (0444) | 0443, 0444 |
| PWA | Playwright: alta con test de conexión, kit y confirmación, vínculos, ejecutar ahora, restaurar, panel de salud | 0446 |
| Arquitectura | Solo `Adapters.Replication.S3` referencia el SDK de AWS en Replication; `DeviceCloud.OutboundHttp` sin módulos; `IStorageIngestion` permitido a Replication | 0400, 0402 |

### 18.26 Preguntas abiertas y dependencias

| Pregunta | Efecto en E11 |
|---|---|
| [Q129](../research/04-handoff-especificador.md#preguntas-abiertas) | **Resuelta** (PR #23): `QRCoder` (MIT, SVG) aprobado; licencia y versión se comprueban al fijarla (0405) |
| [Q130](../research/04-handoff-especificador.md#preguntas-abiertas) | **Resuelta** (PR #23): solo `https` (0402, 0412) |
| [Q131](../research/04-handoff-especificador.md#preguntas-abiertas) | **Resuelta** (PR #23): discrepancia registrada; la decisión 6 del usuario manda, solo el superadmin configura la réplica; nota en el glosario (0412, 0414) |
| [Q132](../research/04-handoff-especificador.md#preguntas-abiertas) | **Resuelta** (PR #23, U3; cambia lo aplicado): restaura quien tenga `restore` + `read`; Nodos purgados con la regla conservadora de §18.16; contenido siempre desde la réplica (0428, 0429, 0440) |
| [Q133](../research/04-handoff-especificador.md#preguntas-abiertas) | **Resuelta** (2026-11-23, decisión del usuario; cambia lo aplicado): el anillo se cifra en reposo con un certificado de la instalación ([ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md)). Se corrigieron §18.8 y §18.24 y se ajustaron 0405 y 0443; issues nuevos 0449 (certificado perdido) y 0450 (robo de la base de datos y exclusión del certificado) |

**Spike S1** (0001, 0002, pendientes): la suite S3 (0411) corre contra el motor que elija 0002; mientras no haya decisión, se puede desarrollar contra cualquiera de los dos perfiles del compose, pero 0411 (y 0445, que la reutiliza) no se cierra hasta que 0002 decida. El resto de E11 no depende de S1 más que a través de 0001 (proyecto `tests/Contracts`, ya pedido por E10). Del spike S4, solo 0007, a través de la detección de discos de E10 (0360), de la que depende el inventario (0362). E11 depende de E10 (puerto, motor, volcado, reconstrucción) y de E9 (política de destinos salientes, avisos).
