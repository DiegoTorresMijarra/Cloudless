# Protocolo de backup entre agente y servidor (versión 1)

Épica: **E4 Ingesta y protocolo de backup** · ADRs: [0010](../adr/0010-agente-android-capacitor.md), [0011](../adr/0011-agente-pc-worker-service.md), [0012](../adr/0012-protocolo-subida-tus.md), [0013](../adr/0013-motor-backup-incremental.md), [0018](../adr/0018-exposicion-red.md) · Módulos: [backup.md](backup.md) y [ingest.md](ingest.md)

Este documento es el **contrato con los agentes** (agente PC de E6 con `DeviceCloud.Client`, plugin Kotlin de E7). Va aparte de los documentos de módulo porque lo consumen otras épicas y otros lenguajes, cruza dos módulos (Backup e Ingest) y se versiona por su cuenta **(decisión local)**. Los DTOs de este documento viven en `Shared/DeviceCloud.Contracts` (namespace `DeviceCloud.Contracts.Backup.V1`), según [Q9](../research/04-handoff-especificador.md#preguntas-abiertas): solo los que consumen los clientes, sin referencias a código de servidor.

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
- Hoy la versión actual es la **1** y no hay anterior.

**Qué cambia la versión** **(decisión local)**: un cambio incompatible (quitar o renombrar un campo, cambiar un significado, un código o un límite a la baja) sube la versión y el servidor sirve las dos durante una versión. Añadir campos opcionales en las respuestas, códigos de error nuevos dentro de una familia ya documentada (los agentes tratan un código desconocido según su estado HTTP) o subir un límite no cambia la versión. ADR-0013 exige que el protocolo de manifiesto se versione para poder añadir *chunking*; ese cambio sería la versión 2.

El hash viaja como **`sha256:<64 hex en minúsculas>`** (decisión del usuario; minúsculas: decisión local). Otro algoritmo, en el futuro, usaría otro prefijo.

## 3. Autenticación y cabeceras comunes

- `Authorization: Bearer <access token>` de la **Sesión `Device`** del agente (vinculación de E1, identity.md §6.6). Una Sesión `Pwa`, `OAuthClient` o un Token reciben `403 device_session_required`.
- Un Dispositivo revocado, en `relink_required` o de un usuario desactivado recibe `401` en la siguiente petición (E1). El agente refresca con su refresh token rotatorio y descarta la respuesta de un refresco cancelado por tiempo, como fija identity.md §6.5 para E6 y E7.
- Respuestas de error en Problem Details (RFC 9457) con la extensión `code` (y `retryable` cuando aplica). `429` y `503` llevan `Retry-After`.
- Límite de peticiones: **60 por minuto por Dispositivo** en los endpoints `/api/backup/*` (decisión del usuario, propuesta local configurable). Las peticiones tus y `/api/uploads/*` tienen un límite **aparte de 600 por minuto por Dispositivo que no cuenta los `PATCH`** (los `PATCH` los acota el máximo de 4 subidas simultáneas) (decisión del usuario en [Q76](../research/04-handoff-especificador.md#preguntas-abiertas), resuelta; la cifra se revisa con el spike S3).
- Solo el progreso mantiene viva una Ejecución (lotes, cierre, `replan`, `complete`, `PATCH` con bytes, `finalize`); consultar no cuenta. Una Ejecución se abandona tras 6 h sin progreso o 7 días abierta (decisión del usuario en [Q82](../research/04-handoff-especificador.md#preguntas-abiertas), resuelta). El propietario del Dispositivo y el `superadmin` pueden cancelarla desde la PWA; el agente recibe `409 run_not_active` o `410 upload_gone` en su siguiente petición, como con cualquier Ejecución terminada.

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
El agente **no** puede crear ni editar Jobs (`403 interactive_session_required` en `/api/backup/jobs`).

### 4.3 `POST /api/backup/runs`
`{ "jobId": "…", "trigger": "scheduled" | "manual" }`. Respuestas: `201` (nueva) o `200` (`"resumed": true`, la activa del Job). Cuerpo `Run`:
```json
{ "id": "…", "jobId": "…", "state": "planning", "planPhase": "open", "jobRevision": 3,
  "startedAt": "…", "acceptedBatches": 0, "acceptedEntries": 0 }
```
Errores: `404 job_not_found`, `409 job_disabled`, `409 job_target_unavailable`, `403 job_not_authorized`, `429 run_limit_exceeded`.
Al reanudar, el agente pregunta `GET /api/backup/runs/{id}` y continúa por la fase en que esté: con `planPhase: "open"` vuelve a enviar sus lotes (los ya aceptados devuelven la respuesta guardada).

### 4.4 `GET /api/backup/runs/{id}`
Estado, fase (`open`, `closing`, `linking`, `done`), contadores, `endReason` y fechas.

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
`?cursor=&limit=` (máximo 1000). Entradas `upload` pendientes: `[{entryId, source, path, size, sha256, uploadId}]`. Útil tras `convertedToUpload > 0` o al reanudar.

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
| `batch_id_reused` | 409 | Error del agente (mismo `batchId` con otro contenido): generar otro `batchId` |
| `batch_too_large` · `plan_too_large` | 413 | Partir los lotes; con `plan_too_large`, dividir el Job o el origen |
| `quota_exceeded` | 507 | Cerrar la Ejecución (ya está `failed`) y avisar al usuario con `missingBytes` |
| `upload_not_ready` | 409 | Esperar a que el cierre devuelva `200` |
| `upload_in_progress` | 409 | Reanudar en la `Location` devuelta |
| `upload_gone` | 410 | Descartar la subida |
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
| Origen inexistente (E5) | Los orígenes se escriben a mano en la PWA y el servidor solo valida su formato ([backup.md §14.3](backup.md#143-formato-de-las-rutas-de-los-orígenes)). Si la ruta de un origen no existe o no se puede leer, el agente lo anota al completar la Ejecución como `client_source_not_found` (gravedad `error`, con el nombre del origen y sin la ruta) y sigue con los demás orígenes; no lo trata como borrado de todos sus ficheros |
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
| Primera copia enorme | Si una Ejecución llega a `MaxRunDuration` (7 días, [Q82](../research/04-handoff-especificador.md#preguntas-abiertas)) sin terminar, el servidor la cierra como `abandoned` con `endReason: max_duration` y libera su reserva. Lo ya confirmado se conserva: el agente abre una Ejecución nueva y el plan siguiente sigue donde estaba (lo subido sale `unchanged`; lo que faltaba, `upload`). No es un fallo grave: el agente lo trata como «continuar» y E9 lo avisa como advertencia, no como error |

## 7. DTOs en `Shared/DeviceCloud.Contracts`

Records inmutables en `DeviceCloud.Contracts.Backup.V1`, serializados con `System.Text.Json` en *camelCase* y enumeraciones como cadenas en *snake_case* **(decisión local)**: `ProtocolInfo`, `ProtocolLimits`, `DeviceJobsResponse`, `AgentJob`, `AgentJobSource`, `AgentSchedule`, `AgentFilters`, `OpenRunRequest`, `RunDto`, `ManifestBatchRequest`, `ManifestFileEntry`, `ManifestDeletionEntry`, `ManifestBatchResponse`, `FileEntryResult`, `DeletionEntryResult`, `ClosePlanRequest`, `ClosePlanResponse`, `QuotaShortfall`, `PendingUploadDto`, `ReplanRequest`, `ReplanResponse`, `CompleteRunRequest`, `ClientIssue`, `RunReport`, `RunStats`, `RunIssueDto`, `CancelRunRequest`, `UploadStatusDto`, `ProtocolErrorCodes` (constantes), `TusMetadataKeys` (constantes) y `ProtocolHeaders` (`DeviceCloud-Protocol`, `DeviceCloud-Protocol-Min`, `DeviceCloud-Protocol-Max`, `DeviceCloud-Upload-Result`), y el tipo `ContentHash` (parseo y formato de `sha256:<hex>`). Sin lógica de servidor ni referencias a otros proyectos de la solución. Los crea el issue 0108.
