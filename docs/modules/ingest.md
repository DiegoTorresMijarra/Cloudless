# Módulo Ingest

Épica: **E4 Ingesta y protocolo de backup** · ADRs: [0002](../adr/0002-monolito-modular-hexagonal.md), [0004](../adr/0004-versionado-en-dominio-cas.md), [0005](../adr/0005-motor-s3-puerto-blobstore.md), [0006](../adr/0006-persistencia-metadatos-postgresql.md), [0012](../adr/0012-protocolo-subida-tus.md), [0013](../adr/0013-motor-backup-incremental.md), [0017](../adr/0017-estrategia-testing.md), [0018](../adr/0018-exposicion-red.md) · Issues: [04-ingesta-backup](../../issues/README.md#e4-ingesta-y-protocolo-de-backup-04-ingesta-backup) · Documentos hermanos: [backup.md](backup.md) (Jobs, Ejecuciones y plan) y [protocolo-backup.md](protocolo-backup.md) (contrato con los agentes)

> Este documento es el contrato del módulo Ingest para la épica E4. Las cifras marcadas como **propuesta local** son a revisar con el spike S3 (issue 0132). Las decisiones que no salen de los ADRs ni de las decisiones del usuario están marcadas como **(decisión local)** y se listan en el PR.

## 1. Responsabilidad y límites

**Ingest** recibe los bytes de un fichero y los convierte en una Versión. Gestiona:
- Las **subidas** (`Upload`): una por entrada `upload` del plan, autorizada por Backup mediante un `UploadGrant` con la ruta, el hash, el tamaño y el `mtime` ya validados.
- El endpoint **tus** en `/uploads` (ADR-0012): creación, transferencia por trozos, reanudación, caducidad y terminación.
- El **staging** en disco local detrás del puerto `IUploadStagingStore`.
- La **verificación del hash**: al completar la subida, el servidor recalcula el SHA-256 y lo compara con el autorizado.
- El **alta de la Versión**: Blob con `StoreBlobAsync` y Versión con `CommitVersionAsync` de Storage, consumiendo la reserva de cuota de la Ejecución.
- Los **límites** de tamaño, trozo, concurrencia y staging, y la limpieza de subidas caducadas y de staging huérfano.

**No** hace (y dónde se hace):

| Fuera de Ingest | Dónde |
|---|---|
| Jobs, Ejecuciones, manifiestos, clasificación, reserva de cuota y su liberación, borrados | Backup ([backup.md](backup.md)). Ingest **no conoce los Jobs**: recibe una entrada de manifiesto autorizada (`UploadGrant`) y trata el identificador de la Ejecución como una clave opaca de correlación (`CorrelationId`) |
| Árbol, Blobs, Versiones, cuotas y GC | Storage, E2 (`IStorageIngestion`) |
| Credencial y estado del Dispositivo | Identity, E1 |
| Cliente tus de los agentes | E6 (`DeviceCloud.Client`) y E7 (plugin Kotlin). E4 solo incluye un cliente tus **de pruebas** (issue 0115) |
| Subidas desde la PWA (arrastrar ficheros al explorador) | Fuera de E4. Si E5 las necesita, reutilizará este módulo con otro tipo de concesión. **Especificado en E5**: subida interactiva, §12 ([ADR-0028](../adr/0028-subida-interactiva-desde-la-pwa-por-tus.md)) |

### Términos del módulo

| Término | Definición |
|---|---|
| **Subida** (*Upload*) | Transferencia de los bytes de una entrada `upload` de un plan, identificada por un `uploadId` aleatorio. Tiene a lo sumo un recurso tus vivo a la vez |
| **Concesión de subida** (*UploadGrant*) | Lo que Backup entrega a Ingest al clasificar una entrada: Dispositivo, usuario, `DeviceRoot`, ruta, nombre, hash, tamaño, `mtime`, reserva de cuota y su parte. Es la única fuente de esos datos: los metadatos tus solo se comparan con ella |
| **Recurso tus** | La URL `/uploads/{tusId}` que devuelve la creación tus. Distinta del `uploadId`; caduca por inactividad |
| **Staging** | Fichero temporal en disco local con los bytes recibidos de un recurso tus, hasta que se verifica y se guarda el Blob |
| **Finalización** | Verificación del hash, alta del Blob y alta de la Versión de una subida completa |

## 2. Modelo de datos

Esquema PostgreSQL `ingest` (ADR-0006, migraciones propias). Fechas en UTC; identificadores de Dispositivo, usuario, Nodo y reserva sin clave foránea entre esquemas (mismo criterio que el resto).

### 2.1 Tablas

```
Upload(UploadId PK, DeviceId, UserId, CorrelationId, GrantKey,
       BaseNodeId, RelativeDirectory, FileName, NodePath, Sha256, Size, SourceMTime,
       QuotaReservationId?, ReservedShareBytes,
       State{Waiting|Ready|Receiving|Received|Finalizing|PendingRetry|Committed|HashMismatch|Failed|Cancelled},
       TusResourceId?, Offset, StagingKey?, ResourceCreatedAt?, LastActivityAt,
       FinalizeLeaseUntil?, FinalizeToken?, CancelRequested, CancelReason?,
       Result?{Created|Unchanged|Superseded}, VersionId?, NodeId?, FailureCode?,
       CreatedAt, FinishedAt?, RowVersion)
     -- único (CorrelationId, GrantKey): el registro es idempotente
     -- único TusResourceId (índice parcial, no nulo)
     -- índices: (DeviceId, State), (CorrelationId, State), (State, LastActivityAt)

IngestMaintenanceRun(Id, Kind{ExpireUploads|CleanStaging}, StartedAt, FinishedAt?, Status, Stats jsonb)
```

- `UploadId`: 128 bits aleatorios de `RandomNumberGenerator`, en base64url (22 caracteres). **No** es un `uuid` v7, porque un identificador ordenado por tiempo es más fácil de adivinar **(decisión local)**.
- `TusResourceId`: otros 128 bits aleatorios; es la parte final de la URL del recurso tus.
- `NodePath` = `<Origen>/<ruta relativa>`, la ruta que el agente declara en los metadatos tus (comprobación, §6.2).
- `Sha256` en hexadecimal en minúsculas (como en las fachadas de Storage); el protocolo lo transporta como `sha256:<hex>`.
- Ingest no guarda ningún dato del Job.

### 2.2 Estados de una subida

| Estado | Significado | Terminal |
|---|---|---|
| `Waiting` | Registrada al clasificar; el plan aún no está cerrado. No admite bytes (`409 upload_not_ready`) | No |
| `Ready` | Activada por Backup; admite crear un recurso tus | No |
| `Receiving` | Hay un recurso tus vivo recibiendo bytes | No |
| `Received` | El recurso recibió `Size` bytes; falta finalizar | No |
| `Finalizing` | Un proceso tiene el *lease* de la finalización | No |
| `PendingRetry` | La finalización falló por una causa transitoria (`blob_unavailable`, `storage_busy`); el staging se conserva | No |
| `Committed` | Versión creada (o `Unchanged`/`Superseded`); staging borrado | Sí |
| `HashMismatch` | El SHA-256 recalculado no coincide; staging borrado (tus 460) | Sí |
| `Failed` | Error no transitorio al confirmar (`quota_exceeded`, `name_conflict`, `node_in_trash`, `denied`, `size_mismatch`, `finalize_timeout`) | Sí |
| `Cancelled` | Backup la canceló (Ejecución terminada) o el Dispositivo dejó de estar activo | Sí |

Transiciones, siempre con la fila bloqueada (`FOR UPDATE`) y en transacciones cortas (§6.6):
- `Waiting` → `Ready` (`ActivateAsync`); `Ready` → `Receiving` (creación tus); `Receiving` → `Ready` (terminación tus o caducidad del recurso por inactividad, con el staging borrado: el agente puede crear otro recurso con el mismo `uploadId`).
- `Receiving` → `Received` (último `PATCH`) → `Finalizing` → `Committed` | `HashMismatch` | `Failed` | `PendingRetry`; `PendingRetry` → `Finalizing` (reintento).
- Cualquier estado no terminal → `Cancelled`. Si está en `Finalizing`, se marca `CancelRequested` y la finalización lo comprueba antes de crear la Versión (§6.4).

## 3. Puertos

### 3.1 Puertos de salida (en `DeviceCloud.Ingest.Application`)

```csharp
public interface IUploadRepository
{
    Task<Upload?> GetAsync(UploadId id, CancellationToken ct);
    Task<Upload?> LockAsync(UploadId id, CancellationToken ct);                    // SELECT … FOR UPDATE
    Task<Upload?> LockByTusResourceAsync(TusResourceId id, CancellationToken ct);
    Task<IReadOnlyList<Upload>> AddManyAsync(IReadOnlyList<Upload> uploads, CancellationToken ct);   // idempotente por (CorrelationId, GrantKey)
    Task UpdateAsync(Upload upload, CancellationToken ct);
    // Waiting -> Ready y fija QuotaReservationId en la misma transacción (B1)
    Task<int> ActivateAsync(CorrelationId correlation, QuotaReservationId reservation, DateTimeOffset now, CancellationToken ct);
    Task<long> SumOutstandingStagingBytesAsync(CancellationToken ct);              // Σ (Size − Offset) de las subidas abiertas (N11)
    Task<OpenUploadCounts> CountOpenByKindAsync(CancellationToken ct);              // 0150: subidas abiertas por clase (§12.11)
    Task<IReadOnlyList<Upload>> ListNonTerminalAsync(CorrelationId correlation, CancellationToken ct);
    Task<DeviceUploadUsage> GetDeviceUsageAsync(DeviceId device, CancellationToken ct);  // recursos abiertos y bytes en staging
    Task<DateTimeOffset?> GetLastActivityAsync(CorrelationId correlation, CancellationToken ct);
    IAsyncEnumerable<Upload> ListInactiveAsync(DateTimeOffset lastActivityBefore, CancellationToken ct);   // Receiving, Received, PendingRetry
    IAsyncEnumerable<Upload> ListStalledFinalizationsAsync(DateTimeOffset leaseBefore, CancellationToken ct);
    Task<bool> IsStagingKeyLiveAsync(StagingKey key, CancellationToken ct);
}

// Staging en disco local. Un fichero por recurso tus. Suite de contrato en tests/Contracts (§10).
public interface IUploadStagingStore
{
    Task CreateAsync(StagingKey key, CancellationToken ct);                         // fichero vacío; idempotente
    Task<long> GetLengthAsync(StagingKey key, CancellationToken ct);                // StagingNotFoundException si no existe
    // Escribe a partir de expectedOffset (si la longitud real no coincide: StagingOffsetMismatchException) hasta maxBytes;
    // hace fsync antes de volver; si se cancela a mitad, conserva lo escrito y lo refleja la longitud. Devuelve la longitud nueva.
    Task<long> AppendAsync(StagingKey key, long expectedOffset, Stream data, long maxBytes, CancellationToken ct);
    Task<Stream> OpenReadAsync(StagingKey key, CancellationToken ct);
    Task DeleteAsync(StagingKey key, CancellationToken ct);                         // idempotente
    IAsyncEnumerable<StagingEntryInfo> ListAsync(CancellationToken ct);             // clave, longitud, última escritura
    Task<long> GetAvailableBytesAsync(CancellationToken ct);                         // espacio libre del volumen
    Task<StagingCapacity> GetCapacityAsync(CancellationToken ct);                   // 0150: tamaño y libre del volumen (§12.11)
}

// Subidas simultáneas por Dispositivo (PATCH en curso). En memoria: el servidor es un único proceso (ADR-0002).
public interface IUploadConcurrencyGate
{
    IDisposable? TryEnter(Guid deviceId, int max);                                   // null si ya hay max en curso
}

public interface IIngestUnitOfWork { Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct); }
public interface IIngestMaintenanceLock { Task<IAsyncDisposable?> TryAcquireAsync(IngestMaintenanceKind kind, CancellationToken ct); }
public interface IIngestSettings { IngestSettingsSnapshot Current { get; } }                       // §8
public interface IIngestEventPublisher { Task PublishAsync(IIngestEvent @event, CancellationToken ct); }
```

Además: `TimeProvider`. El SHA-256 se calcula con `System.Security.Cryptography.SHA256` en `Ingest.Application` (biblioteca base, sin puerto) **(decisión local)**.

### 3.2 Fachadas públicas (`DeviceCloud.Ingest.Contracts`)

```csharp
// Para Backup (E4): registrar, activar y cancelar las subidas que autoriza un plan.
public interface IIngestUploads
{
    // Idempotente por (CorrelationId, GrantKey): un reintento devuelve el mismo UploadId.
    Task<IReadOnlyList<RegisteredUpload>> RegisterAsync(IReadOnlyList<UploadGrant> grants, bool ready, CancellationToken ct);
    // Waiting -> Ready y fija la reserva de cuota en todas, en una transacción; idempotente (revisión del PR #9, B1).
    // La reserva es opcional (decisión del PM, 0114): un plan solo con ficheros vacíos no reserva nada; sin reserva las subidas pasan a Ready sin reserva fijada.
    Task<int> ActivateAsync(Guid correlationId, Guid? quotaReservationId, CancellationToken ct);
    Task<int> CancelAsync(Guid correlationId, string reason, CancellationToken ct);              // todas las no terminales
    Task<int> CancelUploadsAsync(IReadOnlyCollection<string> uploadIds, string reason, CancellationToken ct);
}

// Un UploadId por concesión, en el orden de la llamada.
public sealed record RegisteredUpload(string GrantKey, string UploadId);

// Estado de una subida para Backup. State es el nombre del estado de Ingest (Contracts no referencia Domain).
public sealed record UploadStatus(
    string UploadId, Guid CorrelationId, string GrantKey, string State, long Offset, long Size,
    string? Result, Guid? VersionId, Guid? NodeId, string? FailureCode, string? CancelReason, bool CancelRequested);

public sealed record UploadGrant(
    string GrantKey,                 // EntryId de Backup (+ intento, en un replan)
    Guid CorrelationId,              // RunId de Backup, opaco para Ingest
    Guid DeviceId, Guid UserId,
    Guid BaseNodeId,                 // DeviceRoot del Job
    string RelativeDirectory,        // "<Origen>/<carpetas>" ya validado
    string FileName,
    string NodePath,                 // "<Origen>/<ruta relativa>" (comprobación de metadatos)
    string Sha256, long Size, DateTimeOffset SourceMTime,
    Guid? QuotaReservationId, long ReservedShareBytes);

// Para Backup: estado de las subidas (reconciliación y replan).
public interface IIngestQueries
{
    Task<UploadStatus?> GetAsync(string uploadId, CancellationToken ct);
    Task<IReadOnlyList<UploadStatus>> GetManyAsync(IReadOnlyCollection<string> uploadIds, CancellationToken ct);
    Task<DateTimeOffset?> GetLastActivityAsync(Guid correlationId, CancellationToken ct);
}

public interface IIngestEventHandler<in TEvent> where TEvent : IIngestEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}
```

Nota (0114): `RegisterAsync(..., ready: true)` ya no exige reserva en cada concesión; una subida de 0 bytes (sin reserva) se registra `Ready` sin `QuotaReservationId`, y su alta posterior (0116) no consume reserva. Regla: una subida `Ready` sin reserva solo es válida si `Size == 0`; registrar `ready` sin reserva con `Size > 0`, o activar sin reserva una subida de más de 0 bytes, es un error de programación (`ArgumentException`, no deja nada `Ready`). Con subidas que sí tienen tamaño, Backup pasa siempre la reserva de la Ejecución.

Implementación (0107): cada llamada es una transacción corta del `IIngestUnitOfWork` (reintento en 40P01/40001; agotado, `IngestBusyException`, sin código público: la traducen los puntos de entrada). El registro inserta bajo un punto de guardado; si otra transacción registró antes la misma `(CorrelationId, GrantKey)`, gana la fila existente. `ActivateAsync` bloquea las filas de la correlación en orden de `UploadId` y no deja ninguna `Ready` si falla a mitad (B1). `CancelAsync`/`CancelUploadsAsync` bloquean en orden de `UploadId`, devuelven las canceladas más las marcadas `CancelRequested` (`Finalizing`) y borran el staging **después** de la transacción. Los `IngestConcurrencyException` (`RowVersion` = `xmin`) e `IngestUniqueViolationException` tampoco llevan código. El gancho `IIngestLockHook` (puntos `upload`, `insert`, `activate-row` y, desde 0115, `admission`) existe solo para forzar carreras en los tests.

Más las constantes `IngestAuditActions` (§7.4) y los eventos de §7.3. `Ingest.Application` referencia solo `Identity.Contracts`, `Storage.Contracts` y `Audit.Contracts`; **nunca** `Backup.Contracts` (test de arquitectura en 0107).

Implementación del endpoint tus (0115): `IUploadRepository.LockStagingAdmissionAsync` toma `pg_advisory_xact_lock(hashtextextended('ingest:staging-admission', 0))` (punto `admission`) y serializa la admisión global de §6.2. `DeviceCloud.Ingest.Application.Tus.ITusUploads` expone al adaptador `DeviceCloud.Upload` los casos `CreateResource`, `AppendChunk`, `GetResourceOffset` y `TerminateResource` más `RecordDeviceSessionDeniedAsync` (`ingest.access.denied` para quien no es una Sesión `Device`); devuelven `TusOutcome<T>` con un `TusFailure(Code?, Status, Field?, ResourceId?, RetryAfterSeconds?)` (`Code` nulo = el `409` simple de tus por un offset distinto). `IUploadConcurrencyGate` (en memoria, singleton) limita a `MaxConcurrentPatchesPerDevice` los PATCH simultáneos de un Device. `DeviceCloud.Upload` monta `tusdotnet` 2.13 (`UseTusUploads`, después del filtro de versión): un middleware previo autentica la Sesión `Device`, aplica el límite y la puerta de PATCH y escribe el Problem JSON (`code`, `field`) más la cabecera `Upload-Error`; `IngestBusyException` sale como `503 storage_busy` con `Retry-After`. El almacén solo implementa creación, terminación y expiración, de modo que tusdotnet no anuncia `concatenation` ni `checksum`; la caducidad por inactividad la barre 0124. Con `Retry-After: 30` en `staging_full`. Códigos añadidos: `403 device_session_required`, `404 upload_not_found`, `409 upload_finalizing`, `400 upload_metadata_missing`, `400 upload_metadata_mismatch` (con `field`), `400 upload_length_mismatch`, `503 storage_busy`. `UsePipelinesIfAvailable = false`: con tuberías tusdotnet 2.13 pierde los primeros 4 KiB del cuerpo en `creation-with-upload`. El hueco de finalización (0116) es `TusRequestContext.CompletedUploadId`, que el middleware puede leer tras `next()`.

### 3.3 Fachadas de otros módulos que usa Ingest

| Fachada | Módulo | Uso | Quién la crea |
|---|---|---|---|
| `CurrentPrincipal` | Identity | Principal de la petición tus (Sesión `Device`) | E1 (0022) |
| `IIdentityQueries.GetDeviceSummaryAsync` | Identity | Estado del Dispositivo antes de crear la Versión (§6.4) | E2 (0048) |
| `IStorageIngestion` | Storage | `StoreBlobAsync`, `EnsureFolderPathAsync`, `CommitVersionAsync` con reserva, `ExtendQuotaReservationAsync` | E2 (0052, 0055); ampliada en E4 (0101) |
| `IAuditLog` | Audit | §7.4 | E1 (0020), E3 (0089) |

## 4. Adaptadores previstos

| Adaptador | Proyecto | Puerto | Notas |
|---|---|---|---|
| Persistencia EF Core + PostgreSQL | `DeviceCloud.Ingest.Infrastructure` | `IUploadRepository`, `IIngestUnitOfWork`, `IIngestMaintenanceLock` | `IngestDbContext`, esquema `ingest` |
| **Staging en disco local** | `DeviceCloud.Ingest.Infrastructure` | `IUploadStagingStore` | Directorio `Ingest:Staging:RootPath` (`/data/staging` en el contenedor, volumen propio; si comparte volumen con el almacén `FileSystem` de Blobs, la reserva de staging no cuenta lo que escriben los Blobs y solo queda la comprobación de espacio libre de cada `PATCH`, backup.md §6.13 C12); nombre de fichero = `StagingKey` (aleatorio, sin datos del usuario); `FileStream` con `FileOptions.WriteThrough` o `Flush(true)`; espacio libre con `DriveInfo` **(decisión local)**. Pasa la suite de contrato (§10) |
| Puerta de concurrencia | `DeviceCloud.Ingest.Infrastructure` | `IUploadConcurrencyGate` | `ConcurrentDictionary<Guid, SemaphoreSlim>` |
| **tus** | `DeviceCloud.Upload` | casos de uso | `tusdotnet` (la biblioteca que nombra ADR-0012 y que usa el spike 0005) con un almacén propio que implementa sus interfaces de almacén, creación, caducidad y terminación sobre los casos de uso de Ingest; nunca escribe en disco por su cuenta. Versión fijada en `Directory.Packages.props`. Pasa la suite de contrato del protocolo tus (§10) |
| API REST de las subidas | `DeviceCloud.Api` | casos de uso | `GET /api/uploads/{uploadId}`, `POST /api/uploads/{uploadId}/finalize` (§7.2) |
| Publicador de eventos | `DeviceCloud.Ingest.Infrastructure` | `IIngestEventPublisher` | Tras el commit, sin outbox (Q36) |
| Trabajos periódicos | `DeviceCloud.Jobs` | casos de uso | Caducidad de subidas y limpieza de staging (§6.7) |
| Ajustes | `DeviceCloud.Ingest.Infrastructure` | `IIngestSettings` | `IOptionsMonitor` validado al arrancar (sección `Ingest`) |

**Staging en S3 multipart** (opción de ADR-0012 «si el spike lo aconseja»): fuera de E4. Si S3 lo aconseja, sería otro adaptador de `IUploadStagingStore` que pase la misma suite.

## 5. Casos de uso

Desde E5, las subidas interactivas siguen las reglas de §12 en lugar de este párrafo. Para las de backup: todos exigen una Sesión `Device` (`403 device_session_required` para cualquier otro principal, auditado) y que la subida sea de ese Dispositivo (`404 upload_not_found` si no, sin revelar si existe; auditado como `ingest.access.denied`, agregado) **(decisión local)**, salvo las fachadas y los trabajos, que son de sistema.

| Caso de uso | Entrada | Salida | Errores | Permiso |
|---|---|---|---|---|
| `RegisterUploads` | `UploadGrant[]`, `ready` | `uploadId` por concesión | - | Sistema (Backup) |
| `ActivateUploads` / `CancelUploads` | `correlationId` o `uploadIds`, motivo | número de subidas | - | Sistema (Backup) |
| `CreateUploadResource` (tus `POST`) | `Upload-Length`, `Upload-Metadata` (`uploadId`, `runId`, `nodePath`, `sha256`, `size`, `mtime`), cuerpo opcional (*creation-with-upload*) | `201 Location: /uploads/{tusId}`, `Upload-Expires` | `400 upload_metadata_missing`, `400 upload_metadata_mismatch`, `400 upload_length_mismatch`, `404 upload_not_found`, `409 upload_not_ready`, `409 upload_in_progress` (con `Location` del recurso vivo), `410 upload_gone`, `413 file_too_large`, `413 patch_too_large` (cuerpo de más de `MaxPatchBytes`; si no lo declaraba `Content-Length`, el recurso queda creado, conserva `MaxPatchBytes` y la respuesta trae su `Location`), `429 too_many_open_uploads`, `429 device_staging_limit`, `503 staging_full` | Sesión `Device` propietaria |
| `AppendChunk` (tus `PATCH`) | `Upload-Offset`, cuerpo (≤ `MaxPatchBytes`) | `204 Upload-Offset`; en el último, la finalización (§6.4) | `404`, `409` (offset distinto, tus), `410 upload_gone`, `413 patch_too_large`, `429 too_many_uploads` (`Retry-After`), `503 staging_full`, `460 hash_mismatch` y los de la finalización | Igual |
| `GetResourceOffset` (tus `HEAD`) | - | `Upload-Offset`, `Upload-Length`, `Upload-Expires` | `404`, `410` | Igual |
| `TerminateResource` (tus `DELETE`) | - | `204`; la subida vuelve a `Ready` y se borra el staging | `404`, `409 upload_finalizing` | Igual |
| `GetUploadStatus` | `uploadId` | estado, `offset`, resultado o código de error | `404 upload_not_found` | Igual |
| `RetryFinalize` | `uploadId` | resultado (idempotente) | `404`, `409 upload_not_received`, `202` si otro proceso la está finalizando | Igual |
| `ExpireInactiveUploads`, `CleanStaging` | - | estadísticas | - | Sistema (trabajos) |

## 6. Flujos

### 6.1 Registro y activación (desde Backup)
1. Al clasificar un lote, Backup llama a `RegisterAsync(grants, ready: false)`: se insertan las subidas en `Waiting`. Es idempotente por (`CorrelationId`, `GrantKey`): si la petición de Backup se repite, devuelve los mismos `uploadId`.
2. Al terminar la fase de enlaces, `ActivateAsync(runId, quotaReservationId)` fija la reserva de cuota en todas las subidas `Waiting` de la Ejecución y las pasa a `Ready`, en **una sola transacción**: ninguna subida queda `Ready` sin la reserva (revisión del PR #9, B1). Un `replan` o una conversión de `link` a `upload` registra directamente en `Ready` con la reserva en la concesión.
3. Al terminar la Ejecución, `CancelAsync(runId, motivo)` cancela todas las no terminales y borra su staging.
4. Las subidas `Waiting` o `Ready` que nadie usa caducan a los `UploadGrantMaxAge` (7 días, **propuesta local**, N8) aunque Backup no las cancele (§6.7).

### 6.2 Creación del recurso tus
Decisión del usuario: la creación lleva el `uploadId` de la entrada; el servidor toma la ruta, el hash, el tamaño y el `mtime` de la entrada autorizada y rechaza metadatos que no coincidan. Los metadatos de ADR-0012 se conservan solo como comprobación.
1. `POST /uploads` con `Tus-Resumable: 1.0.0`, `DeviceCloud-Protocol: 1`, `Upload-Length` y `Upload-Metadata` con `uploadId`, `runId`, `nodePath`, `sha256`, `size` y `mtime` (base64, formato tus). **Los seis son obligatorios** (`400 upload_metadata_missing`), para que un agente que se equivoque de entrada falle aquí y no tras subir 10 GiB (decisión del usuario en [Q79](../research/05-preguntas-resueltas.md#q79), resuelta).
2. Bloquea la subida y comprueba: que existe y es del Dispositivo (`404`); el estado (una subida `Receiving` cuyo recurso ya caducó por inactividad y que el barrido aún no ha tratado vuelve primero a `Ready`, en la misma transacción, y sigue como tal, I17; `Waiting` → `409 upload_not_ready`; `Receiving` → `409 upload_in_progress` con la `Location` del recurso vivo, para que el agente reanude; terminal → `410 upload_gone`); que `runId` = `CorrelationId`, `nodePath` (comparación ordinal exacta con la ruta que el agente envió en el manifiesto) **(decisión local)**, `sha256`, `size` y `mtime` coinciden con la concesión (`400 upload_metadata_mismatch`, con el campo); que `Upload-Length` = `Size` (`400 upload_length_mismatch`); y `Size ≤ MaxFileBytes` (`413 file_too_large`).
3. Límites del Dispositivo: recursos abiertos (`Receiving` + `Received` + `PendingRetry`) < `MaxOpenUploadsPerDevice` (`429 too_many_open_uploads`); bytes en staging del Dispositivo (suma de `Size` de esos recursos) + `Size` ≤ `MaxStagedBytesPerDevice` (`429 device_staging_limit`) (decisión del usuario en [Q77](../research/05-preguntas-resueltas.md#q77), resuelta; cifras a revisar con S3).
4. **Reserva en el staging global** (revisión del PR #9, N11): en **una sola transacción**, que toma el bloqueo consultivo de admisión (`pg_advisory_xact_lock(IngestStagingAdmission, 0)`, R6), comprueba `espacio libre − Σ (Size − Offset) de las subidas abiertas − Size ≥ StagingMinFreeBytes`; si no, `503 staging_full` con `Retry-After`. Lo que falta por recibir de cada subida abierta queda así comprometido, de modo que muchas creaciones a la vez no pueden prometer más disco del que hay.
5. En esa **misma transacción** (con el bloqueo tomado), fija `TusResourceId`, `StagingKey`, `Offset = 0` y `Receiving`, de modo que la siguiente admisión ya cuenta esta subida (R6); tras el commit crea el fichero de staging (un fallo al crearlo devuelve la subida a `Ready`) y responde `201` con `Location` y `Upload-Expires` (= `LastActivityAt + UploadInactivityExpiry`).
6. Con `Size = 0` (fichero vacío, decisión del usuario) o con *creation-with-upload* que complete el fichero, se pasa directamente a la finalización (§6.4) en la misma petición.

### 6.3 Transferencia y reanudación
1. `PATCH /uploads/{tusId}` con `Upload-Offset` y `Content-Type: application/offset+octet-stream`. Un cuerpo de más de `MaxPatchBytes` (64 MiB) se rechaza (`413 patch_too_large`) antes de leerlo si `Content-Length` lo declara, y se corta al superarlo si no. En `/uploads`, y solo tras autenticar al llamante, se quita el límite de cuerpo de Kestrel (30 000 000 bytes), que queda por debajo de `MaxPatchBytes`; el resto de la API lo conserva.
2. Puerta de concurrencia: como mucho `MaxConcurrentPatchesPerDevice` (4) `PATCH` en curso por Dispositivo (`429 too_many_uploads` con `Retry-After: 1`). Es la regla de «4 subidas simultáneas por Dispositivo» (cifra del brief de E4; propuesta local) **(medida sobre los `PATCH` en curso: decisión local)**.
3. Comprueba que el volumen sigue teniendo al menos `StagingMinFreeBytes` libres (otro proceso del host podría haberlo llenado; `503 staging_full`).
4. `AppendAsync(key, offset, cuerpo, min(MaxPatchBytes, Size − offset))`. Si la longitud real no es el `Upload-Offset` del cliente, `409` (tus). Si la conexión se corta, lo escrito se conserva y el agente lo descubre con `HEAD`.
5. Transacción corta: `Offset` y, si el `PATCH` escribió bytes, `LastActivityAt` (un `PATCH` vacío o un `HEAD` no cuentan como progreso, [Q82](../research/05-preguntas-resueltas.md#q82)). Si `Offset = Size` → `Received` y finalización (§6.4) en la misma petición.
6. Prorroga la reserva de cuota (`ExtendQuotaReservationAsync`) con la **regla única** de [backup.md §6.12](backup.md#612-trabajos-periódicos) (solo si le queda menos de la mitad de `RunInactivityTimeout + ReservationExpiryMargin` y como mucho una vez por `ReservationExtendInterval`, 15 min, **propuesta local**, por Ejecución), para que una subida larga sin peticiones de Backup no la deje caducar.

### 6.4 Finalización
Decisión del usuario: el servidor recalcula el SHA-256; si no coincide, descarta el staging, la entrada queda `hash_mismatch` (tus 460) y el agente vuelve a calcular el hash y la reenvía; la Versión se crea **al completar cada subida** (hash → `StoreBlobAsync` → `CommitVersionAsync`); una Ejecución cortada conserva lo ya subido.
1. **Reclamación** (transacción corta): bloquea la subida; si está `Received` o `PendingRetry` y sin *lease* vigente, `Finalizing`, `FinalizeToken` nuevo y `FinalizeLeaseUntil = ahora + FinalizeLease` (5 min). Si otro proceso tiene el *lease*, responde `202` (estado `finalizing`). El trabajo renueva el *lease* cada minuto mientras dura. Ninguna transacción de Ingest queda abierta durante los pasos 2–6 (§6.6).
2. **Hash**: lee el staging entero y calcula SHA-256. Si la longitud no es `Size` → `Failed(size_mismatch)`. Si el hash no es el de la concesión → `HashMismatch`, borra el staging, `UploadFailed(hash_mismatch)`, auditoría `ingest.upload.hash_mismatch` y respuesta **`460`** (código de tus para *checksum mismatch*) con `code = hash_mismatch` **(si la biblioteca tus no deja fijar el estado en su evento de fin, el adaptador lo hace con su propio middleware)**.
3. **Blob**: `StoreBlobAsync(sha256, staging, size)` (reserva antes del PUT, storage.md §6.5). `Stored` o `AlreadyPresent` → sigue. `HashMismatch` (el contenido del *staging* no es el SHA-256 calculado) → como el recálculo que no coincide: se descarta el staging y la entrada queda `hash_mismatch`. `Unavailable` o `Busy` → hasta `StoreRetryAttempts` (3) reintentos con espera creciente (1, 4 y 16 s); si persiste → `PendingRetry(blob_unavailable | storage_busy)`, staging conservado, respuesta `503` con `Retry-After`; el agente reintenta con `POST /api/uploads/{uploadId}/finalize`.
4. **Comprobación previa al alta** (transacción corta): relee la subida con el `FinalizeToken`; si tiene `CancelRequested` → `Cancelled`, borra el staging y responde `410 upload_gone`. Comprueba con `IIdentityQueries.GetDeviceSummaryAsync` que el Dispositivo sigue `Active`; si no → `Cancelled(device_not_active)` y `UploadFailed(device_not_active)`.
5. **Carpetas y Versión**: `EnsureFolderPathAsync(principal, BaseNodeId, RelativeDirectory)` y `CommitVersionAsync(principal, {parent, FileName, sha256, size, sourceMTime, deviceId, quotaReservationId, reservedShareBytes})`. **Desde E5** (decisión del usuario D5, 2026-11-07, [storage.md §12.6](storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas)): si el `File` ya existe, Storage exige además `write` sobre él, bajo su bloqueo, también en las subidas de backup; si se deniega, `Denied` → `Failed(denied)`. `Created`, `Unchanged` o `Superseded` → `Committed`; `QuotaExceeded`, `NameConflict`, `NodeInTrash`, `Denied` → `Failed(código)`; `BlobUnavailable` o `Busy` → `PendingRetry` (staging conservado); `Invalid(code)` (`invalid_hash`, `invalid_size`, `invalid_name`, `node_not_found`, `parent_not_folder`, `size_mismatch`) → `Failed(code)`.
6. **Registro** (transacción corta, condicionada al `FinalizeToken`): estado final, `Result`, `VersionId`, `NodeId`, `FinishedAt`; después borra el staging (salvo en `PendingRetry`) y publica `UploadCommitted` o `UploadFailed`. **Solo borra el staging si la actualización condicional afectó a la fila**, es decir, si su `FinalizeToken` seguía vigente: un finalizador cuyo *lease* venció y fue sustituido no borra el staging del nuevo (revisión del PR #9, N13). Lo mismo vale para el borrado del paso 2 (`HashMismatch`).
7. Respuesta del último `PATCH` o de `finalize`: `204` con `Upload-Offset` y la cabecera `DeviceCloud-Upload-Result: created|unchanged|superseded` si se confirmó; el error correspondiente si no. Si el agente perdió la respuesta, `GET /api/uploads/{uploadId}` da el resultado.

La finalización se ejecuta con un `CancellationToken` del servidor, no con el de la petición: si el agente se desconecta durante el hash o el `PUT`, el trabajo termina igual y el resultado queda consultable **(decisión local)**.

**Notas de implementación (0116).** `UploadFinalizer` (Application) se invoca desde el *middleware* `Wrap` tras `next()` cuando el almacén tus marcó la subida como completa; el token es `ApplicationStopping` y se ejecuta en un ámbito de DI propio (así ve una revocación reciente del Dispositivo). La renovación del *lease* corre en un `PeriodicTimer` de `FinalizeLease/5` y prorroga la reserva con la regla única de backup.md §6.12 (`ahora + RunInactivityTimeout + ReservationExpiryMargin`, solo si queda menos de la mitad y una vez por `ReservationExtendInterval` y Ejecución; Ingest recuerda en memoria el vencimiento que fijó y una reserva aún no prorrogada cuenta como pendiente). El Host compone ese horizonte desde los ajustes de Backup; `Released`/`NotFound` al prorrogar se ignoran (el alta aplica entonces la regla normal de cuota). Los reintentos del Blob esperan `StoreRetryBaseDelay × 4^k` (1, 4, 16 s). `PendingRetry` responde `503` con `Retry-After: 30`. Si ya hay un *lease* vigente responde `202 upload_finalizing`; si la subida no está en un estado finalizable, `409 upload_not_received`. `size_mismatch` se expone como `400 upload_length_mismatch`; `quota_exceeded` 507; `name_conflict` y `node_in_trash` 409; `denied` 403 `node_action_denied`; cualquier otro código 422. `ingest.upload.failed` lleva `Details.failure` (la clave `code` la rechaza el saneador de Audit). `storage.access.denied` lo audita Storage, no Ingest.

### 6.5 Intercalados de concurrencia

| # | Intercalado | Qué pasa |
|---|---|---|
| I1 | Último `PATCH` y `finalize` a la vez (el agente reintenta porque no recibió respuesta) | Solo uno obtiene el *lease* (paso 1); el otro responde `202` y el agente consulta el estado |
| I2 | Proceso caído durante la finalización | El *lease* vence; `ExpireInactiveUploads` devuelve la subida a `Received` (si el staging existe) y el agente reintenta; hasta entonces, un `finalize` repetido responde `202`. `StoreBlobAsync` es idempotente por el hash (reserva de Blob) y `CommitVersionAsync` por el id de la subida (`IdempotencyKey`): si la Versión ya se confirmó y la anotación no, la finalización repetida recibe el mismo `Created` sin guardar el Blob, crear carpetas, consumir cuota ni auditar otra vez, con cualquier `NamePolicy`, y no vuelve a crear un fichero borrado ([storage.md §6.5](storage.md#65-alta-de-versión-y-conflictos-entre-dispositivos)) |
| I3 | `CancelAsync` (Ejecución abandonada o cancelada) durante la finalización | `CancelRequested`; se respeta en el paso 4. Si la cancelación llega entre el paso 4 y el commit, la Versión se crea y se registra igualmente (backup.md §6.13, C6) |
| I4 | Hash recalculado frente al GC (`Pending`/`Deleting`) | `StoreBlobAsync` devuelve `Unavailable` mientras el GC borra ese hash; Ingest reintenta y, si sigue, `PendingRetry`. El staging no se pierde, así que el agente no tiene que volver a subir |
| I5 | Dispositivo revocado a mitad de una subida | El `PATCH` ya autenticado termina; el siguiente responde `401` (E1). Si la subida se completa, el paso 4 la cancela |
| I6 | Recurso tus caducado por inactividad mientras llega un `PATCH` | `ExpireInactiveUploads` bloquea la fila y solo caduca si `LastActivityAt` sigue vencido; el `PATCH` actualiza `LastActivityAt` antes de escribir **(decisión local)**. Si gana la caducidad, el `PATCH` recibe `404` (recurso desconocido) y el agente crea otro recurso con el mismo `uploadId` |
| I7 | Dos recursos tus para el mismo `uploadId` (el agente perdió la `Location`) | La segunda creación recibe `409 upload_in_progress` con la `Location` del primero |
| I8 | `uploadId` o `tusId` de otro Dispositivo | `404` (nunca `403`) y auditoría agregada; los dos identificadores son aleatorios de 128 bits |
| I17 | `POST` sobre un recurso caducado que `ExpireInactiveUploads` aún no ha barrido (el `HEAD` ya responde `404`) | La creación lo libera como lo haría el barrido (`Receiving` → `Ready`, bajo el bloqueo de la fila, guardado aunque la creación se rechace después) y crea otro recurso; el staging antiguo se borra tras el commit (si el borrado falla, lo recoge `CleanStaging`). Un `PATCH` que renueve `LastActivityAt` antes deja el recurso vivo (`409`); si llega después, `404` **(decisión del agente)** |

### 6.6 Transacciones y bloqueos
**(decisión local)** Igual que en Backup: Ingest no mantiene una transacción de su esquema abierta mientras llama a Storage o lee y escribe el staging. La exclusión entre pasos la da el *lease* (`FinalizeToken`), no un bloqueo de fila largo. Orden dentro del esquema `ingest`: una sola fila `Upload` por transacción, salvo las operaciones por `CorrelationId`, que bloquean en orden de `UploadId`.

### 6.7 Trabajos periódicos

| Trabajo | Frecuencia (**propuesta local**) | Qué hace |
|---|---|---|
| `ExpireInactiveUploads` | cada 15 min | `Receiving` con `LastActivityAt` anterior a `UploadInactivityExpiry` (24 h, decisión del usuario) → `Ready`, staging borrado (el recurso tus responde `404` desde entonces); `Received` o `PendingRetry` sin actividad en 24 h → `Failed(finalize_timeout)` y `UploadFailed`; `Finalizing` con el *lease* vencido → `Received` (si el staging existe) o `Failed`; `Waiting` o `Ready` creadas hace más de `UploadGrantMaxAge` (7 días) → `Cancelled(grant_expired)` (N8) |
| `CleanStaging` | cada 1 h | Ficheros de staging sin subida viva (`IsStagingKeyLiveAsync`) y con la última escritura anterior a `StagingOrphanAge` (1 h) → borrados. Cubre las caídas entre crear el fichero y registrar la fila |

**Notas de implementación (0124).** `ExpireInactiveUploads` y `CleanStaging` (`DeviceCloud.Ingest.Application/Maintenance`) se ejecutan con `ExpireInactiveUploadsPass` y `CleanStagingPass` desde `ExpireInactiveUploadsJobService` y `CleanStagingJobService` (`DeviceCloud.Jobs`), con el intervalo de `Ingest:Maintenance` leído en cada ciclo. `IngestMaintenance` toma el `IIngestMaintenanceLock` del tipo (si está ocupado, `Skipped` sin registro), cierra los `Running` huérfanos con `maintenance_interrupted` y anota la pasada en `IngestMaintenanceRun` (`IIngestMaintenanceRuns`) con las estadísticas; un fallo se registra con `maintenance_failed`. Estadísticas de `ExpireInactiveUploads`: `returnedToReady`, `failed`, `leasesRecovered`, `grantsExpired`, `errors` (un fallo por subida cuenta como error y no detiene la pasada); de `CleanStaging`: `deleted`, `kept`. Cada subida se bloquea (`FOR UPDATE`) y se vuelve a comprobar antes de cambiarla (`Upload.ExpireInactivity` y `Upload.ExpireGrant`); el staging se borra y `UploadFailed(finalize_timeout)` se publica tras el commit. `IUploadRepository.ListUnstartedAsync` lista las `Waiting` o `Ready` anteriores al corte. El trabajo no audita (no hay Dispositivo que lo cause).

## 7. Contratos tus y REST

### 7.1 tus (`/uploads`)
- Protocolo tus **1.0.0** con las extensiones `creation`, `creation-with-upload`, `expiration` y `termination`. Sin `concatenation` ni `checksum` por trozo: el hash se comprueba entero al final **(decisión local)**. `Tus-Max-Size` = `MaxFileBytes`.
- Autenticación: `Authorization: Bearer` de una Sesión `Device`. `OPTIONS` (descubrimiento) es anónimo; el resto exige además `DeviceCloud-Protocol` ([protocolo-backup.md §2](protocolo-backup.md#2-versionado)).
- Metadatos de creación (todos obligatorios, base64 según tus): `uploadId`, `runId`, `nodePath`, `sha256` (`sha256:<hex>`), `size` (decimal), `mtime` (RFC 3339 UTC con milisegundos).
- Códigos propios además de los de tus: `409 upload_not_ready`, `409 upload_in_progress`, `410 upload_gone`, `413 file_too_large`, `413 patch_too_large`, `429 too_many_open_uploads`, `429 too_many_uploads`, `429 device_staging_limit`, `460 hash_mismatch`, `503 staging_full`, `503 blob_unavailable`, `503 storage_busy`. Cuerpo en Problem Details con `code`.

### 7.2 REST
| Método y ruta | Respuesta | Errores |
|---|---|---|
| `GET /api/uploads/{uploadId}` | `200 {uploadId, state, offset, size, result?, versionId?, nodeId?, error?: {code, retryable}}` | `403 device_session_required`, `404 upload_not_found` |
| `POST /api/uploads/{uploadId}/finalize` | `200 {result, versionId}` · `202 {state: "finalizing"}` | `404`, `409 upload_not_received`, `410 upload_gone`, `460 hash_mismatch`, `503 blob_unavailable` / `storage_busy` (`Retry-After`), `507 quota_exceeded`, `409 name_conflict`, `409 node_in_trash`, `403 node_action_denied` |

**Notas de implementación (0117).** `GetUploadStatus` y `RetryFinalize` (`DeviceCloud.Ingest.Application/Status`) se montan en `DeviceCloud.Upload` (`UploadStatusEndpoints`), con la misma autenticación de Sesión de Dispositivo que tus. `state` es el nombre del estado en minúsculas y snake_case (`waiting`, `ready`, `receiving`, `received`, `finalizing`, `pending_retry`, `committed`, `hash_mismatch`, `failed`, `cancelled`). `offset` es el recibido hasta ahora en `receiving`, `size` desde `received` y `0` antes. `result`, `versionId` y `nodeId` solo aparecen en `committed`. `error` aparece en `pending_retry` (`retryable: true`, con el código del fallo), `failed` (código del fallo), `hash_mismatch` y `cancelled` (motivo de la cancelación), siempre con `retryable: false` salvo `pending_retry`. Un Dispositivo ajeno recibe `404 upload_not_found` y se audita `ingest.access.denied` (`reason=upload_not_owned`, `uploadId`). `finalize` delega en `UploadFinalizer` (mismas reglas y códigos que el último `PATCH`); su `upload_finalizing` se responde `202 {state: "finalizing"}` y se ejecuta en un ámbito propio con `ApplicationStopping`.

### 7.3 Eventos publicados (`DeviceCloud.Ingest.Contracts`)

| Evento | Datos | Consumidores |
|---|---|---|
| `UploadCommitted` | UploadId, CorrelationId, GrantKey, Result{Created, Unchanged, Superseded}, VersionId?, NodeId, Size | Backup (entrada y contadores) |
| `UploadFailed` | UploadId, CorrelationId, GrantKey, Code{hash_mismatch, quota_exceeded, name_conflict, node_in_trash, denied, size_mismatch, device_not_active, finalize_timeout} | Backup |
| `StagingCapacityLow` (E9, §13) | TotalBytes, FreeBytes, CommittedBytes, At | E9 (`system.disk_low`, a los superadmins) |
| `IngestMaintenanceFailed` (E9, §13) | Kind, RunId, FailedAt, ErrorCode (código estable, sin rutas del staging) | E9 (`system.maintenance_failed`) |

**No hay evento `UploadExpired`**: una subida caducada es una `Upload` en `Cancelled` con `CancelReason = grant_expired` (§6.7, N8) o `server_restored` (paso de reinicio, orden 40), sin evento (las consulta Backup con `IIngestQueries`). Tras el commit, sin outbox (Q36). Si se pierden, Backup consulta `IIngestQueries` al completar la Ejecución y en su reconciliación.

### 7.4 Auditoría
Constantes en `Ingest.Contracts` (`IngestAuditActions`). Nunca contenido ni rutas locales del Dispositivo.

| Acción | Cuándo | Principal |
|---|---|---|
| `ingest.upload.hash_mismatch` | Hash recalculado distinto (agregado con E3 0089: ventana corta y contador) | Dispositivo |
| `ingest.upload.metadata_mismatch` | Metadatos tus que no coinciden con la concesión (agregado) | Dispositivo |
| `ingest.upload.failed` | Fallo no transitorio al confirmar (`Details.failure`) | Dispositivo |
| `ingest.access.denied` | `uploadId` o recurso tus de otro Dispositivo, o principal que no es una Sesión `Device` (agregado) | Cualquiera |

La Versión creada se audita en Storage (`storage.version.created`, una por Versión, Q43).

## 8. Ajustes

Expuestos por `IIngestSettings` (sección `Ingest`), validados al arrancar.

> **Desde E5** ([ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md)): `MaxFileBytes`, `MaxPatchBytes`, `UploadInactivityExpiry`, `MaxConcurrentPatchesPerDevice`, `MaxOpenUploadsPerDevice` y `MaxStagedBytesPerDevice` son ajustes de negocio que se guardan en Settings y se editan desde la PWA; la configuración solo los siembra ([settings.md §2](settings.md#2-catálogo-de-ajustes)). Los nuevos de E5 están en §12.8.

| Ajuste | Por defecto | Rango | Origen |
|---|---|---|---|
| `MaxFileBytes` | 10 GiB | 1 MiB–1 TiB | Propuesta local (cifra del brief de E4), a revisar con S3 |
| `MaxPatchBytes` | 64 MiB | 1–512 MiB | Propuesta local (cifra del brief de E4), a revisar con S3 |
| `UploadInactivityExpiry` | 24 h | 1 h–7 días | Propuesta local (cifra del brief de E4), a revisar con S3 |
| `MaxConcurrentPatchesPerDevice` | 4 | 1–32 | Propuesta local (cifra del brief de E4), a revisar con S3 |
| `StagingMinFreeBytes` | 5 GiB | 1–100 GiB | Propuesta local (cifra del brief de E4) |
| `Staging:RootPath` | `/data/staging` | - | Decisión local. En el compose del servidor va en un volumen propio: lo añade 0105 si el servidor ya está en el compose (issue 0012) o 0012 si se hace después |
| `MaxOpenUploadsPerDevice` | 8 | 1–64 | Usuario ([Q77](../research/05-preguntas-resueltas.md#q77); propuesta local a revisar con S3) |
| `MaxStagedBytesPerDevice` | 20 GiB | 1 GiB–1 TiB | Usuario ([Q77](../research/05-preguntas-resueltas.md#q77); propuesta local a revisar con S3) |
| `FinalizeLease` | 5 min (renovado cada minuto) | 1–60 min | Decisión local |
| `StoreRetryAttempts` | 3 (1, 4 y 16 s) | 0–10 | Decisión local |
| `ReservationExtendInterval` | 15 min | 1–120 min | Propuesta local |
| `StagingOrphanAge` | 1 h | 5 min–7 días | Propuesta local |
| `UploadGrantMaxAge` | 7 días | 1–30 días | Propuesta local (revisión del PR #9, N8) |
| `Maintenance` (intervalos de §6.7) | §6.7 | 1 min–24 h | Propuesta local |

## 9. Seguridad

| Amenaza | Mitigación |
|---|---|
| Subir a la ruta de otra entrada o de otro Dispositivo | La ruta, el nombre, el `DeviceRoot`, el hash, el tamaño y el `mtime` salen de la concesión, nunca de los metadatos tus; `uploadId` aleatorio y ligado al Dispositivo; `404` si no es suyo |
| Contenido distinto del declarado (fichero que cambia, agente defectuoso o malicioso) | SHA-256 recalculado en el servidor antes de guardar el Blob; `StoreBlobAsync` lo vuelve a comprobar (E2); tras 3 fallos, Backup omite la entrada |
| Llenar el disco del servidor con staging | Tamaño máximo por fichero; `PATCH` máximo; recursos abiertos y bytes en staging por Dispositivo; admisión que reserva en el staging global lo que falta por recibir y espacio libre mínimo (`503 staging_full`); caducidad a las 24 h y limpieza de huérfanos. El staging de un Dispositivo está además acotado por la reserva de cuota de su Ejecución (el tamaño de cada subida es el reservado) |
| Agotar conexiones o CPU con muchas subidas | 4 `PATCH` simultáneos por Dispositivo; el cálculo del hash va fuera de las transacciones |
| Bomba de reintentos de finalización | *Lease* único por subida; `finalize` sobre una subida `Committed` devuelve el resultado guardado sin trabajar |
| Dispositivo revocado que sigue subiendo | `401` en la siguiente petición; comprobación del Dispositivo antes del alta |
| Rutas del staging manipuladas | `StagingKey` aleatoria generada por el servidor; ningún dato del cliente entra en la ruta del fichero |

## 10. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Dónde |
|---|---|---|
| Dominio | Máquina de estados de la subida (transiciones válidas e inválidas, `CancelRequested`); comparación de metadatos con la concesión (tabla de casos); límites | `tests/Unit` |
| Aplicación | Cada caso de uso con fakes (staging en memoria, Storage, Identity): camino feliz, cada código de error, subida de otro Dispositivo, principal que no es `Device`, auditoría; finalización con cada resultado de `StoreBlobAsync` y `CommitVersionAsync`; *lease* | `tests/Unit` |
| **Contrato de `IUploadStagingStore`** | Suite abstracta `UploadStagingStoreContract`: crear, escribir por trozos, reanudar en el offset, offset incorrecto, corte a mitad de escritura (lo escrito se conserva y la longitud lo refleja), lectura íntegra, borrado idempotente, listado y espacio libre. La heredan el adaptador de disco local y el fake en memoria de los tests de aplicación | `tests/Contracts` |
| **Contrato del protocolo tus** | Suite `TusServerContract` (núcleo 1.0.0 y extensiones `creation`, `creation-with-upload`, `expiration`, `termination`): `OPTIONS`, `HEAD`, `PATCH` con offset correcto e incorrecto, `Upload-Expires`, terminación, versión de tus no admitida (`412`). Se ejecuta contra el endpoint de Device Cloud (con concesiones registradas por el harness) y contra un servidor `tusdotnet` con su almacén de disco por defecto, para validar la propia suite | `tests/Contracts` |
| Integración | PostgreSQL + FileSystem + `WebApplicationFactory` con el **cliente tus de pruebas** (`HttpClient`, sin dependencias nuevas, issue 0115): subida completa, reanudación tras corte, fichero vacío, `hash_mismatch` (460), metadatos que no coinciden, límites (`413`, `429`, `503 staging_full` con un staging falso lleno), `PendingRetry` con un Blob en `Deleting`, cancelación durante la finalización, Dispositivo revocado, trabajos periódicos | `tests/Integration` |
| Arquitectura | `Ingest.Domain` sin EF Core ni ASP.NET Core; Ingest no referencia `Backup.Contracts`; `DeviceCloud.Upload` solo llama a casos de uso de Ingest | `tests/Architecture.Tests` |

## 11. Dependencias abiertas

| Pregunta | Efecto en Ingest |
|---|---|
| Spike S3 (0005, 0006) | Revisar `MaxPatchBytes`, `UploadInactivityExpiry`, `MaxConcurrentPatchesPerDevice`, `MaxFileBytes`, `MaxOpenUploadsPerDevice`, `MaxStagedBytesPerDevice` y la conveniencia del staging en S3 multipart con la medición en Android real (issue 0132) |
| [Q77](../research/05-preguntas-resueltas.md#q77) | Resuelta: 8 subidas abiertas y 20 GiB de staging por Dispositivo; las cifras se revisan con S3 |
| [Q79](../research/05-preguntas-resueltas.md#q79) | Resuelta: metadatos de ADR-0012 obligatorios en la creación (`400 upload_metadata_missing`). En E5 sigue valiendo para las subidas de backup; las interactivas solo exigen `uploadId` (§12.4) |
| [Q85](../research/05-preguntas-resueltas.md#q85), [Q93](../research/05-preguntas-resueltas.md#q93) | Resueltas (2026-11-07, PR #13): la PWA usa `tus-js-client` detrás de `TusUploader` ([ADR-0030](../adr/0030-cliente-tus-de-la-pwa-con-tus-js-client.md); el servidor no cambia) y la subida interactiva no exige el hash del cliente: el servidor recalcula el SHA-256 ([ADR-0028](../adr/0028-subida-interactiva-desde-la-pwa-por-tus.md)) |
| [Q89](../research/05-preguntas-resueltas.md#q89) | Resuelta (2026-11-07, PR #13): la finalización de una subida interactiva confirma la Versión con `MakeCurrent = true`, así que con «nueva Versión» siempre queda como la actual (§12.5) |

## 12. Subida interactiva desde la PWA (E5)

> **Ampliado por E5** ([ADR-0028](../adr/0028-subida-interactiva-desde-la-pwa-por-tus.md); issues [0146](../../issues/05-pwa/0146-registrar-subidas-interactivas-autorizadas-por-storage.md), [0147](../../issues/05-pwa/0147-recibir-subidas-interactivas-por-tus-y-finalizarlas.md) y [0174](../../issues/05-pwa/0174-probar-los-intercalados-de-la-subida-interactiva.md)). Decisión del usuario (2026-11-07): Ingest acepta una segunda clase de entrada, la subida interactiva autorizada por Storage (`write` sobre la carpeta destino), además de la entrada de manifiesto de Backup; comparte staging, recálculo de hash, límites y caducidad; la cuota se comprueba contando lo reservado por los backups; permite arrastrar ficheros y carpetas. Lo que no sale de ahí está marcado como **(decisión local)** o **propuesta local**.

### 12.1 Dos clases de subida

| | Backup (E4, sin cambios) | Interactiva (E5) |
|---|---|---|
| Quién la registra | Backup, al clasificar una entrada del plan (`IIngestUploads.RegisterAsync`) | El usuario de una Sesión `Pwa` (`POST /api/uploads/interactive`) |
| Quién autoriza | Backup (`backup.manage` del Dispositivo) y Storage al crear la Versión | Storage: `write` sobre la carpeta destino al registrar y otra vez al crear la Versión |
| Principal de tus | Sesión `Device` del Dispositivo | Sesión `Pwa` del mismo usuario |
| Metadatos tus | Los cinco de ADR-0012 más `uploadId` ([ADR-0047](../adr/0047-flujo-de-subida-de-e4-con-pasos-idempotentes-replan-y-uploadid.md)), obligatorios (Q79) | Solo `uploadId`; `size`, `mtime` y `sha256` se comparan si vienen |
| Hash esperado | Obligatorio | Opcional ([Q93](../research/05-preguntas-resueltas.md#q93), resuelta): si no viene, el SHA-256 recalculado es el del Blob |
| Cuota | Reserva de la Ejecución | Sin reserva: comprobación previa no vinculante y regla normal de admisión al crear la Versión (cuenta lo reservado por los backups) |
| Conflicto de nombre | `AddVersion` (E2) | Política elegida en la PWA: `AddVersion`, `CreateWithSuffix` o `FailIfExists` ([storage.md §12.6](storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas)) |
| Límites por | Dispositivo | Usuario |

### 12.2 Modelo (cambios aditivos en `Upload`)

```
Upload(…, Kind{Backup|Interactive},
       DeviceId?                -- obligatorio en Backup; null en Interactive
       Sha256?                  -- obligatorio en Backup; en Interactive solo si el cliente lo dio
       ComputedSha256?          -- hash recalculado en la finalización (Interactive)
       NamePolicy?{AddVersion|FailIfExists|CreateWithSuffix}   -- solo Interactive
       FinalName?, IsCurrent?)  -- resultado de una Interactive (nombre final y si quedó como Versión actual)
     -- Interactive: CorrelationId = batchId aleatorio del registro; GrantKey = clientKey de la PWA;
     --              BaseNodeId = carpeta destino; NodePath = ruta relativa dentro de la carpeta
     -- índice nuevo: (UserId, Kind, State)
```

`QuotaReservationId` es siempre null en las interactivas. Los eventos `UploadCommitted` y `UploadFailed` ganan `Kind` (aditivo) y Backup ignora los de `Kind = Interactive` **(decisión local)**.

### 12.3 Registro (`RegisterInteractiveUploads`)
1. Solo una Sesión `Pwa` (`403 interactive_session_required` para Tokens y Sesiones `OAuthClient`; `403 session_kind_not_allowed` para una Sesión `Device`, regla D2 de [authorization.md §15.1](authorization.md#151-error-por-tipo-de-sesión-d2); auditado).
2. Valida el lote: como mucho `InteractiveBatchMaxItems` (500, **propuesta local**) (`413 batch_too_large`); por elemento, `relativePath` con `/` y cada segmento con las reglas de nombres de E2 (`IStorageIngestion.ValidateName`), como mucho `PathMaxSegments` de Backup; `size` entre 0 y `MaxFileBytes`; `mtime` RFC 3339; `sha256` con el formato de E4 si viene; `namePolicy` válida; rutas repetidas en el lote (por clave normalizada) → `duplicate_entry`. Los errores son por elemento y no rechazan el lote.
3. Autoriza con Storage (`IStorageIngestion.AuthorizeInteractiveUploadAsync(principal, parentNodeId)`, aditivo): la carpeta existe, es `Folder` o `DeviceRoot`, está activa, su Espacio no está en `Deleting` y el principal tiene `write` (con la regla del `404` de [storage.md §12.2](storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55)). Devuelve el Espacio. En la Sesión `Pwa`, las bases `Superadmin` y `AdminAssignment` se aplican y se auditan como en cualquier escritura.
4. **Comprobación previa de cuota** (`IStorageIngestion.CheckQuotaAsync(spaceId, userId, bytes)`, aditivo, sin bloquear ni reservar): `UsedBytes + ReservedBytes + Σ size ≤ QuotaBytes` en el Espacio y en el usuario; si no, `507 quota_exceeded` para todo el lote con lo que falta por ámbito, antes de transferir nada. No es vinculante: al crear cada Versión se vuelve a comprobar. Usa el tamaño completo aunque el destino tenga el versionado desactivado (un reemplazo ocuparía menos); es conservador **(decisión local)**.
5. Límite de subidas registradas sin terminar por usuario: `MaxRegisteredUploadsPerUser` (2000, **propuesta local**) → `429 too_many_registered_uploads`.
6. Inserta las subidas en `Ready` (`Kind = Interactive`) con un `batchId` aleatorio de 128 bits. Responde `201 {batchId, items: [{clientKey, uploadId?, error?}]}`.

**Notas de implementación (0146).**
- Códigos por elemento: `invalid_path`, `duplicate_entry`, `file_too_large`, `invalid_size`, `invalid_mtime`, `invalid_hash`; un `namePolicy` distinto de `AddVersion`, `CreateWithSuffix` o `FailIfExists` responde `invalid_batch` en su elemento. La petición entera responde `400 invalid_batch` sin `parentNodeId`, sin elementos o con `clientKey` vacío, de más de 200 caracteres o repetido.
- Los nombres se guardan como llegan; el nombre normalizado de Storage solo decide qué es un duplicado.
- El máximo de segmentos de `relativePath` es `MaxNodeDepth` de Storage (Ingest no referencia Backup).
- Cancelar deja `CancelReason = user_cancelled`. El `507` del registro lleva `scopes`, como el de Backup.

**Notas de implementación (0147).**
- `POST /uploads` de una interactiva solo exige `uploadId`; `sha256`, `size` y `mtime` se comparan si vienen, y un formato inválido responde `upload_metadata_mismatch`. Una Sesión de Token u OAuth sigue respondiendo `403 device_session_required`.
- Los límites por usuario se comprueban bajo el bloqueo de admisión de staging. El limitador de `InteractiveTusRequestsPerMinute` es el de 0126 con una partición por usuario para las Sesiones Pwa en `/uploads` (sin `PATCH` ni `OPTIONS`) y `/api/uploads/*`.
- En la consulta de estado, `finalName` e `isCurrent` aparecen en `committed`; `nodeId` se omite si no hay `versionId`. En `Unchanged` y `Superseded`, `finalName` es el nombre pedido.
- Los manejadores de eventos de Backup ignoran las subidas cuyo `Kind` no es `Backup`.

### 12.4 Transferencia
Igual que §6.2 y §6.3, con estas diferencias:
- Principal: Sesión `Pwa` y `Upload.UserId` = su usuario, `Kind = Interactive`; si no, `404 upload_not_found` (nunca `403`), auditado como `ingest.access.denied`. Una Sesión `Device` con un `uploadId` interactivo, o una `Pwa` con uno de backup, reciben `404`.
- La cabecera `DeviceCloud-Protocol` no se exige (es del protocolo de los agentes).
- Metadatos: `uploadId` obligatorio (`400 upload_metadata_missing`); si vienen `size`, `mtime` o `sha256`, se comparan con la concesión (`400 upload_metadata_mismatch`); `runId` y `nodePath` se ignoran.
- Límites por **usuario** en lugar de por Dispositivo: `MaxOpenUploadsPerUser` (`429 too_many_open_uploads`), `MaxStagedBytesPerUser` (`429 user_staging_limit`) y `MaxConcurrentPatchesPerUser` en la puerta de concurrencia (clave `user:<id>`, `429 too_many_uploads`). La admisión en el staging global (`503 staging_full`) es la misma para las dos clases.
- Límite de peticiones: `InteractiveTusRequestsPerMinute` (600 por usuario en tus y `/api/uploads/*`, sin contar los `PATCH`, **propuesta local**), con el limitador de 0126 particionado por usuario.
- La caducidad por inactividad (`UploadInactivityExpiry`) y la limpieza del staging (§6.7) son las mismas. Una subida interactiva `Ready` sin usar caduca a las `InteractiveGrantMaxAge` (24 h, **propuesta local**) → `Cancelled(grant_expired)`.
- La PWA no reanuda una subida tras recargar la página: el navegador no puede volver a abrir el fichero sin que el usuario lo elija otra vez. Sí la reanuda tras un corte de red mientras la página sigue abierta (`HEAD` y `PATCH` desde el desplazamiento) **(decisión local)**.

### 12.5 Finalización
Igual que §6.4, con estas diferencias:
1. **Hash**: si la concesión trae `Sha256` y el recalculado no coincide → `HashMismatch` (`460`); si no lo trae, el recalculado se guarda en `ComputedSha256` y es el del Blob.
2. **Comprobación previa al alta**: `CancelRequested` como en §6.4; en lugar del estado del Dispositivo, el principal de la petición que finaliza tiene que ser una Sesión `Pwa` del mismo usuario (la autenticación ya rechaza Sesiones revocadas y usuarios desactivados).
3. **Carpetas y Versión**: `EnsureFolderPathAsync(principal, BaseNodeId, RelativeDirectory)` y `CommitVersionAsync(principal, {parent, FileName, sha256, size, sourceMTime, deviceId: null, quotaReservationId: null, namePolicy, makeCurrent: true, idempotencyKey: uploadId})`. Antes de empezar, la finalización (también la de backup) pregunta `FindCommittedVersionAsync(uploadId)` y, si hay Versión, solo la anota (I2). `makeCurrent` hace que una «nueva Versión» de un fichero más antiguo que la Versión actual pase igualmente a ser la actual (decisión del usuario en [Q89](../research/05-preguntas-resueltas.md#q89), resuelta; [storage.md §12.6](storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas)); las subidas de backup nunca lo ponen. `Created` (con `FinalName` e `IsCurrent`, que en una interactiva siempre es `true`), `Unchanged` o `Superseded` → `Committed`; `NameConflict` → `Failed(name_conflict)`; `QuotaExceeded`, `NodeInTrash`, `Denied` → `Failed`; `BlobUnavailable` o `Busy` → `PendingRetry`; `Invalid(code)` → `Failed(code)`.
4. La PWA lee el resultado con `GET /api/uploads/{uploadId}`, que para una subida interactiva añade `finalName`, `isCurrent`, `nodeId` y `versionId` **(decisión local: sin cabeceras nuevas en la respuesta tus)**.

### 12.6 Intercalados de concurrencia

| # | Intercalado | Qué pasa |
|---|---|---|
| I9 | Subida interactiva frente a la **reserva de un backup** en el mismo Espacio o del mismo usuario | La admisión del commit cuenta `ReservedBytes` y bloquea los contadores en el orden global (storage.md §6.4): nunca se supera la cuota. Si la reserva llegó entre la comprobación previa y el commit, la subida termina en `Failed(quota_exceeded)` y su staging se borra |
| I10 | Carpeta destino enviada a la **papelera** durante la subida | El commit encuentra el padre en la papelera bajo el bloqueo (`NodeInTrash`) → `Failed(node_in_trash)`; nada queda colgado de un padre en la papelera |
| I11 | Carpeta destino **movida a otro Espacio** durante la subida | El commit lee el Espacio del padre bajo su bloqueo (storage.md §12.1) y aplica la cuota del Espacio nuevo |
| I12 | El **GC** está borrando el Blob con ese hash | `StoreBlobAsync` devuelve `Unavailable` → reintentos y `PendingRetry`, sin perder el staging (como I4) |
| I13 | **Dos subidas con el mismo nombre** a la vez en la misma carpeta | `AddVersion`: dos Versiones, la actual según la clave de orden (§2.4 de storage.md); `FailIfExists`: una crea el `File` y la otra recibe `name_conflict`; `CreateWithSuffix`: nombres distintos (`foto (1).jpg`, `foto (2).jpg`) |
| I14 | Se **revoca el `write`** del usuario durante la subida | `CommitVersionAsync` vuelve a autorizar → `Failed(denied)` y staging borrado. Una revocación posterior a esa autorización entra en la ventana aceptada de [authorization.md §5.5](authorization.md#55-caché-por-petición): la Versión se confirma |
| I15 | Se **revoca la Sesión** o se desactiva el usuario | El siguiente `PATCH` responde `401`; la subida caduca por inactividad y su staging se limpia |
| I16 | El superadmin **baja `MaxFileBytes`** durante la subida | La subida conserva el tamaño admitido al registrarla (tampoco da `413` el `POST` de tus de una interactiva ya registrada; su `Upload-Length` sigue teniendo que coincidir con el registro); el ajuste nuevo vale para las siguientes |

### 12.7 API

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/uploads/limits` | - | `200 {maxFileBytes, maxPatchBytes, maxConcurrentPatches, maxBatchItems}` (los del principal: por Dispositivo o por usuario) | `401` |
| `POST /api/uploads/interactive` | `{parentNodeId, items: [{clientKey, relativePath, size, mtime, namePolicy, sha256?}]}` | `201 {batchId, items: [{clientKey, uploadId?, error?: {code}}]}` | `400 invalid_batch`, `400 not_a_folder`, `403 interactive_session_required`, `403 node_action_denied`, `404 node_not_found`, `409 node_in_trash`, `409 space_deleting`, `413 batch_too_large`, `429 too_many_registered_uploads`, `507 quota_exceeded` |
| `POST /api/uploads/{uploadId}/cancel` | - | `204` (idempotente) | `404 upload_not_found` |
| `DELETE /api/uploads/interactive/{batchId}` | - | `204`: cancela las subidas no terminales del lote | `404` |
| `GET /api/uploads/{uploadId}` y `POST /api/uploads/{uploadId}/finalize` | Como en §7.2 | Para una interactiva, además `finalName`, `isCurrent`, `nodeId`, `versionId` | Como en §7.2 |
| `/uploads` (tus) | Como en §7.1 | | Además `429 user_staging_limit` |

`POST /api/uploads/{uploadId}/cancel` y `DELETE /api/uploads/interactive/{batchId}` solo para subidas interactivas del propio usuario; con una de backup, `404`.

### 12.8 Ajustes de E5
Ajustes de negocio (Settings, [settings.md §2](settings.md#2-catálogo-de-ajustes)): los límites de tus de §8 y los nuevos `MaxConcurrentPatchesPerUser` (4), `MaxOpenUploadsPerUser` (8) y `MaxStagedBytesPerUser` (20 GiB), **propuestas locales** con las mismas cifras que por Dispositivo. De configuración (**propuestas locales**): `InteractiveBatchMaxItems` (500, rango 10–5000), `MaxRegisteredUploadsPerUser` (2000, 100–100 000), `InteractiveGrantMaxAge` (24 h, 1 h–7 días) e `InteractiveTusRequestsPerMinute` (600, 60–60 000).

### 12.9 Auditoría
Las Versiones se auditan en Storage (`storage.version.created`, principal usuario). `ingest.access.denied` cubre también los principales `Pwa` (`uploadId` ajeno o de la otra clase) e `ingest.upload.failed` las interactivas. Sin acciones nuevas.

### 12.10 Tests
| Capa | Qué se prueba |
|---|---|
| Dominio | Máquina de estados con `Kind`; comparación de metadatos opcionales; validación de un lote (tabla) |
| Aplicación | Registro con cada error, permiso denegado (Token, Sesión `Device`, usuario sin `write`), comprobación previa de cuota; finalización con y sin hash del cliente y con cada `NamePolicy` |
| Integración | Subida completa desde un cliente tus de pruebas con un bearer de Sesión `Pwa`; reanudación tras corte; límites por usuario; `uploadId` ajeno o de la otra clase → `404`; resultado con `finalName` |
| Concurrencia | I9–I16 (issue 0174) |
| Arquitectura | Ingest sigue sin referenciar `Backup.Contracts`; `DeviceCloud.Upload` solo llama a casos de uso de Ingest |

### 12.11 Panel de salud: staging

Parte de Ingest del panel de salud del superadmin ([backup.md §14.2](backup.md#142-panel-de-salud-backups), issue 0150):
- `IUploadStagingStore` gana `GetCapacityAsync()` → `(TotalBytes, FreeBytes)` (aditivo; la suite de contrato de 0105 lo añade).
- `GET /api/admin/health/ingest` (superadmin en Sesión `Pwa`; si no, `403 interactive_session_required` o `403 superadmin_required`): `200 {staging: {totalBytes, freeBytes, committedBytes, minFreeBytes, warn}, openUploads: {backup, interactive}, maintenance: [{kind, lastRun?: {startedAt, finishedAt?, status}, running}]}`. `committedBytes` es lo que falta por recibir de las subidas abiertas (`SumOutstandingStagingBytesAsync`, §6.2); `warn` cuando `freeBytes − committedBytes` baja de dos veces `StagingMinFreeBytes` **(propuesta local)**. Lectura sin auditoría.
- **Implementado en 0150**: `IUploadRepository` gana `CountOpenByKindAsync()` (subidas abiertas por `Kind`: `Receiving`, `Received` y `PendingRetry`, las mismas que cuentan `GetDeviceUsageAsync` y `MaxOpenUploads*`; las `Waiting` o `Ready` no cuentan). `maintenance` lleva `expire-uploads` y `clean-staging`, en ese orden, con la última ejecución de cada uno. La denegación se audita con la acción de acceso denegado de Ingest.

## 13. Ampliaciones de E9

> **Ampliado por E9** (2026-11-11; issues [0322](../../issues/09-notificaciones/0322-detectar-el-disco-del-almacen-y-del-staging-casi-lleno.md) y [0323](../../issues/09-notificaciones/0323-publicar-los-fallos-de-los-trabajos-de-mantenimiento.md)). Eventos nuevos para los avisos del sistema de [notifications.md](notifications.md); cambios aditivos en `DeviceCloud.Ingest.Contracts`.

- **Staging casi lleno**: trabajo `CheckStagingCapacity` (cada 15 min, **propuesta local**) con la misma regla que `warn` del panel de salud (§12.11). Al entrar en aviso sin episodio abierto publica **`StagingCapacityLow(TotalBytes, FreeBytes, CommittedBytes, At)`**; el episodio se cierra cuando `freeBytes − committedBytes` supera tres veces `StagingMinFreeBytes` (histéresis, **decisión local**). Estado en `IngestCapacityAlertState(OpenSince?, LastCheckedAt)`.
- **Mantenimiento fallido**: un `IngestMaintenanceRun` que termina en `Failed` publica **`IngestMaintenanceFailed(Kind, RunId, FailedAt, ErrorCode)`**, con un código estable y sin rutas del staging.

## 14. Ampliaciones de E10

> **Ampliado por E10** (2026-11-23; issue [0398](../../issues/10-export-disco/0398-reiniciar-backup-ingest-notifications-replication-y-storage-tras-restaurar.md)). Solo la reconstrucción del servidor ([replication.md §8](replication.md#8-reconstrucción-del-servidor)); el resto de Ingest no cambia.
- Ingest no tiene tablas con secretos: sus filas viajan en el volcado, pero el **staging no** (es un fichero temporal del servidor, no va al disco de export).
- **Columnas permitidas** del catálogo ([ADR-0048](../adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md), (auditoría de coherencia, 2026-11-24; decisión del usuario D3); issue 0359): `Upload.GrantKey` (C2: `EntryId` de Backup y el intento), `Upload.StagingKey` (C3: nombre del fichero de staging, que no viaja) y `Upload.FinalizeToken` (C3: identificador interno del *lease*, que ningún cliente recibe; los pasos de reinicio caducan las subidas).
- Paso de reinicio (orden 40): toda `Upload` no terminada pasa a `Cancelled` con `CancelReason = server_restored` (subida caducada, sin eventos uno a uno) y el staging del servidor nuevo empieza vacío; el agente vuelve a crear sus subidas desde 0 (`404` en el `HEAD` de tus, [cliente-dotnet.md §5](cliente-dotnet.md#5-cliente-tus)).
