---
id: 0124
titulo: Caducar subidas inactivas y limpiar el staging huérfano
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: S
adrs: [ADR-0012]
depende_de: [0060, 0117]
estado: pendiente
---

## Contexto
ADR-0012 exige limpiar las subidas abandonadas por caducidad. Decisión del usuario: una subida inactiva caduca a las 24 h (propuesta local a revisar con S3). Además, un proceso caído puede dejar ficheros de staging sin fila o finalizaciones con el *lease* vencido. Ver [ingest.md §6.7](../../docs/modules/ingest.md#67-trabajos-periódicos) y [§6.5](../../docs/modules/ingest.md#65-intercalados-de-concurrencia) (I2, I6).

## Alcance
- `ExpireInactiveUploads` (cada 15 min, con `IIngestMaintenanceLock`): `Receiving` sin actividad en `UploadInactivityExpiry` → `Ready` con el staging borrado (el recurso tus responde `404` desde entonces); `Received` o `PendingRetry` sin actividad en 24 h → `Failed(finalize_timeout)` con `UploadFailed`; `Finalizing` con el *lease* vencido → `Received` (si el staging existe) o `Failed`; `Waiting` o `Ready` creadas hace más de `UploadGrantMaxAge` (7 días, propuesta local) → `Cancelled(grant_expired)` (revisión del PR #9, N8). Cada subida se bloquea y se vuelve a comprobar antes de cambiarla.
- `CleanStaging` (cada hora): ficheros sin subida viva y con la última escritura anterior a `StagingOrphanAge` → borrados.
- `IngestMaintenanceRun` con estadísticas.

## Fuera de alcance
- Cancelación de subidas al terminar una Ejecución (0111, 0123).

## Criterios de aceptación
```gherkin
Escenario: recurso tus caducado
  Dado una subida Receiving con su último PATCH hace 25 h
  Cuando corre ExpireInactiveUploads
  Entonces vuelve a Ready, su staging se borra y un HEAD sobre su recurso responde 404

Escenario: el agente vuelve a empezar
  Dado esa subida caducada
  Cuando el agente crea otro recurso tus con el mismo uploadId
  Entonces responde 201 y la subida empieza desde 0

Escenario: PATCH y caducidad a la vez
  Dado una subida con LastActivityAt vencido y un PATCH que llega mientras corre la caducidad (gancho de pausa)
  Cuando ambos terminan
  Entonces o el PATCH actualizó la actividad y la subida sigue Receiving, o la caducidad ganó y el PATCH recibe 404; nunca queda staging sin subida viva

Escenario: error, finalización huérfana
  Dado una subida Finalizing con el lease vencido hace 10 minutos y su staging
  Cuando corre ExpireInactiveUploads
  Entonces vuelve a Received y un POST /api/uploads/{uploadId}/finalize la completa

Escenario: staging huérfano
  Dado un fichero de staging sin fila desde hace 2 h
  Cuando corre CleanStaging
  Entonces se borra, y un staging de una subida viva no se toca

Escenario: permiso denegado, el agente no puede reactivar una subida terminada
  Dado una subida Failed(finalize_timeout)
  Cuando el agente crea un recurso tus con su uploadId
  Entonces responde 410 upload_gone

Escenario: concesión olvidada (N8)
  Dado una subida Ready registrada hace 8 días cuya Ejecución nunca la canceló
  Cuando corre ExpireInactiveUploads
  Entonces queda Cancelled con grant_expired
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Trabajos con fakes y reloj controlado |
| Integración | PostgreSQL + staging en disco con `TimeProvider` controlado: caducidad, carrera con un `PATCH`, *lease* vencido, huérfanos |

## Notas de diseño
- El `PATCH` actualiza `LastActivityAt` antes de escribir, para que la caducidad no gane a una subida activa (decisión local, ingest.md I6).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
