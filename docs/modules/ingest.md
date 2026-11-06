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
| Subidas desde la PWA (arrastrar ficheros al explorador) | Fuera de E4. Si E5 las necesita, reutilizará este módulo con otro tipo de concesión |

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
    Task<int> ActivateAsync(Guid correlationId, Guid quotaReservationId, CancellationToken ct);
    Task<int> CancelAsync(Guid correlationId, string reason, CancellationToken ct);              // todas las no terminales
    Task<int> CancelUploadsAsync(IReadOnlyCollection<string> uploadIds, string reason, CancellationToken ct);
}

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

Más las constantes `IngestAuditActions` (§7.4) y los eventos de §7.3. `Ingest.Application` referencia solo `Identity.Contracts`, `Storage.Contracts` y `Audit.Contracts`; **nunca** `Backup.Contracts` (test de arquitectura en 0107).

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

Todos exigen una Sesión `Device` (`403 device_session_required` para cualquier otro principal, auditado) y que la subida sea de ese Dispositivo (`404 upload_not_found` si no, sin revelar si existe; auditado como `ingest.access.denied`, agregado) **(decisión local)**, salvo las fachadas y los trabajos, que son de sistema.

| Caso de uso | Entrada | Salida | Errores | Permiso |
|---|---|---|---|---|
| `RegisterUploads` | `UploadGrant[]`, `ready` | `uploadId` por concesión | - | Sistema (Backup) |
| `ActivateUploads` / `CancelUploads` | `correlationId` o `uploadIds`, motivo | número de subidas | - | Sistema (Backup) |
| `CreateUploadResource` (tus `POST`) | `Upload-Length`, `Upload-Metadata` (`uploadId`, `runId`, `nodePath`, `sha256`, `size`, `mtime`), cuerpo opcional (*creation-with-upload*) | `201 Location: /uploads/{tusId}`, `Upload-Expires` | `400 upload_metadata_missing`, `400 upload_metadata_mismatch`, `400 upload_length_mismatch`, `404 upload_not_found`, `409 upload_not_ready`, `409 upload_in_progress` (con `Location` del recurso vivo), `410 upload_gone`, `413 file_too_large`, `429 too_many_open_uploads`, `429 device_staging_limit`, `503 staging_full` | Sesión `Device` propietaria |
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
1. `POST /uploads` con `Tus-Resumable: 1.0.0`, `DeviceCloud-Protocol: 1`, `Upload-Length` y `Upload-Metadata` con `uploadId`, `runId`, `nodePath`, `sha256`, `size` y `mtime` (base64, formato tus). **Los seis son obligatorios** (`400 upload_metadata_missing`), para que un agente que se equivoque de entrada falle aquí y no tras subir 10 GiB (decisión del usuario en [Q79](../research/04-handoff-especificador.md#preguntas-abiertas), resuelta).
2. Bloquea la subida y comprueba: que existe y es del Dispositivo (`404`); el estado (`Waiting` → `409 upload_not_ready`; `Receiving` → `409 upload_in_progress` con la `Location` del recurso vivo, para que el agente reanude; terminal → `410 upload_gone`); que `runId` = `CorrelationId`, `nodePath` (comparación ordinal exacta con la ruta que el agente envió en el manifiesto) **(decisión local)**, `sha256`, `size` y `mtime` coinciden con la concesión (`400 upload_metadata_mismatch`, con el campo); que `Upload-Length` = `Size` (`400 upload_length_mismatch`); y `Size ≤ MaxFileBytes` (`413 file_too_large`).
3. Límites del Dispositivo: recursos abiertos (`Receiving` + `Received` + `PendingRetry`) < `MaxOpenUploadsPerDevice` (`429 too_many_open_uploads`); bytes en staging del Dispositivo (suma de `Size` de esos recursos) + `Size` ≤ `MaxStagedBytesPerDevice` (`429 device_staging_limit`) (decisión del usuario en [Q77](../research/04-handoff-especificador.md#preguntas-abiertas), resuelta; cifras a revisar con S3).
4. **Reserva en el staging global** (revisión del PR #9, N11): en **una sola transacción**, que toma el bloqueo consultivo de admisión (`pg_advisory_xact_lock(IngestStagingAdmission, 0)`, R6), comprueba `espacio libre − Σ (Size − Offset) de las subidas abiertas − Size ≥ StagingMinFreeBytes`; si no, `503 staging_full` con `Retry-After`. Lo que falta por recibir de cada subida abierta queda así comprometido, de modo que muchas creaciones a la vez no pueden prometer más disco del que hay.
5. En esa **misma transacción** (con el bloqueo tomado), fija `TusResourceId`, `StagingKey`, `Offset = 0` y `Receiving`, de modo que la siguiente admisión ya cuenta esta subida (R6); tras el commit crea el fichero de staging (un fallo al crearlo devuelve la subida a `Ready`) y responde `201` con `Location` y `Upload-Expires` (= `LastActivityAt + UploadInactivityExpiry`).
6. Con `Size = 0` (fichero vacío, decisión del usuario) o con *creation-with-upload* que complete el fichero, se pasa directamente a la finalización (§6.4) en la misma petición.

### 6.3 Transferencia y reanudación
1. `PATCH /uploads/{tusId}` con `Upload-Offset` y `Content-Type: application/offset+octet-stream`. Un cuerpo de más de `MaxPatchBytes` (64 MiB) se rechaza (`413 patch_too_large`) antes de leerlo si `Content-Length` lo declara, y se corta al superarlo si no.
2. Puerta de concurrencia: como mucho `MaxConcurrentPatchesPerDevice` (4) `PATCH` en curso por Dispositivo (`429 too_many_uploads` con `Retry-After: 1`). Es la regla de «4 subidas simultáneas por Dispositivo» (decisión del usuario) **(medida sobre los `PATCH` en curso: decisión local)**.
3. Comprueba que el volumen sigue teniendo al menos `StagingMinFreeBytes` libres (otro proceso del host podría haberlo llenado; `503 staging_full`).
4. `AppendAsync(key, offset, cuerpo, min(MaxPatchBytes, Size − offset))`. Si la longitud real no es el `Upload-Offset` del cliente, `409` (tus). Si la conexión se corta, lo escrito se conserva y el agente lo descubre con `HEAD`.
5. Transacción corta: `Offset` y, si el `PATCH` escribió bytes, `LastActivityAt` (un `PATCH` vacío o un `HEAD` no cuentan como progreso, [Q82](../research/04-handoff-especificador.md#preguntas-abiertas)). Si `Offset = Size` → `Received` y finalización (§6.4) en la misma petición.
6. Como mucho una vez por `ReservationExtendInterval` (15 min, **propuesta local**) por Ejecución, prorroga la reserva de cuota (`ExtendQuotaReservationAsync`), para que una subida larga sin peticiones de Backup no la deje caducar.

### 6.4 Finalización
Decisión del usuario: el servidor recalcula el SHA-256; si no coincide, descarta el staging, la entrada queda `hash_mismatch` (tus 460) y el agente vuelve a calcular el hash y la reenvía; la Versión se crea **al completar cada subida** (hash → `StoreBlobAsync` → `CommitVersionAsync`); una Ejecución cortada conserva lo ya subido.
1. **Reclamación** (transacción corta): bloquea la subida; si está `Received` o `PendingRetry` y sin *lease* vigente, `Finalizing`, `FinalizeToken` nuevo y `FinalizeLeaseUntil = ahora + FinalizeLease` (5 min). Si otro proceso tiene el *lease*, responde `202` (estado `finalizing`). El trabajo renueva el *lease* cada minuto mientras dura. Ninguna transacción de Ingest queda abierta durante los pasos 2–6 (§6.6).
2. **Hash**: lee el staging entero y calcula SHA-256. Si la longitud no es `Size` → `Failed(size_mismatch)`. Si el hash no es el de la concesión → `HashMismatch`, borra el staging, `UploadFailed(hash_mismatch)`, auditoría `ingest.upload.hash_mismatch` y respuesta **`460`** (código de tus para *checksum mismatch*) con `code = hash_mismatch` **(si la biblioteca tus no deja fijar el estado en su evento de fin, el adaptador lo hace con su propio middleware)**.
3. **Blob**: `StoreBlobAsync(sha256, staging, size)` (reserva antes del PUT, storage.md §6.5). `Stored` o `AlreadyPresent` → sigue. `Unavailable` o `Busy` → hasta `StoreRetryAttempts` (3) reintentos con espera creciente (1, 4 y 16 s); si persiste → `PendingRetry(blob_unavailable | storage_busy)`, staging conservado, respuesta `503` con `Retry-After`; el agente reintenta con `POST /api/uploads/{uploadId}/finalize`.
4. **Comprobación previa al alta** (transacción corta): relee la subida con el `FinalizeToken`; si tiene `CancelRequested` → `Cancelled`, borra el staging y responde `410 upload_gone`. Comprueba con `IIdentityQueries.GetDeviceSummaryAsync` que el Dispositivo sigue `Active`; si no → `Cancelled(device_not_active)` y `UploadFailed(device_not_active)`.
5. **Carpetas y Versión**: `EnsureFolderPathAsync(principal, BaseNodeId, RelativeDirectory)` y `CommitVersionAsync(principal, {parent, FileName, sha256, size, sourceMTime, deviceId, quotaReservationId, reservedShareBytes})`. `Created`, `Unchanged` o `Superseded` → `Committed`; `QuotaExceeded`, `NameConflict`, `NodeInTrash`, `Denied` → `Failed(código)`; `BlobUnavailable` o `Busy` → `PendingRetry` (staging conservado).
6. **Registro** (transacción corta, condicionada al `FinalizeToken`): estado final, `Result`, `VersionId`, `NodeId`, `FinishedAt`; después borra el staging (salvo en `PendingRetry`) y publica `UploadCommitted` o `UploadFailed`. **Solo borra el staging si la actualización condicional afectó a la fila**, es decir, si su `FinalizeToken` seguía vigente: un finalizador cuyo *lease* venció y fue sustituido no borra el staging del nuevo (revisión del PR #9, N13). Lo mismo vale para el borrado del paso 2 (`HashMismatch`).
7. Respuesta del último `PATCH` o de `finalize`: `204` con `Upload-Offset` y la cabecera `DeviceCloud-Upload-Result: created|unchanged|superseded` si se confirmó; el error correspondiente si no. Si el agente perdió la respuesta, `GET /api/uploads/{uploadId}` da el resultado.

La finalización se ejecuta con un `CancellationToken` del servidor, no con el de la petición: si el agente se desconecta durante el hash o el `PUT`, el trabajo termina igual y el resultado queda consultable **(decisión local)**.

### 6.5 Intercalados de concurrencia

| # | Intercalado | Qué pasa |
|---|---|---|
| I1 | Último `PATCH` y `finalize` a la vez (el agente reintenta porque no recibió respuesta) | Solo uno obtiene el *lease* (paso 1); el otro responde `202` y el agente consulta el estado |
| I2 | Proceso caído durante la finalización | El *lease* vence; `ExpireInactiveUploads` (o el siguiente `finalize`) devuelve la subida a `Received` (si el staging existe) y el agente reintenta. `StoreBlobAsync` y `CommitVersionAsync` son idempotentes (reserva de Blob por hash; `Unchanged` por (`BlobHash`, `SourceMTime`)) |
| I3 | `CancelAsync` (Ejecución abandonada o cancelada) durante la finalización | `CancelRequested`; se respeta en el paso 4. Si la cancelación llega entre el paso 4 y el commit, la Versión se crea y se registra igualmente (backup.md §6.13, C6) |
| I4 | Hash recalculado frente al GC (`Pending`/`Deleting`) | `StoreBlobAsync` devuelve `Unavailable` mientras el GC borra ese hash; Ingest reintenta y, si sigue, `PendingRetry`. El staging no se pierde, así que el agente no tiene que volver a subir |
| I5 | Dispositivo revocado a mitad de una subida | El `PATCH` ya autenticado termina; el siguiente responde `401` (E1). Si la subida se completa, el paso 4 la cancela |
| I6 | Recurso tus caducado por inactividad mientras llega un `PATCH` | `ExpireInactiveUploads` bloquea la fila y solo caduca si `LastActivityAt` sigue vencido; el `PATCH` actualiza `LastActivityAt` antes de escribir **(decisión local)**. Si gana la caducidad, el `PATCH` recibe `404` (recurso desconocido) y el agente crea otro recurso con el mismo `uploadId` |
| I7 | Dos recursos tus para el mismo `uploadId` (el agente perdió la `Location`) | La segunda creación recibe `409 upload_in_progress` con la `Location` del primero |
| I8 | `uploadId` o `tusId` de otro Dispositivo | `404` (nunca `403`) y auditoría agregada; los dos identificadores son aleatorios de 128 bits |

### 6.6 Transacciones y bloqueos
**(decisión local)** Igual que en Backup: Ingest no mantiene una transacción de su esquema abierta mientras llama a Storage o lee y escribe el staging. La exclusión entre pasos la da el *lease* (`FinalizeToken`), no un bloqueo de fila largo. Orden dentro del esquema `ingest`: una sola fila `Upload` por transacción, salvo las operaciones por `CorrelationId`, que bloquean en orden de `UploadId`.

### 6.7 Trabajos periódicos

| Trabajo | Frecuencia (**propuesta local**) | Qué hace |
|---|---|---|
| `ExpireInactiveUploads` | cada 15 min | `Receiving` con `LastActivityAt` anterior a `UploadInactivityExpiry` (24 h, decisión del usuario) → `Ready`, staging borrado (el recurso tus responde `404` desde entonces); `Received` o `PendingRetry` sin actividad en 24 h → `Failed(finalize_timeout)` y `UploadFailed`; `Finalizing` con el *lease* vencido → `Received` (si el staging existe) o `Failed`; `Waiting` o `Ready` creadas hace más de `UploadGrantMaxAge` (7 días) → `Cancelled(grant_expired)` (N8) |
| `CleanStaging` | cada 1 h | Ficheros de staging sin subida viva (`IsStagingKeyLiveAsync`) y con la última escritura anterior a `StagingOrphanAge` (1 h) → borrados. Cubre las caídas entre crear el fichero y registrar la fila |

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

### 7.3 Eventos publicados (`DeviceCloud.Ingest.Contracts`)

| Evento | Datos | Consumidores |
|---|---|---|
| `UploadCommitted` | UploadId, CorrelationId, GrantKey, Result{Created, Unchanged, Superseded}, VersionId?, NodeId, Size | Backup (entrada y contadores) |
| `UploadFailed` | UploadId, CorrelationId, GrantKey, Code{hash_mismatch, quota_exceeded, name_conflict, node_in_trash, denied, size_mismatch, device_not_active, finalize_timeout} | Backup |

Tras el commit, sin outbox (Q36). Si se pierden, Backup consulta `IIngestQueries` al completar la Ejecución y en su reconciliación.

### 7.4 Auditoría
Constantes en `Ingest.Contracts` (`IngestAuditActions`). Nunca contenido ni rutas locales del Dispositivo.

| Acción | Cuándo | Principal |
|---|---|---|
| `ingest.upload.hash_mismatch` | Hash recalculado distinto (agregado con E3 0089: ventana corta y contador) | Dispositivo |
| `ingest.upload.metadata_mismatch` | Metadatos tus que no coinciden con la concesión (agregado) | Dispositivo |
| `ingest.upload.failed` | Fallo no transitorio al confirmar (`Details.code`) | Dispositivo |
| `ingest.access.denied` | `uploadId` o recurso tus de otro Dispositivo, o principal que no es una Sesión `Device` (agregado) | Cualquiera |

La Versión creada se audita en Storage (`storage.version.created`, una por Versión, Q43).

## 8. Ajustes

Expuestos por `IIngestSettings` (sección `Ingest`), validados al arrancar.

| Ajuste | Por defecto | Rango | Origen |
|---|---|---|---|
| `MaxFileBytes` | 10 GiB | 1 MiB–1 TiB | Usuario (propuesta local, a revisar con S3) |
| `MaxPatchBytes` | 64 MiB | 1–512 MiB | Usuario (propuesta local, a revisar con S3) |
| `UploadInactivityExpiry` | 24 h | 1 h–7 días | Usuario (propuesta local, a revisar con S3) |
| `MaxConcurrentPatchesPerDevice` | 4 | 1–32 | Usuario (propuesta local, a revisar con S3) |
| `StagingMinFreeBytes` | 5 GiB | 1–100 GiB | Usuario (propuesta local) |
| `Staging:RootPath` | `/data/staging` | - | Decisión local. En el compose del servidor va en un volumen propio: lo añade 0105 si el servidor ya está en el compose (issue 0012) o 0012 si se hace después |
| `MaxOpenUploadsPerDevice` | 8 | 1–64 | Usuario ([Q77](../research/04-handoff-especificador.md#preguntas-abiertas); propuesta local a revisar con S3) |
| `MaxStagedBytesPerDevice` | 20 GiB | 1 GiB–1 TiB | Usuario ([Q77](../research/04-handoff-especificador.md#preguntas-abiertas); propuesta local a revisar con S3) |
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
| [Q77](../research/04-handoff-especificador.md#preguntas-abiertas) | Resuelta: 8 subidas abiertas y 20 GiB de staging por Dispositivo; las cifras se revisan con S3 |
| [Q79](../research/04-handoff-especificador.md#preguntas-abiertas) | Resuelta: metadatos de ADR-0012 obligatorios en la creación (`400 upload_metadata_missing`) |
