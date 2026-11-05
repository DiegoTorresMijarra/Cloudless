---
id: 0102
titulo: Caducar reservas de cuota y recalcular lo reservado
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: S
adrs: [ADR-0004, ADR-0006]
depende_de: [0060, 0068, 0101]
estado: pendiente
---

## Contexto
Decisión del usuario: las reservas se liberan cuando la Ejecución termina **o caduca**, con recálculo y reconciliación. Backup libera sus reservas, pero Storage necesita su propia red de seguridad para que una reserva olvidada no bloquee la cuota para siempre. Ver [storage.md §6.15](../../docs/modules/storage.md#615-reservas-de-cuota-caducidad-recálculo-y-eliminación-de-espacios-e4).

## Alcance
- Trabajo `ExpireQuotaReservations` en `DeviceCloud.Jobs` (cada 15 min, propuesta local, con `IMaintenanceLock`): libera con motivo `Expired` las reservas `Active` con `ExpiresAt` vencido, una por transacción, con el orden de storage.md §6.4. Auditoría agregada `storage.quota.reservations_expired`.
- `RecomputeUsage` (0056, 0060) recalcula también `ReservedBytes` desde las reservas `Active`, bajo el bloqueo del contador, y audita la deriva con `storage.usage.drift_corrected`.
- `ProcessSpaceDeletion` (0068) libera las reservas `Active` del Espacio (motivo `SpaceDeleted`) antes de borrar su `UsageCounter`. `ReserveQuotaAsync` exige el Espacio `Active` bajo `FOR SHARE` (0101), así que no nacen reservas después; liberar y caducar toleran que falte el contador del Espacio (B4). `ReserveQuotaAsync` exige el Espacio `Active` bajo `FOR SHARE` (0101), así que no nacen reservas después; liberar y caducar toleran que falte el contador del Espacio (B4).
- `RunMaintenanceNow` admite `kind = reservations` (`POST /api/admin/storage/maintenance/reservations`).

## Fuera de alcance
- Liberación por Backup al terminar una Ejecución y su reconciliación (0119, 0123).

## Criterios de aceptación
```gherkin
Escenario: una reserva vencida se libera
  Dado una reserva Active de 50 MB con ExpiresAt hace 1 minuto
  Cuando corre ExpireQuotaReservations
  Entonces la reserva queda Released con motivo Expired, ReservedBytes baja 50 MB y se audita storage.quota.reservations_expired

Escenario: una reserva prorrogada no se libera
  Dado una reserva con ExpiresAt vencido que se prorroga con ExtendQuotaReservationAsync antes de la pasada
  Cuando corre ExpireQuotaReservations
  Entonces la reserva sigue Active

Escenario: commit y caducidad a la vez
  Dado una reserva de 10 MB que vence mientras se confirma una Versión de 10 MB con ella (gancho de pausa tras bloquear los contadores)
  Cuando terminan ambas
  Entonces ReservedBytes del contador queda en 0 y nunca es negativo

Escenario: error, deriva en lo reservado
  Dado un contador con ReservedBytes 70 MB alterado a mano y reservas Active que suman 20 MB
  Cuando corre RecomputeUsage
  Entonces ReservedBytes queda en 20 MB y se audita storage.usage.drift_corrected

Escenario: eliminar un Espacio libera sus reservas
  Dado un Espacio en Deleting con una reserva Active de R1
  Cuando ProcessSpaceDeletion termina
  Entonces la reserva queda Released con motivo SpaceDeleted y el contador del usuario descuenta lo que quedaba

Escenario: error, reservar sobre un Espacio que se está eliminando (B4)
  Dado un Espacio cuyo DELETE /api/spaces/{id} lo dejó en Deleting
  Cuando se llama a ReserveQuotaAsync para R2 en ese Espacio
  Entonces devuelve SpaceDeleting y no se crea ninguna reserva ni cambia ningún contador

Escenario: reserva y eliminación del Espacio a la vez (B4)
  Dado una ReserveQuotaAsync pausada antes de bloquear la fila Space (gancho) y un DELETE /api/spaces/{id} del mismo Espacio
  Cuando ambas terminan
  Entonces o la reserva se creó antes y ProcessSpaceDeletion la libera, o devuelve SpaceDeleting; al terminar ProcessSpaceDeletion no queda ninguna reserva Active del Espacio

Escenario: liberar sin contador del Espacio
  Dado una reserva Active de R3 cuyo UsageCounter(Space) ya no existe (borrado desde el harness)
  Cuando se libera con ReleaseQuotaReservationAsync(BackupRun, R3)
  Entonces queda Released y el contador del usuario descuenta lo que quedaba

Escenario: error, reservar sobre un Espacio que se está eliminando (B4)
  Dado un Espacio cuyo DELETE /api/spaces/{id} lo dejó en Deleting
  Cuando se llama a ReserveQuotaAsync para R2 en ese Espacio
  Entonces devuelve SpaceDeleting y no se crea ninguna reserva ni cambia ningún contador

Escenario: reserva y eliminación del Espacio a la vez (B4)
  Dado una ReserveQuotaAsync pausada antes de bloquear la fila Space (gancho) y un DELETE /api/spaces/{id} del mismo Espacio
  Cuando ambas terminan
  Entonces o la reserva se creó antes y ProcessSpaceDeletion la libera, o devuelve SpaceDeleting; al terminar ProcessSpaceDeletion no queda ninguna reserva Active del Espacio

Escenario: liberar sin contador del Espacio
  Dado una reserva Active de R3 cuyo UsageCounter(Space) ya no existe (borrado desde el harness)
  Cuando se libera con ReleaseQuotaReservationAsync(BackupRun, R3)
  Entonces queda Released y el contador del usuario descuenta lo que quedaba

Escenario: permiso denegado al lanzar la caducidad a mano
  Dado un admin
  Cuando llama a POST /api/admin/storage/maintenance/reservations
  Entonces responde 403 y se audita storage.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Trabajo de caducidad y recálculo con fakes |
| Integración | PostgreSQL con reloj controlado (`TimeProvider`): caducidad, concurrencia con commits, recálculo, eliminación de Espacio |

## Notas de diseño
- Frecuencia y auditoría agregada: propuesta y decisión locales (storage.md §6.15).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
