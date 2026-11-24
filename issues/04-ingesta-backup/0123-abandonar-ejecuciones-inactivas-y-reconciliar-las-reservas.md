---
id: 0123
titulo: Abandonar Ejecuciones inactivas, reconciliar las reservas y purgar las entradas antiguas
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0002, ADR-0004, ADR-0013]
depende_de: [0060, 0102, 0121, 0122]
estado: pendiente
---

## Contexto
Decisión del usuario: sin progreso durante un plazo (6 h, propuesta local del agente), la Ejecución pasa a `Abandoned`, se liberan sus reservas de cuota y caducan sus subidas. Sin outbox (Q36), Backup necesita además reconciliar las reservas de Storage y las subidas de Ingest de Ejecuciones que ya terminaron. Ver [backup.md §6.12](../../docs/modules/backup.md#612-trabajos-periódicos) y [§6.13](../../docs/modules/backup.md#613-intercalados-de-concurrencia) (C6, C15).

## Alcance
- Trabajos en `DeviceCloud.Jobs` con `IBackupMaintenanceLock` y `BackupMaintenanceRun`:
  - `AbandonInactiveRuns` (cada 15 min): Ejecuciones activas cuyo último **progreso** —`max(LastActivityAt, IIngestQueries.GetLastActivityAsync(runId))`, donde solo cuentan lotes, cierre, `replan`, `complete`, `PATCH` con bytes y `finalize`— es anterior a `RunInactivityTimeout`, o abiertas hace más de `MaxRunDuration` (7 días) → `Abandoned` (`inactive` o `max_duration`), con `RunTerminator` (decisión del usuario en [Q82](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta: solo cuenta el progreso real y `MaxRunDuration` = 7 días).
  - `ReconcileReservations` (cada hora): recorre las Ejecuciones terminales **sin `CleanupCompletedAt`** y repite la cancelación en Ingest y la liberación por titular (N8); además, `ListActiveQuotaReservationsAsync(BackupRun)` libera (motivo `Reconciled`) las de Ejecuciones terminales o inexistentes.
  - `PurgeRunEntries` (cada 24 h): borra las entradas y lotes de Ejecuciones terminadas hace más de `RunEntryRetentionDays`; conserva `Stats` y `RunIssue`.
- Prórroga de la reserva por Backup con la actividad (`ExtendQuotaReservationAsync`) con la **regla única** de backup.md §6.12: solo si le queda menos de la mitad de `RunInactivityTimeout + ReservationExpiryMargin` y como mucho una vez por `ReservationExtendInterval`; la misma que aplica Ingest (0116).
- `POST /api/admin/backup/maintenance/{kind}` (solo `superadmin` en sesión interactiva; `409 maintenance_already_running`; `kind` = `abandon-runs`, `reconcile-reservations`, `purge-run-entries`, `reconcile-devices` y `expire-pending-deletions`, de 0121 y 0122; un tipo desconocido responde `404`) y `GET /api/admin/backup/maintenance`.

## Fuera de alcance
- Caducidad de recursos tus y limpieza del staging (0124). Jobs atrasados (0125). Cancelación de una Ejecución por el `superadmin` para liberar cuota (Q82: 0127).

## Criterios de aceptación
```gherkin
Escenario: Ejecución abandonada
  Dado una Ejecución en Uploading sin actividad en Backup ni en Ingest desde hace 7 h, con una reserva y 2 subidas Receiving
  Cuando corre AbandonInactiveRuns
  Entonces queda Abandoned, la reserva queda Released, las subidas quedan Cancelled con el staging borrado y se publica BackupRunFailed

Escenario: una subida larga mantiene viva la Ejecución
  Dado una Ejecución sin peticiones de Backup desde hace 7 h pero con un PATCH hace 10 minutos
  Cuando corre AbandonInactiveRuns
  Entonces la Ejecución sigue activa

Escenario: subida que termina después del Abandoned
  Dado una finalización en curso pausada antes del alta (gancho) y la Ejecución que pasa a Abandoned
  Cuando la finalización continúa
  Entonces o la subida queda Cancelled sin Versión, o la Versión se crea con la regla normal de cuota y Stats.lateCommits suma 1; nunca se supera la cuota

Escenario: error, reserva huérfana
  Dado una Ejecución Completed cuya reserva sigue Active (liberación perdida, simulada en el harness)
  Cuando corre ReconcileReservations
  Entonces la reserva queda Released con motivo Reconciled

Escenario: purga de entradas antiguas
  Dado una Ejecución terminada hace 31 días con 500 entradas
  Cuando corre PurgeRunEntries
  Entonces sus entradas y lotes se borran y su informe sigue disponible

Escenario: permiso denegado al lanzar un trabajo a mano
  Dado un admin
  Cuando llama a POST /api/admin/backup/maintenance/abandon-runs
  Entonces responde 403 y se audita backup.access.denied

Escenario: las lecturas no mantienen viva la Ejecución (Q82)
  Dado una Ejecución sin progreso desde hace 7 h y un agente que llama a GET /api/backup/runs/{id} cada minuto
  Cuando corre AbandonInactiveRuns
  Entonces queda Abandoned con endReason inactive

Escenario: duración máxima (Q82)
  Dado una Ejecución abierta hace 8 días que sigue progresando
  Cuando corre AbandonInactiveRuns
  Entonces queda Abandoned con endReason max_duration y su reserva se libera

Escenario: limpieza interrumpida (N8)
  Dado una Ejecución Completed sin CleanupCompletedAt porque el proceso cayó tras el estado terminal
  Cuando corre ReconcileReservations
  Entonces sus subidas quedan Cancelled, su reserva Released y CleanupCompletedAt fijado

Escenario: max_duration es un aviso (R10)
  Dado una Ejecución cerrada por max_duration con 500 subidas confirmadas de 800
  Cuando se publica BackupRunFailed y el agente abre otra Ejecución con el mismo plan
  Entonces el evento lleva Severity Warning y las 500 confirmadas salen unchanged en el plan nuevo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Trabajos con fakes y reloj controlado |
| Integración | PostgreSQL + Storage + Ingest reales con `TimeProvider` controlado: abandono, actividad de Ingest, reserva huérfana, purga |

## Notas de diseño
- Intervalos y retención de entradas: propuestas locales (backup.md §9).
- Storage tiene su propia caducidad de reservas (0102) como red de seguridad.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
