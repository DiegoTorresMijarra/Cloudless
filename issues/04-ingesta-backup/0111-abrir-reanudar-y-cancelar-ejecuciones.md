---
id: 0111
titulo: Abrir, reanudar y cancelar Ejecuciones
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0013, ADR-0020]
depende_de: [0110]
estado: pendiente
---

## Contexto
Decisiones del usuario: como mucho **una Ejecución activa por Job** (abrir otra devuelve la existente para reanudarla); máximo 10 Ejecuciones abiertas por Dispositivo al día. Este issue crea también el cierre común de una Ejecución que termina (cancelar subidas, liberar la reserva, evento y auditoría), que reutilizan los issues siguientes. Ver [backup.md §2.3](../../docs/modules/backup.md#23-estados-de-la-ejecución), [§6.3](../../docs/modules/backup.md#63-abrir-o-reanudar-una-ejecución) y [§6.13](../../docs/modules/backup.md#613-intercalados-de-concurrencia) (C5).

## Alcance
- `OpenRun` y `POST /api/backup/runs {jobId, trigger}`: Job del Dispositivo (`404 job_not_found`), activo (`409 job_disabled`), `DeviceRoot` activo (`409 job_target_unavailable`), `backup.manage` del Dispositivo sobre el `DeviceRoot` (`403 job_not_authorized`); devuelve la activa (`200`, `resumed`) o crea una (`201`) con `TryAddAsync`; límite diario en ventana móvil de 24 h (`429 run_limit_exceeded` con `Retry-After`); limpia «ejecutar ahora».
- `GetRun` y `GET /api/backup/runs/{id}` para el Dispositivo de la Ejecución (otro → `404 run_not_found`) y para el propietario en sesión interactiva.
- `CancelRun` y `POST /api/backup/runs/{id}/cancel` desde el agente (`{failed, reason}` → `Cancelled` o `Failed`) o desde la PWA del propietario.
- `DeleteJob` (0109) cancela la Ejecución activa (`job_deleted`).
- `RunTerminator` (componente de aplicación): fuera de la transacción de Backup e idempotente, `IIngestUploads.CancelAsync(runId)`, `ReleaseQuotaReservationAsync(BackupRun, runId)` siempre, por titular y sin comprobar antes si hay reserva (idempotente; R5), evento `BackupRunFailed` (para `Failed`, `Cancelled` y `Abandoned`) o `BackupRunCompleted`, y auditoría `backup.run.finished`.
- Auditoría `backup.run.started` (no al reanudar).
- Límite diario **atómico**: recuento e inserción en la misma transacción, serializada por Dispositivo con `pg_advisory_xact_lock(BackupDevice, hash(DeviceId))`, nivel 0 del orden de backup.md §6.14 (revisión del PR #9, N12 y R6).
- `RunTerminator` libera la reserva **por titular** (`ReleaseQuotaReservationAsync(BackupRun, runId)`) y termina fijando `CleanupCompletedAt`; el evento y la auditoría son «como mucho una vez» (Q36, N8).

## Fuera de alcance
- Lotes, cierre del plan, subidas y `complete` (0112 en adelante). Abandono por inactividad (0123). Cancelación de cualquier Ejecución por el `superadmin` en Sesión `Pwa` ([Q82](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta: 0127).

## Criterios de aceptación
```gherkin
Escenario: abrir una Ejecución
  Dado el Job "Cámara" del "Móvil" de "lucia"
  Cuando el agente llama a POST /api/backup/runs con trigger scheduled
  Entonces responde 201 con state planning y planPhase open, y se audita backup.run.started

Escenario: reanudar la Ejecución activa
  Dado una Ejecución en Planning del Job "Cámara"
  Cuando el agente vuelve a llamar a POST /api/backup/runs para ese Job
  Entonces responde 200 con la misma Ejecución y resumed true, y no cuenta para el límite diario

Escenario: dos aperturas en carrera
  Dado el Job "Cámara" sin Ejecución activa
  Cuando llegan a la vez dos POST /api/backup/runs para él
  Entonces solo hay una Ejecución activa y ambas respuestas la devuelven

Escenario: error, límite diario
  Dado el "Móvil" con 10 Ejecuciones creadas en las últimas 24 h, todas terminadas
  Cuando abre otra
  Entonces responde 429 run_limit_exceeded con Retry-After

Escenario: error, destino en la papelera
  Dado el DeviceRoot del Job enviado a la papelera con DELETE /api/nodes/{id}
  Cuando el agente abre una Ejecución
  Entonces responde 409 job_target_unavailable

Escenario: el propietario cancela desde la PWA
  Dado una Ejecución en Planning
  Cuando "lucia" llama a POST /api/backup/runs/{id}/cancel con su Sesión Pwa
  Entonces la Ejecución queda Cancelled, se publica BackupRunFailed y se audita backup.run.finished

Escenario: borrar el Job cancela su Ejecución
  Dado una Ejecución en Planning
  Cuando "lucia" llama a DELETE /api/backup/jobs/{id}
  Entonces la Ejecución queda Cancelled con endReason job_deleted

Escenario: permiso denegado, el usuario perdió backup.manage
  Dado un Job con destino en "Familia/Copias" y la ACE de "lucia" cambiada a solo read y write (repositorio de 0076 desde el harness)
  Cuando el agente abre una Ejecución
  Entonces responde 403 job_not_authorized y se audita backup.access.denied

Escenario: permiso denegado, Ejecución de otro Dispositivo
  Dado una Ejecución del "PC" de "lucia"
  Cuando el "Móvil" llama a GET /api/backup/runs/{id}
  Entonces responde 404 run_not_found y se audita backup.access.denied

Escenario: límite diario con aperturas simultáneas (N12)
  Dado el "Móvil" con 9 Ejecuciones creadas en las últimas 24 h y dos Jobs sin Ejecución activa
  Cuando abre a la vez una Ejecución de cada Job
  Entonces una responde 201 y la otra 429 run_limit_exceeded
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: cada error, reanudación, límite diario, `RunTerminator` idempotente (dos llamadas, un evento) |
| Integración | Endpoints con PostgreSQL; aperturas concurrentes (C5); cancelación desde la PWA y desde el agente |

## Notas de diseño
- El límite diario cuenta Ejecuciones creadas, no reanudadas (decisión local: ventana móvil de 24 h).
- Comprobar `backup.manage` al abrir hace que una retirada de permisos detenga el Job (decisión local, backup.md §5.1).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
