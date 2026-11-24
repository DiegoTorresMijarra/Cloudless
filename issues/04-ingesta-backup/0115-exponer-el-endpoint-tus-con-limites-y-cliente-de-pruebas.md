---
id: 0115
titulo: Exponer el endpoint tus con sus límites, un cliente de pruebas y la suite de contrato del protocolo
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0012, ADR-0017, ADR-0018]
depende_de: [0005, 0107, 0108]
estado: pendiente
---

## Contexto
ADR-0012: subidas resumibles con tus en `/uploads`, autorizadas por token. Decisiones del usuario: la creación lleva el `uploadId` de la entrada y el servidor rechaza metadatos que no coincidan con la entrada autorizada; límites (propuestas locales a revisar con S3): fichero de 10 GiB, `PATCH` de 64 MiB, caducidad a las 24 h de inactividad, 4 subidas simultáneas por Dispositivo y staging con 5 GiB libres como mínimo (`503 staging_full`). Los tests usan `HttpClient` y un cliente tus de pruebas. El spike 0005 fija la versión de `tusdotnet`. Ver [ingest.md §6.2](../../docs/modules/ingest.md#62-creación-del-recurso-tus), [§6.3](../../docs/modules/ingest.md#63-transferencia-y-reanudación) y [§7.1](../../docs/modules/ingest.md#71-tus-uploads).

## Alcance
- Adaptador tus en `DeviceCloud.Upload` con `tusdotnet` (versión de 0005 en `Directory.Packages.props`) y un almacén propio sobre los casos de uso `CreateUploadResource`, `AppendChunk`, `GetResourceOffset` y `TerminateResource`; tus 1.0.0 con `creation`, `creation-with-upload`, `expiration` y `termination`: `POST /uploads`, `PATCH /uploads/{tusId}`, `HEAD /uploads/{tusId}`, `DELETE /uploads/{tusId}` y `OPTIONS /uploads`.
- Autenticación con Sesión `Device` (`403 device_session_required` si no) y filtro de versión de 0108 (salvo `OPTIONS`).
- Creación: los metadatos obligatorios, los cinco de ADR-0012 más `uploadId` ([ADR-0047](../../docs/adr/0047-flujo-de-subida-de-e4-con-pasos-idempotentes-replan-y-uploadid.md)) (`400 upload_metadata_missing`) comparados con la concesión (`400 upload_metadata_mismatch`), `Upload-Length` = `Size`, estado (`409 upload_not_ready`, `409 upload_in_progress` con `Location`, `410 upload_gone`), `413 file_too_large`, `429 too_many_open_uploads`, `429 device_staging_limit`, y la **reserva en el staging global**, con la admisión y el paso a `Receiving` en la misma transacción que toma `pg_advisory_xact_lock(IngestStagingAdmission, 0)` (R6) (`libre − Σ (Size − Offset) de las subidas abiertas − Size ≥ StagingMinFreeBytes`, si no `503 staging_full`; revisión del PR #9, N11). Metadatos obligatorios: decisión del usuario en [Q79](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta. Como mucho 8 subidas abiertas y 20 GiB de staging por Dispositivo: decisión del usuario en [Q77](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta, a revisar con S3 (0132).
- `PATCH`: `413 patch_too_large`, puerta de 4 `PATCH` simultáneos por Dispositivo (`429 too_many_uploads`, `Retry-After`), espacio libre, offset (`409` de tus), `LastActivityAt`; al llegar a `Size`, la subida queda `Received` (la finalización llega en 0116).
- `HEAD` con `Upload-Offset`, `Upload-Length` y `Upload-Expires`; `DELETE` devuelve la subida a `Ready` y borra el staging.
- **Cliente tus de pruebas** en `tests/` sobre `HttpClient` (crear, enviar por trozos, `HEAD`, reanudar, terminar), sin dependencias nuevas.
- **Suite de contrato** `TusServerContract` en `tests/Contracts` (ingest.md §10), ejecutada contra Device Cloud y contra un `tusdotnet` con su almacén de disco por defecto.
- Auditoría `ingest.upload.metadata_mismatch` e `ingest.access.denied` (agregadas).

## Fuera de alcance
- Hash, alta de la Versión y respuesta `460` (0116). Caducidad de recursos inactivos y limpieza del staging (0124). Revisión de los límites con S3 (0132).

## Criterios de aceptación
```gherkin
Escenario: subida por trozos con reanudación
  Dado una subida Ready de 100 MiB registrada con IIngestUploads desde el harness para el "Móvil"
  Cuando el cliente tus de pruebas la crea con sus metadatos, envía 64 MiB, corta la conexión, consulta HEAD y envía el resto
  Entonces HEAD devuelve el offset de lo escrito, la subida termina en Received y el staging tiene los 100 MiB

Escenario: error, metadatos que no coinciden
  Dado una subida Ready con size 100 y sha256 H
  Cuando se crea con el metadato sha256 distinto
  Entonces responde 400 upload_metadata_mismatch nombrando sha256 y se audita ingest.upload.metadata_mismatch

Escenario: error, falta un metadato de ADR-0012 (Q79)
  Dado la misma subida
  Cuando se crea sin el metadato mtime
  Entonces responde 400 upload_metadata_missing

Escenario: la subida aún no está activa
  Dado una subida Waiting
  Cuando se crea su recurso tus
  Entonces responde 409 upload_not_ready

Escenario: recurso duplicado
  Dado una subida con un recurso tus vivo
  Cuando se vuelve a crear con el mismo uploadId
  Entonces responde 409 upload_in_progress con la Location del recurso vivo

Escenario: límites
  Dado MaxPatchBytes 64 MiB y 4 PATCH en curso del "Móvil"
  Cuando llega un quinto PATCH, o un PATCH de 65 MiB
  Entonces responde 429 too_many_uploads con Retry-After, o 413 patch_too_large

Escenario: error, staging lleno
  Dado un IUploadStagingStore de pruebas que informa de 4 GiB libres
  Cuando se crea un recurso tus
  Entonces responde 503 staging_full con Retry-After

Escenario: permiso denegado, uploadId de otro Dispositivo
  Dado una subida Ready del "PC" de "lucia"
  Cuando el "Móvil" la crea con ese uploadId
  Entonces responde 404 upload_not_found y se audita ingest.access.denied

Escenario: permiso denegado a una Sesión Pwa
  Dado "lucia" con una Sesión Pwa
  Cuando llama a POST /uploads
  Entonces responde 403 device_session_required

Escenario: dos creaciones a la vez no prometen más disco del que hay (N11)
  Dado un IUploadStagingStore de pruebas con StagingMinFreeBytes más 3 GiB libres
  Cuando se crean a la vez dos subidas de 2 GiB
  Entonces una se admite y la otra responde 503 staging_full
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso de creación, `PATCH`, `HEAD` y terminación con el fake de staging: cada error y límite |
| Contrato | `TusServerContract` contra Device Cloud y contra `tusdotnet` de referencia |
| Integración | `WebApplicationFactory` + PostgreSQL + staging en disco con el cliente tus de pruebas: reanudación, límites, Sesiones de dos Dispositivos |

## Notas de diseño
- Las 4 subidas simultáneas se miden como `PATCH` en curso por Dispositivo, con una puerta en memoria: el servidor es un único proceso (decisión local, ingest.md §6.3).
- Los metadatos son solo comprobación: la ruta, el hash, el tamaño y el `mtime` salen siempre de la concesión.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
