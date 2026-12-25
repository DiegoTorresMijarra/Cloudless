# Protocolo de backup entre agente y servidor (versión 1)

Épica: **E4 Ingesta y protocolo de backup** · ADRs: [0010](../adr/0010-agente-android-capacitor.md), [0011](../adr/0011-agente-pc-worker-service.md) (sustituido por [0031](../adr/0031-agente-pc-como-proceso-del-usuario.md)), [0012](../adr/0012-protocolo-subida-tus.md), [0013](../adr/0013-motor-backup-incremental.md), [0018](../adr/0018-exposicion-red.md) · Módulos: [backup.md](backup.md) y [ingest.md](ingest.md)

Este documento es el **contrato con los agentes** (agente PC de E6 con `DeviceCloud.Client`, plugin Kotlin de E7). Va aparte de los documentos de módulo porque lo consumen otras épicas y otros lenguajes, cruza dos módulos (Backup e Ingest) y se versiona por su cuenta **(decisión local)**. Los DTOs de este documento viven en `Shared/DeviceCloud.Contracts` (namespace `DeviceCloud.Contracts.Backup.V1`), según [Q9](../research/05-preguntas-resueltas.md#q9): solo los que consumen los clientes, sin referencias a código de servidor.

## 1. Visión general

```
Agente                                              Servidor
  │ GET  /api/backup/device/jobs  (periódico) ───────▶ Jobs, pauta, runRequested
  │ POST /api/backup/runs {jobId}  ──────────────────▶ Ejecución (nueva o la activa)
  │ POST /api/backup/runs/{id}/manifest × N lotes ───▶ unchanged | link | upload(uploadId) | error
  │ POST /api/backup/runs/{id}/plan/close  ──────────▶ 507 si no cabe · 202 linking … · 200 uploading
  │ (repetir close mientras responda 202)
  │ tus: POST /uploads, PATCH /uploads/{tusId} … ────▶ 204 · 460 hash_mismatch
  │ POST /api/backup/runs/{id}/replans (tras 460) ───▶ nueva clasificación
  │ POST /api/backup/runs/{id}/complete  ────────────▶ informe
```

El agente escanea, filtra, calcula el SHA-256 (prefiltro por tamaño y `mtime` contra su índice local, ADR-0013) y aplica la pauta. El servidor no dispara nada.

## 2. Versionado

Decisión del usuario:
- Cada petición del protocolo lleva la cabecera **`DeviceCloud-Protocol: 1`** (también las peticiones tus y las de `/api/uploads`).
- El servidor admite la **versión actual y la anterior**. Con una versión no admitida, o **sin la cabecera**, responde **`426 protocol_unsupported`** con `{code, minimum, current}` en el cuerpo, las cabeceras `DeviceCloud-Protocol-Min` y `DeviceCloud-Protocol-Max` y `Upgrade: DeviceCloud-Protocol/<current>` (RFC 9110 exige `Upgrade` en un `426`) (**ausencia de cabecera = no admitida: decisión local**).
- Excepciones: `GET /api/backup/protocol` (para negociar) y `OPTIONS /uploads` (descubrimiento tus) no exigen la cabecera.
- La cabecera y el `426` solo valen para las peticiones de una **Sesión `Device`**: las de una Sesión `Pwa` a `/uploads` y `/api/uploads/*` (subida interactiva, [ingest.md §12](ingest.md#12-subida-interactiva-desde-la-pwa-e5)) no la llevan ni reciben `426` (auditoría de coherencia, 2026-11-24, I4; issue 0108).
- Hoy la versión actual es la **1** y no hay anterior.

**Qué cambia la versión** **(decisión local)**: un cambio incompatible (quitar o renombrar un campo, cambiar un significado, un código o un límite a la baja) sube la versión y el servidor sirve las dos durante una versión. Añadir campos opcionales en las respuestas, códigos de error nuevos dentro de una familia ya documentada (los agentes tratan un código desconocido según su estado HTTP) o subir un límite no cambia la versión. ADR-0013 exige que el protocolo de manifiesto se versione para poder añadir *chunking*; ese cambio sería la versión 2.

El hash viaja como **`sha256:<64 hex en minúsculas>`** (decisión del usuario; minúsculas: decisión local). Otro algoritmo, en el futuro, usaría otro prefijo.

## 3. Autenticación y cabeceras comunes

- `Authorization: Bearer <access token>` de la **Sesión `Device`** del agente (vinculación de E1, identity.md §6.6). Una Sesión `Pwa`, `OAuthClient` o un Token reciben `403 device_session_required`.
- Un Dispositivo revocado, en `relink_required` o de un usuario desactivado recibe `401` en la siguiente petición (E1). El agente refresca con su refresh token rotatorio y descarta la respuesta de un refresco cancelado por tiempo, como fija identity.md §6.5 para E6 y E7.
- Respuestas de error en Problem Details (RFC 9457) con la extensión `code` (y `retryable` cuando aplica). `429` y `503` llevan `Retry-After`.
- Límite de peticiones: **60 por minuto por Dispositivo** en los endpoints `/api/backup/*` (decisión del usuario en [Q76](../research/05-preguntas-resueltas.md#q76), resuelta; cifra configurable). Las peticiones tus y `/api/uploads/*` tienen un límite **aparte de 600 por minuto por Dispositivo que no cuenta los `PATCH`** (los `PATCH` los acota el máximo de 4 subidas simultáneas) (decisión del usuario en [Q76](../research/05-preguntas-resueltas.md#q76), resuelta; la cifra se revisa con el spike S3).
- Solo el progreso mantiene viva una Ejecución (lotes, cierre, `replan`, `complete`, `PATCH` con bytes, `finalize`); consultar no cuenta. Una Ejecución se abandona tras 6 h sin progreso (`RunInactivityTimeout`, propuesta local) o 7 días abierta (decisión del usuario en [Q82](../research/05-preguntas-resueltas.md#q82), resuelta). El propietario del Dispositivo y el `superadmin` pueden cancelarla desde la PWA; el agente recibe `409 run_not_active` o `410 upload_gone` en su siguiente petición, como con cualquier Ejecución terminada.

## 4. Endpoints

### 4.1 `GET /api/backup/protocol`
Sin cabecera de versión. Respuesta `200`:
```json
{ "current": 1, "minimum": 1, "supported": [1],
  "limits": { "batchMaxEntries": 1000, "batchMaxBytes": 1048576, "planMaxEntries": 200000,
              "pathMaxChars": 1024, "pathMaxSegments": 64, "maxFileBytes": 10737418240,
              "maxPatchBytes": 67108864, "maxConcurrentUploads": 4, "requestsPerMinute": 60,
              "tusRequestsPerMinute": 600, "runInactivityMinutes": 360, "maxRunDays": 7 } }
```
El agente ajusta su tamaño de lote y de trozo a estos límites.

### 4.2 `GET /api/backup/device/jobs`
`If-None-Match` opcional. Respuesta `200` (o `304`) con `ETag`, que cambia cuando se crea, edita, activa, desactiva o borra cualquier Job del Dispositivo o se pide «ejecutar ahora» (hash del conjunto de Jobs, backup.md §6.2):
```json
{ "deviceId": "…", "serverTime": "2026-11-04T10:00:00.000Z",
  "jobs": [ { "id": "…", "name": "Cámara", "revision": 3, "enabled": true,
              "deviceRootNodeId": "…", "deleteMode": "propagate",
              "schedule": { "kind": "interval", "intervalMinutes": 60, "cron": null, "timeZone": "Europe/Madrid",
                            "wifiOnly": true, "chargingOnly": false },
              "sources": [ { "name": "DCIM", "clientPath": "content://…", "filters": { "include": ["**/*.jpg"], "exclude": [], "maxFileSizeBytes": null, "excludeHidden": true } } ],
              "filters": null, "runRequested": false } ] }
```
El agente **no** puede crear ni editar Jobs (`403 session_kind_not_allowed` en `/api/backup/jobs`, regla D2 de [authorization.md §15.1](authorization.md#151-error-por-tipo-de-sesión-d2)).

### 4.3 `POST /api/backup/runs`
`{ "jobId": "…", "trigger": "scheduled" | "manual" }`. Respuestas: `201` (nueva) o `200` (`"resumed": true`, la activa del Job). Cuerpo `Run`:
```json
{ "id": "…", "jobId": "…", "state": "planning", "planPhase": "open", "jobRevision": 3,
  "startedAt": "…", "acceptedBatches": 0, "acceptedEntries": 0 }
```
Errores: `404 job_not_found`, `409 job_disabled`, `409 job_target_unavailable`, `403 job_not_authorized`, `429 run_limit_exceeded`.
Al reanudar, el agente pregunta `GET /api/backup/runs/{id}` y continúa por la fase en que esté: con `planPhase: "open"` vuelve a enviar sus lotes (los ya aceptados devuelven la respuesta guardada).

### 4.4 `GET /api/backup/runs/{id}`
Estado, fase (`planPhase`: `open`, `closing`, `linking`), contadores, `endReason` y fechas. Al terminar la Ejecución viaja `planPhase: null`.

### 4.5 `POST /api/backup/runs/{id}/manifest`
Cuerpo ≤ 1 MiB, ≤ 1000 entradas entre `entries` y `deletions`:
```json
{ "batchId": "6f1c…", 
  "entries": [ { "source": "DCIM", "path": "2026/11/IMG_0001.jpg", "size": 3145728,
                 "mtime": "2026-11-03T18:22:10.123Z", "sha256": "sha256:9f86d0…" } ],
  "deletions": [ { "source": "DCIM", "path": "2025/old.jpg" } ] }
```
Respuesta `200` (en el mismo orden):
```json
{ "batchId": "6f1c…",
  "entries": [ { "index": 0, "entryId": "…", "result": "upload", "uploadId": "q3Xb…" } ],
  "deletions": [ { "index": 0, "entryId": "…", "result": "accepted" } ] }
```
- `result` de un fichero: `unchanged`, `link`, `upload` (con `uploadId`) o `error` (con `code`: `invalid_path`, `invalid_name`, `unknown_source`, `duplicate_entry`, `name_conflict`, `invalid_size`, `invalid_mtime`, `invalid_hash`, `max_depth_exceeded`). Puede llevar `warnings` (`future_mtime`).
- `result` de un borrado: `accepted` (se resuelve al cerrar el plan), `ignored_keep_mode`, `ignored_conflicts_with_file` (el plan tiene un fichero con la misma ruta normalizada: **gana el fichero**, llegue antes o después; backup.md §2.4) o `error`.
- Reenviar el mismo `batchId` con el mismo cuerpo devuelve la misma respuesta (aunque el plan esté cerrado); con otro cuerpo, `409 batch_id_reused`. Un `batchId` nuevo con el plan cerrado: `409 plan_closed`.
- Otros errores: `413 batch_too_large`, `413 plan_too_large`, `409 run_not_active`.
- `link` y `upload` son una **instantánea**: el cierre puede convertir un `link` en `upload`.

### 4.6 `POST /api/backup/runs/{id}/plan/close`
`{ "batchCount": 12, "entryCount": 11450, "deletionCount": 3 }` (lo que el agente envió, para detectar lotes perdidos).
- `409 plan_incomplete` con `{expected, received}` si no coincide.
- **`507 quota_exceeded`** si lo que hay que subir o enlazar no cabe entero (decisión del usuario): `{ "code": "quota_exceeded", "scopes": [ { "scope": "user", "requiredBytes": …, "availableBytes": …, "missingBytes": … } ] }`. La Ejecución queda `failed`; no se ha transferido nada.
- `202 { "phase": "linking", "linked": 4000, "remaining": 2500 }`: el servidor está creando las Versiones de `link` y aplicando los borrados. El agente **repite la misma petición** (con 1–5 s de espera) hasta recibir `200`.
- `200 { "phase": "uploading", "pendingUploads": 812, "convertedToUpload": 2, "deletions": { "trashed": 3, "pendingConfirmation": 0, "notFound": 0 } }`. Desde aquí se puede subir.
- Idempotente: repetirla después de `200` devuelve `200` con los mismos datos.

### 4.7 `GET /api/backup/runs/{id}/uploads`
`?cursor=&limit=` (máximo 1000). Entradas `upload` pendientes: `{ "items": [{entryId, source, path, size, sha256, uploadId}], "nextCursor": "…" | null }`; cursor inválido: `400 invalid_cursor`. Útil tras `convertedToUpload > 0` o al reanudar.

### 4.8 Subida con tus (`/uploads`)
Detalle en [ingest.md §7.1](ingest.md#71-tus-uploads).
1. `POST /uploads` con `Tus-Resumable: 1.0.0`, `DeviceCloud-Protocol: 1`, `Upload-Length: <size>` y `Upload-Metadata` con `uploadId`, `runId`, `nodePath` (`<source>/<path>`), `sha256`, `size`, `mtime` (todos obligatorios; deben coincidir con la entrada). `201` con `Location` y `Upload-Expires`.
2. `PATCH` con trozos de como mucho `maxPatchBytes`; como mucho 4 `PATCH` simultáneos por Dispositivo (`429 too_many_uploads`). Tras un corte, `HEAD` y continuar desde `Upload-Offset`.
3. El último `PATCH` finaliza: `204` con `DeviceCloud-Upload-Result: created | unchanged | superseded`, o **`460 hash_mismatch`** (ver §4.10), o `503 blob_unavailable`/`storage_busy` (reintentar `POST /api/uploads/{uploadId}/finalize` tras `Retry-After`), o un error definitivo (`507 quota_exceeded`, `409 name_conflict`, `409 node_in_trash`, `403 node_action_denied`).
4. Si se pierde la respuesta del último `PATCH`: `GET /api/uploads/{uploadId}` (estado y resultado) o `POST /api/uploads/{uploadId}/finalize` (idempotente).
5. `409 upload_not_ready` antes de que el plan llegue a `uploading`; `409 upload_in_progress` con la `Location` del recurso vivo si ya existe uno; `410 upload_gone` si la subida terminó o la Ejecución se cerró; `503 staging_full` si el servidor no tiene espacio de staging.
6. Un recurso sin actividad caduca a las 24 h (`404` desde entonces): el agente crea otro con el mismo `uploadId` y empieza desde 0.

### 4.9 `GET /api/uploads/{uploadId}` · `POST /api/uploads/{uploadId}/finalize`
Ver [ingest.md §7.2](ingest.md#72-rest).

### 4.10 `POST /api/backup/runs/{id}/replans`
Tras un `460`, el agente vuelve a calcular el hash del fichero y envía `{ "entryId": "…", "size": …, "mtime": "…", "sha256": "sha256:…" }`. Respuesta: la nueva clasificación (`unchanged`, `link` o `upload` con un `uploadId` nuevo) o `skipped` con `code: file_changing` si la entrada ya falló 3 veces (decisión del usuario): el agente la deja para la siguiente Ejecución. `409 entry_not_replannable` si la entrada no está en `hash_mismatch`. Idempotente con el mismo cuerpo.

### 4.11 `POST /api/backup/runs/{id}/complete` · `POST /api/backup/runs/{id}/cancel`
- `complete` con `{ "clientIssues": [ { "source": "DCIM", "path": "…", "code": "client_unreadable" } ] }` (opcional, como mucho 1000, códigos `client_*`). Respuesta `200` con el informe: estado (`completed` o `completed_with_errors`), `stats` e `issues` (como mucho 1000). `409 plan_not_finished` si el plan no llegó a `uploading`. Las subidas sin terminar quedan `not_uploaded` y se cancelan.
- `cancel` con `{ "failed": false, "reason": "user_stopped" }` → `cancelled`; con `"failed": true` → `failed` (`agent_reported_failure`).
- Ambos idempotentes.

## 5. Códigos de error del protocolo

| Código | HTTP | Qué hace el agente |
|---|---|---|
| `protocol_unsupported` | 426 | Dejar de sincronizar y avisar de que hay que actualizar el agente (E7: actualización del APK desde el servidor, ADR-0010) |
| `device_session_required` | 403 | Error de configuración: revincular |
| `rate_limited` | 429 | Esperar `Retry-After` |
| `run_limit_exceeded` | 429 | No abrir más Ejecuciones hasta `Retry-After` |
| `job_not_found` · `run_not_found` · `entry_not_found` · `upload_not_found` | 404 | Volver a leer los Jobs; descartar el estado local de esa Ejecución |
| `job_disabled` · `job_target_unavailable` | 409 | No ejecutar el Job; reintentar en la siguiente consulta |
| `job_not_authorized` | 403 | No ejecutar el Job (el usuario perdió `backup.manage` sobre el destino) |
| `run_not_active` · `plan_closed` · `plan_not_finished` · `plan_incomplete` | 409 | Releer la Ejecución (`GET`) y continuar por su fase; con `plan_incomplete`, reenviar los lotes que falten |
| `entry_not_replannable` | 409 | Error del agente: la entrada no está en `hash_mismatch` (§4.10); releer la Ejecución (`GET`) |
| `batch_id_reused` | 409 | Error del agente (mismo `batchId` con otro contenido): generar otro `batchId` |
| `batch_too_large` · `plan_too_large` | 413 | Partir los lotes; con `plan_too_large`, dividir el Job o el origen |
| `quota_exceeded` | 507 | Cerrar la Ejecución (ya está `failed`) y avisar al usuario con `missingBytes` |
| `space_deleting` | 409 | El Espacio de destino se está eliminando: la Ejecución ya está `failed`; no reintentar hasta que el usuario cambie el destino del Job |
| `invalid_batch` | 400 | Error del agente: lote mal formado (falta `batchId`, sin entradas ni borrados, o campos obligatorios ausentes); corregir el cliente, no reintentar igual |
| `upload_not_ready` | 409 | Esperar a que el cierre devuelva `200` |
| `upload_in_progress` | 409 | Reanudar en la `Location` devuelta |
| `upload_gone` | 410 | Descartar la subida |
| `upload_finalizing` | 409 · 202 | La subida ya está entera y se está confirmando: `409` al hacer `PATCH` o borrar el recurso; `202` en `finalize` (cuerpo `{ "state": "finalizing" }`) y en el último `PATCH`. Consultar `GET /api/uploads/{uploadId}` |
| `upload_not_received` | 409 | `finalize` de una subida sin todos sus bytes: reanudar la subida |
| `hash_mismatch` | 460 | Recalcular el hash y `replan` |
| `too_many_uploads` · `too_many_open_uploads` · `device_staging_limit` | 429 | Esperar y reintentar con menos subidas en paralelo |
| `staging_full` · `blob_unavailable` · `storage_busy` · `backup_busy` | 503 | Reintentar tras `Retry-After` (sin perder lo subido) |
| `file_too_large` · `patch_too_large` | 413 | No subir el fichero (`client_too_large`) / trozos más pequeños |
| `upload_metadata_missing` · `upload_metadata_mismatch` · `upload_length_mismatch` | 400 | Error del agente: revisar la entrada |

Los errores **por entrada** del manifiesto (§4.5) no son respuestas HTTP: van en el resultado de cada entrada.

## 6. Reglas para el agente

| Tema | Regla (decisión del usuario salvo que se indique) |
|---|---|
| Rutas | `path` relativo al origen, con `/` como separador (el agente de Windows convierte `\`), sin segmentos vacíos, `.` ni `..`; cada segmento cumple las reglas de nombres de E2 (storage.md §2.3). Como mucho 1024 caracteres y 64 niveles |
| Nombres que colisionan | Dos rutas que solo se distinguen por mayúsculas o normalización (NFC) son la misma para el servidor: la segunda recibe `name_conflict` y no se renombra |
| Enlaces simbólicos | Ni se siguen ni se guardan; el agente puede anotarlos como `client_symlink_skipped` |
| Origen inexistente (E5) | Los orígenes se escriben a mano en la PWA y el servidor solo valida su formato y rechaza las rutas UNC de Windows ([backup.md §14.3](backup.md#143-formato-de-las-rutas-de-los-orígenes), Q100). Si la ruta de un origen no existe o no se puede leer, el agente lo anota al completar la Ejecución como `client_source_not_found` (gravedad `error`, con el nombre del origen y sin la ruta) y sigue con los demás orígenes; no lo trata como borrado de todos sus ficheros |
| Permisos y atributos extendidos | No se envían ni se guardan |
| Ficheros vacíos | Admitidos (`size: 0`; la subida tus tiene `Upload-Length: 0`) |
| `mtime` | UTC, RFC 3339 con `Z` y milisegundos, tal cual lo da el sistema de ficheros. Las fechas futuras se admiten y se marcan en el informe |
| Renombrados | No se detectan: la ruta nueva es un fichero nuevo (normalmente `link`) y la antigua sigue el `DeleteMode` |
| Borrados | Solo con `deleteMode: propagate`: lista explícita de rutas borradas desde la última Ejecución correcta, en el mismo plan. Si el servidor las retiene por borrado masivo, no hay que reenviarlas |
| Ficheros que cambian | Si un fichero cambia durante la subida, el servidor responde `460`; el agente recalcula y hace `replan` (como mucho 3 veces por Ejecución) |
| Índice local | Se actualiza con el resultado de cada entrada (`unchanged`, `link` confirmado, `created`, `superseded`) al recibirlo, para que una Ejecución cortada no repita trabajo |
| Reintentos | Toda petición es idempotente (`batchId`, `close`, `replan`, `complete`, tus). Espera exponencial con jitter ante `429`/`503` y errores de red **(decisión local)** |
| Consulta periódica | `GET /api/backup/device/jobs` con `If-None-Match`; en Android, con la periodicidad de WorkManager (mínimo 15 min, ADR-0010) |
| Paralelismo | Como mucho 4 subidas tus en paralelo; un solo plan por Job |
| Primera copia enorme | Si una Ejecución llega a `MaxRunDuration` (7 días, [Q82](../research/05-preguntas-resueltas.md#q82)) sin terminar, el servidor la cierra como `abandoned` con `endReason: max_duration` y libera su reserva. Lo ya confirmado se conserva: el agente abre una Ejecución nueva y el plan siguiente sigue donde estaba (lo subido sale `unchanged`; lo que faltaba, `upload`). No es un fallo grave: el agente lo trata como «continuar» y E9 lo avisa como advertencia, no como error |

## 7. DTOs en `Shared/DeviceCloud.Contracts`

Records inmutables en `DeviceCloud.Contracts.Backup.V1`, serializados con `System.Text.Json` en *camelCase* y enumeraciones como cadenas en *snake_case* **(decisión local)**: `ProtocolInfo`, `ProtocolLimits`, `DeviceJobsResponse`, `AgentJob`, `AgentJobSource`, `AgentSchedule`, `AgentFilters`, `OpenRunRequest`, `RunDto`, `ManifestBatchRequest`, `ManifestFileEntry`, `ManifestDeletionEntry`, `ManifestBatchResponse`, `FileEntryResult`, `DeletionEntryResult`, `ClosePlanRequest`, `ClosePlanResponse`, `QuotaShortfall`, `PendingUploadDto`, `ReplanRequest`, `ReplanResponse`, `CompleteRunRequest`, `ClientIssue`, `RunReport`, `RunStats`, `RunIssueDto`, `CancelRunRequest`, `UploadStatusDto`, `ProtocolErrorCodes` (constantes), `TusMetadataKeys` (constantes) y `ProtocolHeaders` (`DeviceCloud-Protocol`, `DeviceCloud-Protocol-Min`, `DeviceCloud-Protocol-Max`, `DeviceCloud-Upload-Result`), y el tipo `ContentHash` (parseo y formato de `sha256:<hex>`). Sin lógica de servidor ni referencias a otros proyectos de la solución. Los crea el issue 0108.

## 8. Ampliaciones de E6

> **Ampliado por E6** (2026-11-09; issues 0179–0185). Todo lo de esta sección es **aditivo** dentro de la versión 1 (§2: campos opcionales nuevos en las respuestas, una cabecera opcional y endpoints nuevos que un agente antiguo no llama), así que la versión del protocolo no cambia **(decisión local)**. Lo consume el agente PC ([agente-pc.md](agente-pc.md)) con [`DeviceCloud.Client`](cliente-dotnet.md); E7 podrá usarlo igual.

### 8.1 Ajustes del Dispositivo en la respuesta de Jobs

`GET /api/backup/device/jobs` (§4.2) gana el objeto `device`:
```json
{ "deviceId": "…", "serverTime": "…",
  "device": { "uploadBandwidthLimitBytesPerSecond": 2097152 },
  "jobs": [ … ] }
```
`null` = sin límite. La `ETag` incluye la versión de los ajustes del Dispositivo, así que cambia al editarlos ([backup.md §15.1](backup.md#151-ajustes-del-dispositivo-límite-de-ancho-de-banda)). El agente aplica el límite a sus subidas tus; el servidor no lo aplica.

### 8.2 Versión del agente

Cabecera **opcional** en cada petición del agente: `DeviceCloud-Agent: <producto>/<versión> (<sistema>; <arquitectura>)`, por ejemplo `devicecloud-agent-pc/1.4.2 (windows; x64)` **(formato: decisión local)**.
- `<producto>` ∈ {`devicecloud-agent-pc`, `devicecloud-android`}; `<versión>` SemVer 2.0 sin metadatos de compilación; `<sistema>` ∈ {`windows`, `linux`, `android`}; `<arquitectura>` ∈ {`x64`, `arm64`}, y además {`arm`, `x86`} solo para `devicecloud-android` ([§9.1](#91-versión-del-agente-y-catálogo)). Como mucho 128 caracteres.
- Una cabecera mal formada **se ignora** (no es un error del protocolo: no puede impedir que un agente funcione) y se registra en el log del servidor como aviso, como mucho una vez por hora y Dispositivo.
- El servidor la guarda con la última conexión del Dispositivo ([backup.md §15.2](backup.md#152-versión-del-agente)) y la PWA la muestra.

### 8.3 Restauración (ADR-0032)

Endpoints de la Sesión `Device` con `DeviceCloud-Protocol: 1`, solo lectura, limitados a los `DeviceRoot` **activos** del propio Dispositivo. Un Nodo o una Versión fuera de ellos, sin `read`/`history`, o en la papelera sin `includeTrash`, responde `404` (nunca `403`), sin revelar si existe, y se audita `backup.access.denied` (agregado). Detalle del lado servidor en [backup.md §15.4](backup.md#154-restauración-desde-el-agente).

Con la decisión del usuario U1 (2026-11-09, revisión del PR #14), estos endpoints y los del protocolo de backup son **lo único** que puede usar una Sesión `Device`, además de `/connect/token`, `/connect/revoke`, `POST /api/devices/me/unlink` y el catálogo de versiones (§8.5): la API REST de Nodos y Storage le responde `403 session_kind_not_allowed` ([authorization.md §15](authorization.md#15-ampliaciones-de-e6)).

> **Ampliado por [ADR-0039](../adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md) y [ADR-0041](../adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md)**: además, la Sesión `Device` usa el *feed* de avisos del canal Android de su propio Dispositivo (E9) y las rutas del export en el PC, `/api/replication/device/*` (E10). Nota de la auditoría de coherencia del 2026-11-24 (I12).

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/backup/device/restore/roots` | - | `200 {roots: [{nodeId, name, spaceId, spaceName, spaceKind}]}` | `403 device_session_required` |
| `POST /api/backup/device/restore/listing` | `{rootNodeId, path, recursive, at?, includeTrash?, cursor?, limit?}` (`path` relativo al `DeviceRoot` con `/`, `""` = el propio `DeviceRoot`; `limit` ≤ 1000; `includeTrash` por defecto `false`) | `200 {base: {nodeId, kind, path}, items: [{nodeId, relativePath, kind, size?, sha256?, sourceMTime?, versionId?, versionCount?, trashed, trashedAt?}], nextCursor}` | `400 invalid_path`, `400 invalid_cursor`, `400 invalid_at`, `404 node_not_found` |
| `GET /api/backup/device/restore/files/{nodeId}/versions` | `?includeTrash=` | `200 {nodeId, path, trashed, versions: [{versionId, size, sha256, sourceMTime, uploadedAt, isCurrent, deviceId}]}` | `400 not_a_file`, `404 node_not_found` |
| `GET /api/backup/device/restore/content/{versionId}` | `Range` opcional | `200`/`206` `application/octet-stream`, `ETag: "sha256:<hex>"`, `Content-Length`, `X-Content-Type-Options: nosniff` | `404 version_not_found`, `416 range_not_satisfiable`, `429 too_many_downloads`, `429 rate_limited`, `500 blob_missing` |

- **Listado**: sin `recursive`, los hijos directos de `path` (carpetas y ficheros); con `recursive`, todo el subárbol aplanado en orden estable (carpetas antes que su contenido), incluidas las carpetas vacías. Solo Nodos activos legibles; una carpeta sin `read` corta su subárbol (regla de [storage.md §12.2](storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55)). `versionId`, `size`, `sha256` y `sourceMTime` son los de la Versión **actual** o, con `at`, los de la Versión que era la actual en esa fecha (la de clave de orden mayor entre las subidas hasta `at`); un `File` sin ninguna Versión hasta `at` no aparece. Si `path` es un `File`, la respuesta lo lista solo a él.
- **Papelera** (decisión del usuario U2, 2026-11-09; resuelve Q103): con `includeTrash`, el listado incluye también los Nodos en la papelera que cuelgan de los `DeviceRoot` activos del Dispositivo (marcados `trashed`), y sus Versiones y su contenido se pueden leer. Es **solo lectura**: nada sale de la papelera en el servidor. Un `DeviceRoot` que está él mismo en la papelera no se lista. El contenido de una Versión de un Nodo en la papelera se descarga por el mismo endpoint (la Versión identifica el Nodo; Backup comprueba que cuelga de un `DeviceRoot` activo).
- **Versiones** de un `File` (como `GET /api/nodes/{id}/versions`); exige `history` para listar las anteriores y, con solo `read`, devuelve solo la actual.
- **Contenido**: `read` para la Versión actual y `history` para las anteriores. Siempre `application/octet-stream` con `attachment` (el agente no interpreta el contenido).
- **Límites** (**propuestas locales**): el listado y las Versiones cuentan en las 60 peticiones por minuto de `/api/backup/*`; el contenido tiene un límite aparte de `RestoreRequestsPerMinute` (600 por minuto y Dispositivo) y como mucho `MaxConcurrentRestoreDownloadsPerDevice` (4) descargas a la vez (`429 too_many_downloads` con `Retry-After`). `GET /api/backup/protocol` los publica en `limits` (`restoreRequestsPerMinute`, `maxConcurrentRestoreDownloads`, aditivo).

### 8.4 Incidencias del cliente

`ClientIssueCodes` (constantes en `DeviceCloud.Contracts.Backup.V1`, aditivo) recoge los códigos `client_*` que el servidor acepta en `complete` (§4.11). E6 añade `client_source_unsupported`, `client_source_changed`, `client_source_suspicious_empty`, `client_file_locked`, `client_file_changing`, `client_cloud_placeholder_skipped`, `client_invalid_name`, `client_path_too_long` y `client_name_conflict` a los de E4 y E5 (`client_unreadable`, `client_symlink_skipped`, `client_too_large`, `client_source_not_found`). Significado en [agente-pc.md §4.10](agente-pc.md#410-incidencias-del-cliente-client_). El servidor los guarda como cualquier `client_*` y la PWA los traduce; un `client_*` desconocido se guarda y se muestra con su código.

### 8.5 Catálogo de versiones del agente

`GET /api/agent-releases` **no** exige `DeviceCloud-Protocol` (así un agente que recibe `426` puede saber qué instalar) y lo puede llamar cualquier Sesión `Pwa` o `Device`. Respuesta y descarga de paquetes (cada paquete con su firma minisign `.minisig`, decisión del usuario U3) en [backup.md §15.3](backup.md#153-catálogo-de-versiones-y-paquetes-del-agente). DTOs `AgentReleaseCatalog` y `AgentPackageDto` en `DeviceCloud.Contracts.Agent.V1`.

### 8.6 Desvincular desde el agente

`POST /api/devices/me/unlink {revoke}` con la Sesión `Device` ([identity.md §13](identity.md#13-ampliaciones-de-e6)). No exige `DeviceCloud-Protocol` (es de Identity), pero el agente la envía igual.

### 8.7 Códigos nuevos

| Código | HTTP | Qué hace el agente |
|---|---|---|
| `too_many_downloads` | 429 | Esperar `Retry-After` y descargar con menos paralelismo |
| `invalid_at` | 400 | Error de uso del CLI (fecha no válida o futura) |
| `version_not_found` | 404 | La Versión ya no existe o no es accesible: omitir el elemento |
| `not_a_file` | 400 | Error del agente: pidió Versiones de una carpeta |
| `session_kind_not_allowed` | 403 | Error del agente: llamó con su Sesión `Device` a una ruta que no es del protocolo (U1) |

## 9. Ampliaciones de E7

> **Ampliado por E7** (2026-11-10; issue 0221). Aditivo dentro de la versión 1, como §8: valores nuevos de una cabecera opcional, un código `client_*` nuevo y campos opcionales en el catálogo. La versión del protocolo no cambia. Lo consume la app Android ([app-android.md](app-android.md)) con su cliente Kotlin, que lee los mismos JSON (muestras compartidas en `tests/Fixtures/protocol-v1/`, issue 0225).

### 9.1 Versión del agente y catálogo

`DeviceCloud-Agent: devicecloud-android/<versión> (android; <arm64|x64|arm|x86>)` ([backup.md §16.1](backup.md#161-versión-del-agente)). El APK aparece en el catálogo (§8.5) con `arch: "universal"`, `kind: "apk"` y los campos opcionales `androidVersionCode`, `androidMinSdk` y `signingCertificateSha256` ([backup.md §16.2](backup.md#162-la-app-android-en-el-catálogo)).

### 9.2 Incidencias del cliente

`client_source_access_lost`: el agente perdió el permiso sobre el origen (en Android, árbol SAF revocado, permiso de medios denegado o parcial, o acceso a todos los archivos retirado). Como `client_source_not_found`: gravedad `error`, con el nombre del origen y sin la ruta, y **sin** borrados de ese origen en la Ejecución.

### 9.3 Reglas para la app Android

Las de §6, con estas precisiones ([app-android.md §4](app-android.md#4-orígenes)):
- `clientPath` sigue el formato Android de [backup.md §14.3](backup.md#143-formato-de-las-rutas-de-los-orígenes): la URI de un árbol SAF, la URI de un **documento SAF** (fichero suelto, decisión del usuario U3 del 2026-11-10), una ruta absoluta de carpeta o de fichero (acceso a todos los archivos) o el origen especial **`content://media/external/file`** («Cámara y galería»). El servidor y la PWA lo guardan **byte a byte**, sin decodificar ni normalizar la URI. En un fichero suelto, `path` es su nombre.
- En el origen «Cámara y galería», `path` es `interno/<RELATIVE_PATH><DISPLAY_NAME>` o `sd-<volumen>/<RELATIVE_PATH><DISPLAY_NAME>`, y `mtime` tiene precisión de segundos (`DATE_MODIFIED` de MediaStore, enviado con `.000Z`).
- La consulta periódica de Jobs sigue la periodicidad de WorkManager (15 min como mínimo); «Ejecutar ahora» desde la PWA llega en la siguiente consulta.

## 10. Ampliaciones de E10

> **Ampliado por E10** (2026-11-23; issues [0374](../../issues/10-export-disco/0374-abrir-a-la-sesion-device-los-destinos-y-volumenes-del-export.md), [0376](../../issues/10-export-disco/0376-abrir-ejecuciones-de-export-del-pc-con-inventario-filtrado.md) y [0377](../../issues/10-export-disco/0377-servir-el-contenido-del-export-al-agente-con-reautorizacion.md)). Export a un disco conectado al PC ([ADR-0041](../adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md)). **Aditivo** dentro de la versión 1, como §8: endpoints nuevos que un agente antiguo no llama y campos opcionales en `limits`. Lado servidor en [replication.md §10.2](replication.md#102-protocolo-del-agente-sesión-device); DTOs en `DeviceCloud.Contracts.Export.V1`.

### 10.1 Rutas de la Sesión `Device`
Con U1 de E6 (y su ampliación de E9), una Sesión `Device` puede usar además `/api/replication/device/*` y nada más de Replication (`/api/exports/*` → `403 session_kind_not_allowed`). Cabecera `DeviceCloud-Protocol: 1`; las demás Sesiones reciben `403 device_session_required`.

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/replication/device/targets` | `If-None-Match` | `200`/`304` `{targets: [{targetId, name, state, registrationId, marker?, profile: {versions, roots: [{nodeId, displayPath}]}, trigger, cron?, timeZoneId?, onConnectMinIntervalMinutes, verification: {mode, samplePercent, minFiles}, diskTrashDays, nameProfile?, diskIdentity?, runRequested}]}` con `ETag` | - |
| `PUT /api/replication/device/volumes` | `{volumes: [{volumeKey, label?, fsType, fsUuid?, totalBytes, freeBytes, removable, marker?: {targetId, registrationId, status}}]}` (≤ 32) | `204` | `400 invalid_volumes` |
| `POST /api/replication/device/targets/{id}/marker` | `{volumeKey, fsUuid?, fsType, totalBytes, nameProfile}` | `200` Destino `Active` | `404 target_not_found`, `409 target_not_pending` |
| `POST /api/replication/device/runs` | `{targetId, trigger: manual\|on_connect\|scheduled, requestId}` | `202 {runId, state}` | `404 target_not_found`, `409 target_disabled`, `409 export_run_active` (con `runId`), `429 too_many_export_runs` |
| `GET /api/replication/device/runs/{id}` | - | `200 {runId, targetId, state, endReason?, inventoryItemCount?, consistentAt?}` | `404 run_not_found` |
| `GET /api/replication/device/runs/{id}/items` | `?cursor&limit` (≤ 1000) | `200 {items: [{seq, kind, nodeId, versionId?, pathSegments, sha256?, size?, sourceMTime?, isCurrent, placement}], nextCursor}` | `404 run_not_found`, `409 export_run_not_ready`, `409 export_run_not_active`, `400 invalid_cursor` |
| `GET /api/replication/device/runs/{id}/content/{versionId}` | `Range` opcional | `200`/`206` `application/octet-stream`, `ETag: "sha256:<hex>"` | `404 content_not_in_inventory`, `404 version_not_found` (sin `read`/`history` o purgada), `416`, `429 too_many_downloads`, `429 rate_limited`, `500 blob_missing` |
| `POST /api/replication/device/runs/{id}/progress` | `{filesWritten, bytesWritten, filesSkipped}` | `204` | `409 export_run_not_active` |
| `POST /api/replication/device/runs/{id}/issues` | `{batchId, issues: [{code, severity, relativePath?, versionId?}]}` (≤ 200) | `204` | `409 export_run_not_active` |
| `POST /api/replication/device/runs/{id}/complete` | `{state: completed\|completed_with_errors\|failed\|interrupted, endReason?, stats, verification, diskFreeBytes, diskTotalBytes}` | `200` informe | `409 export_run_not_active` |
| `POST /api/replication/device/runs/{id}/cancel` | `{reason}` | `200` | `409 export_run_not_active` |

- `pathSegments` llega sin codificar (nombres de Storage); el agente aplica el perfil de nombres del disco ([replication.md §5.4](replication.md#54-nombres-y-rutas-en-el-disco)). Los antepasados que el usuario no puede leer ya vienen recortados (`Compartido/…`).
- **Límites** (**propuestas locales**): `targets`, `volumes`, `marker`, `runs`, `items`, `progress`, `issues`, `complete` y `cancel` cuentan en las 60 peticiones por minuto de `/api/backup/*`; el contenido, en `exportContentRequestsPerMinute` (600) con como mucho `maxConcurrentExportDownloads` (4) a la vez. `GET /api/backup/protocol` los publica en `limits` (aditivo).

### 10.2 Códigos nuevos

| Código | HTTP | Qué hace el agente |
|---|---|---|
| `target_not_found` | 404 | Olvidar el Destino (lo quitaron o es de otro Dispositivo) |
| `target_disabled` / `target_not_pending` | 409 | No exportar; esperar a la siguiente consulta |
| `export_run_active` | 409 | Seguir con la Ejecución activa que indica la respuesta si es suya; si no, esperar |
| `export_run_not_ready` | 409 | Esperar el inventario (consultar cada 10 s) |
| `export_run_not_active` | 409 | Parar: la Ejecución terminó (cancelada desde la PWA, interrumpida por inactividad) |
| `content_not_in_inventory` | 404 | Error del agente: pidió algo fuera del inventario |
| `too_many_export_runs` | 429 | Esperar `Retry-After` |
