---
id: 0116
titulo: Verificar el hash y crear la Versión al completar cada subida
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0012, ADR-0013]
depende_de: [0101, 0115]
estado: pendiente
---

## Contexto
Decisiones del usuario: el servidor recalcula el SHA-256; si no coincide, descarta el staging y la entrada queda `hash_mismatch` (tus 460); la Versión se crea **al completar cada subida** (hash → `StoreBlobAsync` → `CommitVersionAsync`), y una Ejecución cortada conserva lo ya subido. Un Dispositivo revocado se corta en la siguiente petición. Ver [ingest.md §6.4](../../docs/modules/ingest.md#64-finalización) y [§6.5](../../docs/modules/ingest.md#65-intercalados-de-concurrencia).

## Alcance
- Finalización en el último `PATCH` (y en *creation-with-upload* completo, incluido el fichero vacío): *lease* con `FinalizeToken` (renovado cada minuto), hash del staging, `StoreBlobAsync` con hasta 3 reintentos ante `Unavailable`/`Busy` y, si persiste, `PendingRetry` con `503` y `Retry-After`.
- Antes del alta: relee la subida (`CancelRequested` → `Cancelled`, `410 upload_gone`) y comprueba con `IIdentityQueries.GetDeviceSummaryAsync` que el Dispositivo sigue `Active` (si no, `Cancelled(device_not_active)`).
- `EnsureFolderPathAsync` y `CommitVersionAsync` con la reserva y la parte de la concesión; resultados a `Committed`, `Failed(código)` o `PendingRetry`.
- Registro condicionado al `FinalizeToken`, borrado del staging, eventos `UploadCommitted` / `UploadFailed`, auditoría `ingest.upload.hash_mismatch` (agregada) e `ingest.upload.failed`.
- Respuesta `460 hash_mismatch` (con middleware propio si la biblioteca tus no permite fijarla desde su evento de fin) y cabecera `DeviceCloud-Upload-Result` en el `204` final.
- La finalización sigue aunque el agente se desconecte (token de cancelación del servidor).
- Prórroga de la reserva de cuota con la **regla única** de backup.md §6.12 (solo si le queda menos de la mitad de `RunInactivityTimeout + ReservationExpiryMargin` y como mucho una vez por `ReservationExtendInterval`), la misma que aplica Backup (0123).
- El staging solo se borra si la actualización condicionada al `FinalizeToken` afectó a la fila: un finalizador sustituido tras vencer su *lease* no borra el staging del nuevo (revisión del PR #9, N13).

## Fuera de alcance
- `GET /api/uploads/{uploadId}` y `POST …/finalize` (0117). `replan` en Backup (0118). *Lease* vencido y caducidad de `Received`/`PendingRetry` (0124).

## Criterios de aceptación
```gherkin
Escenario: subida completa crea la Versión
  Dado una subida Ready de "DCIM/2026/c.jpg" con hash H3 y una reserva de su Ejecución (harness: ReserveQuotaAsync y RegisterAsync)
  Cuando el cliente tus de pruebas envía todos sus bytes
  Entonces el último PATCH responde 204 con DeviceCloud-Upload-Result created, existe la Versión en "DCIM/2026/c.jpg", la reserva baja su parte, el staging se borra y se publica UploadCommitted

Escenario: fichero vacío
  Dado una subida Ready de tamaño 0 con el hash del contenido vacío
  Cuando se crea con Upload-Length 0
  Entonces la creación finaliza la subida y existe un File de 0 bytes

Escenario: error, el hash no coincide
  Dado una subida Ready con hash H3
  Cuando se envían bytes cuyo SHA-256 es otro
  Entonces el último PATCH responde 460 hash_mismatch, el staging se borra, la subida queda HashMismatch, se publica UploadFailed(hash_mismatch) y se audita ingest.upload.hash_mismatch

Escenario: el GC está borrando el Blob
  Dado el Blob H3 en estado Deleting (forzado desde el harness)
  Cuando se completa la subida
  Entonces responde 503 blob_unavailable con Retry-After, la subida queda PendingRetry y el staging se conserva

Escenario: cancelada durante la finalización
  Dado una finalización en curso pausada tras el hash (gancho) y CancelAsync de su Ejecución
  Cuando la finalización continúa
  Entonces no se crea la Versión, la subida queda Cancelled y la respuesta es 410 upload_gone

Escenario: Dispositivo revocado a mitad de la subida
  Dado una subida con su último PATCH en curso y el "Móvil" revocado con POST /api/devices/{id}/revoke antes del alta (gancho)
  Cuando la finalización llega a la comprobación previa
  Entonces no se crea la Versión, la subida queda Cancelled(device_not_active) y el PATCH siguiente de ese Dispositivo responde 401

Escenario: permiso denegado, la concesión apunta fuera del alcance del Dispositivo
  Dado una concesión registrada desde el harness con BaseNodeId en una carpeta fuera de los DeviceRoot del "Móvil" (simula un fallo de Backup)
  Cuando el "Móvil" completa esa subida
  Entonces responde 403 node_action_denied, no se crea ninguna Versión, la subida queda Failed(denied) y se audita storage.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Finalización con fakes: cada resultado de `StoreBlobAsync` y `CommitVersionAsync`, *lease*, cancelación, Dispositivo inactivo |
| Integración | PostgreSQL + FileSystem + tus real: Versión creada, `460`, `PendingRetry` con un Blob en `Deleting`, cancelación y revocación con ganchos de pausa |

## Notas de diseño
- Ninguna transacción de Ingest queda abierta durante el hash, el `PUT` o el alta (ingest.md §6.6).
- La ventana entre la comprobación del Dispositivo y el alta (milisegundos) se acepta con el mismo criterio que authorization.md §5.5.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
