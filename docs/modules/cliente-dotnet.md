# `DeviceCloud.Client` (cliente .NET del protocolo)

Épica: **E6 Agente PC** · ADRs: [0008](../adr/0008-identidad-puerto-openiddict.md), [0012](../adr/0012-protocolo-subida-tus.md), [0013](../adr/0013-motor-backup-incremental.md), [0017](../adr/0017-estrategia-testing.md), [0031](../adr/0031-agente-pc-como-proceso-del-usuario.md), [0032](../adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md) · Issues: 0187–0190 · Documentos hermanos: [agente-pc.md](agente-pc.md) y [protocolo-backup.md](protocolo-backup.md)

## 1. Responsabilidad y límites

`src/Shared/DeviceCloud.Client` es el **cliente .NET del protocolo de backup** de E4 y de sus ampliaciones de E6, sobre los DTOs de `Shared/DeviceCloud.Contracts` ([Q9](../research/05-preguntas-resueltas.md#q9): esos DTOs son los que consumen los clientes .NET). Lo usa el agente PC y queda **reutilizable** por cualquier otro cliente .NET: el export a disco en el PC (E10), herramientas de diagnóstico o el agente simulado de los tests de integración.

Hace:
- El **canal HTTP**: cabeceras del protocolo, Problem Details, reintentos, `Retry-After` y presupuesto de peticiones.
- La **credencial del Dispositivo**: vinculación, refresco rotatorio con la regla de la gracia, desvinculación.
- Las llamadas del **protocolo de backup** (Jobs, Ejecuciones, lotes, cierre, subidas pendientes, `replan`, `complete`, `cancel`), de la **restauración** y del **catálogo de versiones**.
- El **cliente tus** (creación, `PATCH` por trozos, reanudación, finalización).

No hace: escaneo, índice, pauta, decisiones de qué copiar ni almacenamiento de secretos. Para guardar la credencial recibe un puerto (`ICredentialSink`) que implementa quien lo usa. No referencia nada del agente ni del servidor (test de arquitectura, [agente-pc.md §2.2](agente-pc.md#22-reglas-de-dependencia-tests-de-arquitectura)). No depende de ninguna biblioteca fuera de .NET ([Q95](../research/05-preguntas-resueltas.md#q95), confirmada por el usuario el 2026-11-09; los paquetes que aprueba Q94 son del agente, no del cliente, [agente-pc.md §2.5](agente-pc.md#25-dependencias-aprobadas-q94)).

## 2. API pública

```csharp
public sealed record DeviceCloudClientOptions(
    IReadOnlyList<Uri> ServerUrls,              // principal y alternativas (ADR-0018); solo https salvo loopback
    string AgentProduct, string AgentVersion,   // cabecera DeviceCloud-Agent (protocolo-backup.md §8.2)
    string Platform, string Architecture,
    X509Certificate2? ExtraTrustedRoot,          // CA propia del perfil LAN; nunca desactiva la validación
    TimeSpan TokenRequestTimeout,                // 4 s por defecto (propuesta local)
    double RateBudgetFraction);                  // 0,8 por defecto (propuesta local)

// Lo implementa quien usa el cliente (el agente: ICredentialStore de agente-pc.md §2.3).
public interface ICredentialSink
{
    Task<DeviceCredential?> LoadAsync(CancellationToken ct);
    Task PersistRotatedAsync(DeviceCredential credential, CancellationToken ct);   // durable ANTES de que el cliente use el token nuevo
    Task ClearAsync(CancellationToken ct);
}

public interface IDeviceSession                 // credencial y access token en memoria
{
    Task<LinkResult> LinkAsync(Uri server, string linkCode, string deviceName, string platform, CancellationToken ct);
    Task<string> GetAccessTokenAsync(CancellationToken ct);          // refresca si hace falta (§4)
    Task UnlinkAsync(bool revoke, CancellationToken ct);             // POST /api/devices/me/unlink y ClearAsync
    DeviceSessionState State { get; }                                // None | Active | RelinkRequired | ProtocolUnsupported | CredentialNotPersisted
}

public interface IBackupProtocolClient          // protocolo-backup.md §4
{
    Task<ProtocolInfo> GetProtocolAsync(CancellationToken ct);
    Task<ConditionalResult<DeviceJobsResponse>> GetJobsAsync(string? etag, CancellationToken ct);
    Task<RunDto> OpenRunAsync(OpenRunRequest request, CancellationToken ct);
    Task<RunDto> GetRunAsync(Guid runId, CancellationToken ct);
    Task<ManifestBatchResponse> SubmitBatchAsync(Guid runId, ManifestBatchRequest batch, CancellationToken ct);
    Task<ClosePlanOutcome> ClosePlanAsync(Guid runId, ClosePlanRequest request, CancellationToken ct);   // Linking(progreso) | Uploading | QuotaExceeded | Incomplete
    IAsyncEnumerable<PendingUploadDto> ListPendingUploadsAsync(Guid runId, CancellationToken ct);
    Task<ReplanResponse> ReplanAsync(Guid runId, ReplanRequest request, CancellationToken ct);
    Task<RunReport> CompleteAsync(Guid runId, CompleteRunRequest request, CancellationToken ct);
    Task CancelAsync(Guid runId, CancelRunRequest request, CancellationToken ct);
    Task<UploadStatusDto> GetUploadAsync(string uploadId, CancellationToken ct);
    Task<UploadStatusDto> FinalizeUploadAsync(string uploadId, CancellationToken ct);
}

public interface IRestoreClient                 // protocolo-backup.md §8.3
{
    Task<IReadOnlyList<DeviceRootDto>> ListRootsAsync(CancellationToken ct);
    IAsyncEnumerable<RestoreEntryDto> ListAsync(RestoreListingRequest request, CancellationToken ct);   // pagina por cursor; includeTrash (U2)
    Task<IReadOnlyList<RestoreVersionDto>> ListVersionsAsync(Guid fileNodeId, CancellationToken ct);
    Task<IReadOnlyList<RestoreVersionDto>> ListVersionsAsync(Guid fileNodeId, bool includeTrash, CancellationToken ct);
    Task<Stream> OpenContentAsync(Guid versionId, long offset, CancellationToken ct);                    // Range; reanudable
}

public interface IAgentReleaseClient            // backup.md §15.3; no exige la cabecera de protocolo
{
    Task<AgentReleaseCatalog> GetCatalogAsync(CancellationToken ct);
}

public interface ITusUploader                   // §5
{
    Task<TusUploadOutcome> UploadAsync(TusUploadRequest request, IUploadSource source, IBandwidthLimiter limiter,
                                       IProgress<long>? progress, CancellationToken ct);
}
public interface IUploadSource     { Task<Stream> OpenAsync(long offset, CancellationToken ct); }   // uno por PATCH
public interface IBandwidthLimiter { ValueTask WaitAsync(int bytes, CancellationToken ct); }
public sealed record TusUploadRequest(string UploadId, Guid RunId, string NodePath, string Sha256, long Size, DateTimeOffset Mtime,
    long MaxPatchBytes, long ChunkMaxBytes, Uri? Location = null, Func<Uri, CancellationToken, Task>? LocationCreated = null);
public enum TusUploadResult { Created, Unchanged, Superseded, HashMismatch, Gone }
public sealed record TusUploadOutcome(TusUploadResult Result, Guid? VersionId = null);
```

`IUploadSource` abre el contenido de un fichero por desplazamiento (lo implementa el agente con su `IFileSystem`); `IBandwidthLimiter` es el limitador de cubo de fichas (`BandwidthLimiter`, con un segundo de ráfaga; `SetRate(null)` quita el límite) del límite de subida del Dispositivo ([agente-pc.md §6](agente-pc.md#6-recursos-prioridad-y-ancho-de-banda)). Los errores del protocolo se lanzan como `ProtocolException(Status, Code, Retryable, RetryAfter, Problem)`, con `code` de `ProtocolErrorCodes`; un código desconocido se trata según su estado HTTP (protocolo-backup.md §2).

## 3. Canal HTTP

Un `HttpClient` con `SocketsHttpHandler` y un `DelegatingHandler` por responsabilidad **(decisión local)**:

| Manejador | Qué hace |
|---|---|
| `ServerSelectionHandler` | Elige la URL (principal y alternativas, por orden; cambia solo ante errores de red) |
| `ProtocolHeadersHandler` | `DeviceCloud-Protocol: 1` en `/api/backup/*` (incluida la restauración, `/api/backup/device/restore/*`), `/api/replication/device/*` (export en el PC, [protocolo-backup.md §10](protocolo-backup.md#10-ampliaciones-de-e10)), `/api/uploads/*` y `/uploads` (salvo `OPTIONS`); no la lleva `/api/agent-releases` ni `/connect/*`; `DeviceCloud-Agent` en todas; `Accept: application/json` |
| `AuthenticationHandler` | `Authorization: Bearer` con `IDeviceSession.GetAccessTokenAsync`; ante `401`, un solo refresco y un solo reintento |
| `RateBudgetHandler` | Limitadores de cubo de fichas a `RateBudgetFraction` de los límites que publica `GET /api/backup/protocol`: (1) peticiones de `/api/backup/*` (60 por minuto), que cuenta también los listados y el catálogo de versiones de la restauración y todas las de `/api/replication/device/*` salvo el contenido; (2) transferencias (tus y `/api/uploads/*`, `tusRequestsPerMinute`); (3) contenido de la restauración (`restoreRequestsPerMinute`); y (4) contenido del export (`exportContentRequestsPerMinute`, §8). Cada limitador garantiza el tope en cualquier ventana de un minuto; (3) y (4) no limitan hasta que el servidor publique su límite |
| `RetryHandler` | Reintenta ante errores de red, `429` y `503` **solo** las peticiones de una lista cerrada ([agente-pc.md §13](agente-pc.md#13-reloj-red-y-servidor), revisión del PR #14, N6): los `GET` y los `POST` idempotentes del protocolo con su clave de E4 (apertura de Ejecución, lotes con el mismo `batchId`, cierre, `replans`, `complete`, `cancel`, `finalize`). Quedan **fuera** `/connect/token` (reglas de §4), `POST /api/devices/me/unlink` y tus (que reintenta el propio `ITusUploader` tras un `HEAD`). Espera `Retry-After` como mínimo, con un tope de 5 min: si pide más (por ejemplo, los 3600 s de `429 run_limit_exceeded`), no espera y devuelve el error enseguida con su `RetryAfter`, para que lo programe quien llama **(decisión local)**; si no viene, exponencial con *jitter* del 20 % (2 s → 5 min); nunca reintenta `4xx` salvo `429` |
| `ProblemDetailsHandler` | Convierte las respuestas de error en `ProtocolException`; `426` marca la sesión como `ProtocolUnsupported` y ya no se envía nada salvo el catálogo de versiones |
| `RedactionHandler` | Quita `Authorization`, `refresh_token`, `access_token`, `link_code` y los metadatos tus de los registros y trazas |

Como máximo 10 intentos por petición; cada intento, salvo `/connect/token` y tus, se abandona si en 100 s no hay respuesta **(propuesta local)**.

TLS: validación del sistema; si hay `ExtraTrustedRoot`, una cadena que termina en esa raíz también vale, **solo** para las URL configuradas (`CustomTrustStore`). No hay forma de desactivar la validación.

## 4. Credencial del Dispositivo

Reglas de [identity.md §6.5 y §6.6](identity.md#65-sesiones-y-refresh-rotatorio-con-detección-de-reutilización) aplicadas por el cliente:
- **Vincular**: `POST /connect/token` con el grant de vinculación. La credencial recibida se pasa a `ICredentialSink.PersistRotatedAsync` antes de devolver el resultado.
- **Refrescar**: serializado dentro del proceso (`SemaphoreSlim`); el access token se renueva cuando le queda menos de un tercio de `expires_in`, medido con el reloj monotónico desde que se envió la petición que lo trajo.
- **Conectividad** (N5): antes de presentar un refresh, una petición barata y sin credencial (`GET /.well-known/openid-configuration`); si no responde, no se presenta el refresh y se espera con *backoff*.
- **Fallo de conexión frente a timeout** (N5): si la petición no llegó a salir (conexión rechazada, DNS, TLS antes de enviar el cuerpo), no cuenta como intento ni abre la gracia; se reintenta con el mismo refresh cuando vuelva la conexión. Solo un timeout **después de enviar** abre la ventana de gracia.
- **Timeout**: cada petición de refresco tiene `TokenRequestTimeout`. Si se cancela después de enviarla, se **descarta** la respuesta tardía y se reintenta con el **mismo** refresh dentro de la gracia de 10 s del servidor, contada desde el primer envío (como mucho 2 reintentos, **propuesta local**). Después, espera con *backoff* y vuelve a intentarlo con el mismo refresh.
- **Rotación**: el refresh nuevo se entrega a `PersistRotatedAsync` y **solo cuando vuelve sin error** se usa el access token nuevo y se libera el semáforo. Si la persistencia falla (N4), el cliente **conserva el refresh nuevo en memoria** (R1 ya está canjeado), no hace ninguna otra petición y reintenta `PersistRotatedAsync` con espera exponencial hasta conseguirlo; mientras, `State` es `CredentialNotPersisted`.
- `400 invalid_grant` al refrescar → `RelinkRequired` (el servidor no distingue revocado y `relink_required`); ninguna petición más hasta un `LinkAsync` nuevo.
- **Esperas y fallos** (**propuesta local**): los reintentos dentro de la gracia son inmediatos; la espera de red crece de 2 s a 5 min (±20 %) y la de persistencia de 1 s a 5 min. Un certificado no válido no se reintenta: llega al llamador. `429` y `503` del endpoint de token respetan `Retry-After`. Quien cancela su llamada no cancela el refresco en curso; un `LinkAsync` interrumpe las esperas del refresco anterior.
- **Desvincular**: `POST /api/devices/me/unlink` y después `ClearAsync`. Sin reintento automático; si se repite tras una respuesta perdida, un `401` o un `409 device_not_active` cuentan como éxito (N6); también `invalid_grant`, que es lo que ve el cliente cuando el `401` le hace refrescar una Sesión ya revocada.

El cliente no sabe nada de procesos: el agente garantiza que solo un proceso lo usa a la vez ([agente-pc.md §8.2](agente-pc.md#82-coordinación-sin-puerto-bloqueo-de-instancia-y-cola-de-órdenes)).

## 5. Cliente tus

Implementación propia sobre `HttpClient` de tus 1.0.0 con las extensiones que expone el servidor (`creation`, `creation-with-upload`, `expiration`, `termination`) ([Q95](../research/05-preguntas-resueltas.md#q95), confirmada; el cliente tus de pruebas de 0115 puede pasar a usarlo):
- **Crear**: `POST /uploads` con `Upload-Length` y `Upload-Metadata` con los cinco de ADR-0012 más `uploadId` ([ADR-0047](../adr/0047-flujo-de-subida-de-e4-con-pasos-idempotentes-replan-y-uploadid.md): `runId`, `nodePath`, `sha256`, `size`, `mtime` y `uploadId`; base64 sin saltos de línea). La `Location` se entrega a `LocationCreated` antes de enviar contenido, para que el agente la guarde y la devuelva en `Location` al reanudar. Se guarda relativa (`uploads/{id}`) y solo se sigue una `Location` de una URL configurada; otra lanza `InvalidDataException` y no recibe ninguna petición.
- **Enviar**: `PATCH` con trozos de `min(maxPatchBytes, UploadChunkMaxBytes)`, `Upload-Offset` y `Content-Type: application/offset+octet-stream`, leyendo de `IUploadSource` desde el desplazamiento y pasando por el limitador de ancho de banda. Un `PATCH` sin progreso durante 60 s (sin contar la espera del limitador) se cancela y se reanuda; la respuesta del último `PATCH`, que incluye la finalización, se espera hasta 5 min **(propuesta local)**.
- **Reanudar**: `HEAD` y continuar desde `Upload-Offset`. `404` (recurso caducado a las 24 h): otro `POST` con el mismo `uploadId`, desde 0. `409 upload_in_progress`: continuar en la `Location` devuelta. `410 upload_gone`: resultado `Gone`.
- **Finalizar**: el último `PATCH` devuelve `204` con `DeviceCloud-Upload-Result` (`created`, `unchanged`, `superseded`), o `460 hash_mismatch` (resultado `HashMismatch`), o `503` (`blob_unavailable`, `storage_busy`: `POST /api/uploads/{uploadId}/finalize` tras `Retry-After`). Si se pierde la respuesta del último `PATCH`: `GET /api/uploads/{uploadId}` y `finalize` si hace falta.
- **Confirmación**: solo se informa `Created`, `Unchanged` o `Superseded` con la cabecera del último `PATCH` o con el estado `committed`; una subida completa sin resultado pasa a consultar el estado (`VersionId` solo se conoce por esa vía).
- **Reintentos** **(propuesta local)**: 5 fallos seguidos sin avanzar (red, `5xx`, respuestas incoherentes), con esperas de 1, 2, 4 y 8 s o `Retry-After`; después se lanza el último error. Los fallos de `IUploadSource` (o un contenido más corto que `Size`) no se reintentan.
- **Concurrencia**: como mucho `min(limits.maxConcurrentUploads, 4)` subidas a la vez (la controla el agente); `429 too_many_uploads` y `too_many_open_uploads` esperan `Retry-After`.

## 6. Descarga de contenido

`IRestoreClient.OpenContentAsync` pide `GET /api/backup/device/restore/content/{versionId}` con `Range: bytes=<offset>-` y comprueba que el `ETag` (hash de la Versión) no cambia entre reanudaciones; si cambia, o si el servidor no responde desde `offset`, lanza `InvalidDataException`. El cálculo y la comprobación del SHA-256 los hace el agente al escribir ([agente-pc.md §9](agente-pc.md#9-restauración)).

## 7. Tests (ADR-0017)

| Capa | Qué se prueba | Dónde |
|---|---|---|
| Unidad | Cada manejador con un `HttpMessageHandler` falso: cabeceras, mapeo de Problem Details (código conocido y desconocido), `Retry-After` en segundos y en fecha, presupuesto, `426`; credencial: refresco serializado, timeout con respuesta tardía descartada, reintento con el mismo refresh dentro de la gracia, persistencia antes de usar, fallo de persistencia, `invalid_grant` | `tests/Unit/Client` |
| Contrato | El cliente tus contra `TusServerContract` (E4, 0115) en sus dos implementaciones (Device Cloud y `tusdotnet` de referencia) | `tests/Contracts` |
| Integración | Protocolo completo contra el servidor en proceso (`WebApplicationFactory` + PostgreSQL), con Sesiones `Device` reales | `tests/Integration/Client` |
| Arquitectura | `DeviceCloud.Client` solo referencia `DeviceCloud.Contracts` y ningún paquete fuera de .NET | `tests/Architecture.Tests` |

## 8. Ampliaciones de E10

> **Ampliado por E10** (2026-11-23; issue [0378](../../issues/10-export-disco/0378-anadir-el-cliente-de-export-a-devicecloud-client.md)). El export a un disco del PC ([ADR-0041](../adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md)) usa endpoints del protocolo ([protocolo-backup.md §10](protocolo-backup.md#10-ampliaciones-de-e10)). El cliente sigue sin dependencias fuera de .NET: el formato del disco vive en la biblioteca aparte `DeviceCloud.Export.LocalDisk`, no aquí.

```csharp
public interface IExportClient                  // protocolo-backup.md §10
{
    Task<ConditionalResult<DeviceExportTargetsResponse>> GetTargetsAsync(string? etag, CancellationToken ct);
    Task ReportVolumesAsync(ReportVolumesRequest request, CancellationToken ct);
    Task ConfirmMarkerAsync(Guid targetId, ConfirmMarkerRequest request, CancellationToken ct);
    Task<ExportRunDto> OpenRunAsync(OpenExportRunRequest request, CancellationToken ct);           // idempotente por requestId
    Task<ExportRunDto> GetRunAsync(Guid runId, CancellationToken ct);
    IAsyncEnumerable<ExportItemDto> ListItemsAsync(Guid runId, CancellationToken ct);              // pagina por cursor
    Task<Stream> OpenContentAsync(Guid runId, Guid versionId, long offset, CancellationToken ct);  // Range; ETag estable
    Task SendProgressAsync(Guid runId, ExportProgressRequest request, CancellationToken ct);
    Task SendIssuesAsync(Guid runId, ExportIssuesRequest request, CancellationToken ct);
    Task CompleteAsync(Guid runId, CompleteExportRunRequest request, CancellationToken ct);
    Task CancelAsync(Guid runId, CancelExportRunRequest request, CancellationToken ct);
}
```

- `RetryHandler` añade a su lista cerrada los `GET` del export y los `POST` idempotentes (`runs` con `requestId`, `progress`, `complete`, `cancel`); `issues` lleva un `batchId` y también se reintenta. `ConfirmMarkerAsync` no se reintenta solo (lo repite el ciclo del agente).
- `RateBudgetHandler` gana un cubo para el contenido del export con `limits.exportContentRequestsPerMinute` (el cubo (4) de la tabla de manejadores); el resto de `/api/replication/device/*` comparte el cubo (1) de `/api/backup/*`.
- Tests: manejadores y mapeo de los códigos nuevos con un servidor falso (`tests/Unit/Client`); protocolo completo contra el servidor en proceso (`tests/Integration/Client`).
