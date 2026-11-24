---
id: 0113
titulo: Cerrar el plan y reservar la cuota de la Ejecución
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0013]
depende_de: [0101, 0112]
estado: pendiente
---

## Contexto
Decisión del usuario (**plan completo + reserva**): el agente envía todos los lotes y cierra el plan; al cerrarlo, el servidor suma lo que hay que subir o enlazar; si no cabe entero en la cuota del Espacio y del usuario, rechaza la Ejecución antes de transferir nada (`507` indicando cuánto falta); si cabe, reserva esos bytes. Ver [backup.md §2.5](../../docs/modules/backup.md#25-reserva-de-cuota), [§6.5](../../docs/modules/backup.md#65-cierre-del-plan-y-reserva-de-cuota) y [§6.13](../../docs/modules/backup.md#613-intercalados-de-concurrencia) (C3, C4).

## Alcance
- `ClosePlan` y `POST /api/backup/runs/{id}/plan/close {batchCount, entryCount, deletionCount}`: bajo el bloqueo de la Ejecución, compara lo declarado con lo recibido (`409 plan_incomplete` con `expected` y `received`) y pasa a `Closing`.
- Suma de `ReservedShareBytes` de las entradas `link` y `upload` aceptadas (`plannedBytes`) y `ReserveQuotaAsync` con titular (`BackupRun`, `runId`) y `ExpiresAt` = ahora + `RunInactivityTimeout` + `ReservationExpiryMargin`.
- `Insufficient` → `Failed` (`quota_exceeded`), `507` con el déficit por ámbito (`scopes[]`: `scope`, `requiredBytes`, `availableBytes`, `missingBytes`), `RunTerminator` (cancela las subidas registradas, `BackupRunFailed`, auditoría).
- `Reserved` → `Linking` con `QuotaReservationId` y `ReservedBytes`; respuesta `202 {phase: "linking"}` (la fase de enlaces la completa 0114).
- Idempotencia: un cierre repetido en `Closing` recalcula la misma suma y recibe la misma reserva; en `Linking` o después responde con el estado actual.
- `Busy` de Storage → `503 backup_busy` con `Retry-After`, sin cambiar la fase. `Released` (la reserva de la Ejecución ya caducó o se liberó) → `Abandoned` (`reservation_released`) y `409 run_not_active`; `SpaceDeleting` → `Failed` (`space_deleting`) y `409 space_deleting` (revisión del PR #9, R8; el protocolo lo recoge en protocolo-backup.md §5).

## Fuera de alcance
- Crear las Versiones de `link`, activar las subidas y pasar a `Uploading` (0114). Borrados (0120).

## Criterios de aceptación
```gherkin
Escenario: Espacio de destino en eliminación al cerrar el plan
  Dado una Ejecución con el plan completo cuyo Espacio de destino está en Deleting
  Cuando el agente llama a POST /api/backup/runs/{id}/plan/close
  Entonces responde 409 space_deleting, la Ejecución queda Failed con endReason space_deleting y no se crea ninguna reserva

Escenario: cierre con cuota suficiente
  Dado una Ejecución con 2 lotes aceptados que suman 300 MB entre link y upload, y un Espacio personal sin cuota con "lucia" con cuota de usuario 1 GB y 500 MB usados
  Cuando el agente llama a POST /api/backup/runs/{id}/plan/close con batchCount 2 y los totales correctos
  Entonces responde 202 con phase linking, existe una reserva Active de 300 MB para la Ejecución y ReservedBytes del contador de "lucia" es 300 MB

Escenario: error, la Ejecución no cabe entera
  Dado "lucia" con cuota de usuario 1 GB y 900 MB usados, y un plan de 300 MB
  Cuando el agente cierra el plan
  Entonces responde 507 quota_exceeded con scope user, requiredBytes 300 MB, availableBytes 100 MB y missingBytes 200 MB; la Ejecución queda Failed, sus subidas registradas quedan Cancelled y se publica BackupRunFailed

Escenario: error, faltan lotes
  Dado una Ejecución con 2 lotes recibidos
  Cuando el agente cierra declarando batchCount 3
  Entonces responde 409 plan_incomplete con expected 3 y received 2, y el plan sigue abierto

Escenario: reintento del cierre tras una caída
  Dado un cierre que reservó la cuota y cayó antes de pasar a Linking (gancho que aborta el paso)
  Cuando el agente repite el cierre
  Entonces recibe la misma reserva (una sola por Ejecución) y la Ejecución pasa a Linking

Escenario: lote nuevo con el plan cerrado
  Dado una Ejecución en Linking
  Cuando el agente envía un lote con un batchId nuevo
  Entonces responde 409 plan_closed, y un lote ya aceptado reenviado devuelve su respuesta guardada

Escenario: solo cuentan link y upload
  Dado un plan con 100 MB unchanged, 50 MB link, 20 MB upload y una entrada con error de 10 MB
  Cuando se cierra
  Entonces la reserva es de 70 MB

Escenario: permiso denegado, cerrar la Ejecución de otro Dispositivo
  Dado una Ejecución del "PC" de "lucia"
  Cuando el "Móvil" llama a su plan/close
  Entonces responde 404 run_not_found y se audita backup.access.denied

Escenario: error, la reserva de la Ejecución ya se liberó (R8)
  Dado una Ejecución en Closing cuya reserva liberó ExpireQuotaReservations durante una caída larga
  Cuando el agente repite el cierre
  Entonces ReserveQuotaAsync devuelve Released sin crear otra reserva, la Ejecución queda Abandoned con endReason reservation_released y la respuesta es 409 run_not_active
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Cierre con fakes de Storage e Ingest: cada resultado, idempotencia, `Busy` |
| Integración | PostgreSQL + Storage real: reserva, `507` con los dos ámbitos, reintento tras caída (C3), lote frente a cierre (C4) |

## Notas de diseño
- Ninguna transacción de Backup queda abierta mientras se llama a Storage (backup.md §6.14); la fase `Closing` hace de barrera para los lotes.
- La Ejecución rechazada por cuota cuenta para el límite diario (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
