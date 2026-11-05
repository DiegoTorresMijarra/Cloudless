---
id: 0114
titulo: Crear las Versiones de link por lotes y activar las subidas
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0012, ADR-0013]
depende_de: [0113]
estado: pendiente
---

## Contexto
Decisión del usuario: tras reservar la cuota, el servidor crea las Versiones de `link` (por lotes internos) y **solo entonces** empiezan las subidas. Lo hace la propia petición de cierre, con el principal del Dispositivo, y el agente la repite mientras reciba `202` (decisión local). Ver [backup.md §6.6](../../docs/modules/backup.md#66-fase-de-enlaces-y-borrados) y [§6.13](../../docs/modules/backup.md#613-intercalados-de-concurrencia) (C7, C14, C15).

## Alcance
- Fase `Linking` dentro de `ClosePlan`: *lease* (`LinkLeaseUntil`) para que dos peticiones no trabajen a la vez; lotes internos de `LinkBatchSize` hasta agotar `LinkTimeBudget`.
- Por entrada `link`: `EnsureFolderPathAsync(principal, deviceRoot, "<Origen>/<carpetas>")` y `CommitVersionAsync` con la reserva y su parte. `Created`/`Unchanged`/`Superseded` → `Linked`; `BlobUnavailable` → conversión a `upload` con una concesión nueva en `Ready` (`GrantKey` = entrada + `:link`, idempotente) (`convertedToUpload`); `NameConflict`, `NodeInTrash`, `Denied`, `QuotaExceeded` → error por entrada; `Busy` → se reintenta en la siguiente vuelta.
- Al terminar: `IIngestUploads.ActivateAsync(runId, quotaReservationId)` (fija la reserva en las subidas registradas al clasificar, revisión del PR #9, B1) y después `Uploading`, `PlanPhase = Done`, `UploadsActivatedAt` (reintento seguro tras una caída).
- Respuestas `202 {phase: "linking", linked, remaining}` y `200 {phase: "uploading", pendingUploads, convertedToUpload}`.
- `ListPendingUploads` y `GET /api/backup/runs/{id}/uploads` (paginado, como mucho 1000).
- Prórroga de la reserva con la actividad (backup.md §6.12).

## Fuera de alcance
- Borrados en esta fase (0120 añade el paso entre los enlaces y la activación). Subidas tus (0115).

## Criterios de aceptación
```gherkin
Escenario: enlaces y paso a Uploading
  Dado una Ejecución en Linking con 3 entradas link (Blobs con Versiones de "lucia") y 2 upload, con reserva
  Cuando el agente repite POST /api/backup/runs/{id}/plan/close
  Entonces existen las 3 Versiones bajo "DCIM", la reserva baja su parte, las 2 subidas pasan a Ready y la respuesta es 200 con phase uploading y pendingUploads 2

Escenario: progreso por lotes
  Dado LinkBatchSize 2, LinkTimeBudget mínimo y 5 entradas link
  Cuando el agente cierra el plan
  Entonces recibe 202 con remaining mayor que 0 hasta que, tras repetir, recibe 200

Escenario: dos cierres a la vez
  Dado una Ejecución en Linking
  Cuando llegan dos plan/close a la vez
  Entonces solo uno crea Versiones y el otro responde 202 sin trabajar; ninguna Versión se duplica

Escenario: el Blob desaparece entre la clasificación y el enlace
  Dado una entrada link cuyo Blob pasa a Deleting antes del commit (forzado desde el harness)
  Cuando se procesa
  Entonces la entrada se convierte en upload con un uploadId nuevo en Ready y aparece en GET /api/backup/runs/{id}/uploads

Escenario: error, el origen está en la papelera
  Dado la carpeta "DCIM" del DeviceRoot enviada a la papelera con DELETE /api/nodes/{id} durante la fase
  Cuando se procesan sus entradas link
  Entonces quedan con error node_in_trash y la Ejecución sigue

Escenario: caída entre activar y pasar a Uploading
  Dado una fase que activó las subidas en Ingest y cayó antes de guardar Uploading (gancho)
  Cuando el agente repite el cierre
  Entonces la Ejecución pasa a Uploading y las subidas siguen Ready (la activación es idempotente)

Escenario: permiso denegado, el usuario perdió write
  Dado un Job con destino en "Familia/Copias" y la ACE de "lucia" cambiada a solo read y backup.manage durante la fase
  Cuando se procesan las entradas link
  Entonces quedan con error denied, no se crea ninguna Versión y se audita storage.access.denied

Escenario: con la cuota justa, ninguna subida se rechaza (B1)
  Dado "lucia" con cuota de usuario 1 GB y 700 MB usados, y un plan de 300 MB solo de subidas cerrado con reserva
  Cuando el plan pasa a Uploading y el harness confirma cada subida con CommitVersionAsync usando el QuotaReservationId y la parte que su subida tiene en Ingest (lo mismo que hará Ingest al finalizar)
  Entonces todas las subidas tienen la reserva fijada, todas se confirman, UsedBytes llega a 1 GB, ReservedBytes vuelve a 0 y ninguna devuelve QuotaExceeded
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Fase de enlaces con fakes: cada resultado de `CommitVersionAsync`, *lease*, presupuesto de tiempo |
| Integración | PostgreSQL + Storage + Ingest reales: enlaces con reserva, conversión a `upload`, cierres concurrentes, caídas simuladas |

## Notas de diseño
- Sin principal sintético en segundo plano: el trabajo lo hace la petición del agente (decisión local, backup.md §6.6). Un Dispositivo revocado deja de avanzar en su siguiente petición (`401`).
- `CommitVersionAsync` es idempotente por (`BlobHash`, `SourceMTime`): repetir un lote interno tras una caída da `Unchanged`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
