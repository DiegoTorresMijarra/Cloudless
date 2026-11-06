---
id: 0127
titulo: Consultar Ejecuciones, informes y el estado de los Dispositivos desde la PWA
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0013, ADR-0023]
depende_de: [0079, 0119]
estado: pendiente
---

## Contexto
E5 necesitará la API para mostrar Jobs, Ejecuciones, informes y el panel de salud («últimos backups por dispositivo», arquitectura §7). Lectura para el propietario y, en sesión interactiva, para el `superadmin` o el `admin` que gestiona a ese usuario (decisión del usuario en [Q74](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Única excepción a «solo leen»: el `superadmin` puede **cancelar cualquier Ejecución** para liberar la cuota que retiene (decisión del usuario en [Q82](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta); el propietario del Espacio de destino no puede. Ver [backup.md §5.1](../../docs/modules/backup.md#51-permisos) y [§7.1](../../docs/modules/backup.md#71-pwa-sesión-interactiva).

## Alcance
- `ListRuns` (`GET /api/backup/jobs/{id}/runs`, paginado), `GetRun` desde la PWA, `GetRunIssues` (`GET /api/backup/runs/{id}/issues`) y `GET /api/backup/devices/{deviceId}/status`.
- `ListJobs` y `GetJob` (0109) amplían la lectura a los admins gestores con `IAdministrationScope.CanManageUserAsync`; `?userId=` de un usuario no gestionado → `403 user_not_manageable`.
- Fachada `IBackupQueries` (`GetDeviceSummaryAsync`, `ListActiveRunIdsAsync`).
- Los admins gestores **no** pueden mutar (crear, editar, confirmar borrados): `404` igual que cualquier otro usuario (0109, 0121). Al **cancelar** una Ejecución que ya pueden leer reciben `403 run_not_manageable` (decisión del agente, revisión del PR #10). El `superadmin` tampoco muta, salvo cancelar.
- **Cancelación por el `superadmin`** (Q82): en `CancelRun` (`POST /api/backup/runs/{id}/cancel`, 0111), si el principal es un usuario, se comprueba la **Sesión `Pwa` antes de buscar la Ejecución** (Token o Sesión `OAuthClient` → `403 interactive_session_required`, sin revelar si existe). El `superadmin` en Sesión `Pwa` puede cancelar cualquier Ejecución activa:
  - En un Dispositivo ajeno: `Cancelled` con `EndReason = cancelled_by_superadmin`, `RunTerminator` de 0111 (subidas canceladas, reserva liberada, `BackupRunFailed` con `Severity = Warning`), `backup.run.finished` y además `backup.run.cancelled_by_superadmin` con `SpaceId` = Espacio del `DeviceRoot` destino, `TargetId` = usuario del Dispositivo, `Details.deviceId` y `Details.reservedBytes` = lo que devuelve `ReleaseQuotaReservationAsync` (0 si ya estaba liberada; 0101).
  - En un Dispositivo suyo: cancelación normal del propietario, con su `EndReason` y sin la auditoría extra.
  - El propietario del Espacio de destino recibe `404 run_not_found`.
- A quien no es el propietario del Dispositivo se le omite `clientPath` en los Jobs (decisión local, revisión del PR #9, N17).

## Fuera de alcance
- Pantallas (E5).

## Criterios de aceptación
```gherkin
Escenario: el propietario ve sus Ejecuciones
  Dado el Job "Cámara" de "lucia" con 3 Ejecuciones
  Cuando "lucia" llama a GET /api/backup/jobs/{id}/runs
  Entonces responde 200 con las 3, de la más reciente a la más antigua, con estado y stats

Escenario: informe con incidencias
  Dado una Ejecución completed_with_errors con 2 incidencias
  Cuando "lucia" llama a GET /api/backup/runs/{id}/issues
  Entonces responde 200 con las 2, sin clientPath

Escenario: panel de estado del Dispositivo
  Dado el "Móvil" con LastContactAt y dos Jobs, uno atrasado
  Cuando "lucia" llama a GET /api/backup/devices/{deviceId}/status
  Entonces responde 200 con lastContactAt, la última Ejecución de cada Job y overdueSince

Escenario: un admin gestor lee
  Dado un admin con AdminAssignment(admin, "lucia")
  Cuando llama a GET /api/backup/jobs?userId= de "lucia"
  Entonces responde 200 con sus Jobs

Escenario: error, un admin gestor no puede cancelar
  Dado el mismo admin
  Cuando llama a POST /api/backup/runs/{id}/cancel de una Ejecución de "lucia"
  Entonces responde 403 run_not_manageable, se audita backup.access.denied y la Ejecución sigue activa

Escenario: el superadmin cancela una Ejecución ajena para liberar cuota (Q82)
  Dado una Ejecución en Uploading del "Móvil" de "lucia" con 5 GiB reservados en el Espacio "Familia" de "pablo"
  Cuando el superadmin llama a POST /api/backup/runs/{id}/cancel con su Sesión Pwa
  Entonces responde 204, la Ejecución queda Cancelled con endReason cancelled_by_superadmin, la reserva se libera, se publica BackupRunFailed con Severity Warning y se auditan backup.run.finished y backup.run.cancelled_by_superadmin con el SpaceId de "Familia", TargetId "lucia" y Details.reservedBytes 5 GiB

Escenario: el superadmin cancela una Ejecución de su propio Dispositivo
  Dado una Ejecución activa del Dispositivo "Servidor" del superadmin
  Cuando la cancela desde su Sesión Pwa
  Entonces queda Cancelled con el endReason de una cancelación normal del propietario y no se audita backup.run.cancelled_by_superadmin

Escenario: permiso denegado al superadmin sin Sesión Pwa (Q82)
  Dado la misma Ejecución y un Token del superadmin
  Cuando el Token llama a POST /api/backup/runs/{id}/cancel, o a la misma ruta con un runId que no existe
  Entonces ambas responden 403 interactive_session_required (la sesión se comprueba antes de buscar la Ejecución) y la Ejecución sigue activa

Escenario: permiso denegado al propietario del Espacio de destino (Q82)
  Dado la misma Ejecución y "pablo", propietario de "Familia", con Sesión Pwa
  Cuando llama a POST /api/backup/runs/{id}/cancel
  Entonces responde 404 run_not_found, la Ejecución sigue activa y se audita backup.access.denied

Escenario: permiso denegado a un admin que no gestiona al usuario
  Dado un admin sin asignación sobre "lucia"
  Cuando llama a GET /api/backup/jobs?userId= de "lucia"
  Entonces responde 403 user_not_manageable y se audita backup.access.denied

Escenario: el admin gestor no ve las rutas locales (N17)
  Dado un admin con AdminAssignment(admin, "lucia") y un Job de "lucia" con clientPath "/home/lucia/Fotos"
  Cuando llama a GET /api/backup/jobs/{id}
  Entonces la respuesta no incluye clientPath
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Consultas con fakes de `IAdministrationScope` |
| Integración | Endpoints con PostgreSQL y principales reales (propietario, admin gestor, admin no gestor, superadmin) |

## Notas de diseño
- Solo lectura para admins gestores y para el superadmin: decisión del usuario en Q74. La cancelación por el superadmin es la excepción de Q82; el nombre `cancelled_by_superadmin` del `EndReason`, los campos de la auditoría y `Severity = Warning` son decisiones del agente. También lo es que el admin gestor reciba `403 run_not_manageable` al cancelar en lugar de `404`: ya puede leer la Ejecución, así que el `404` no oculta nada (revisión del PR #10).
- Cancelar solo libera la reserva de esa Ejecución: el agente puede volver a abrir y reservar. Para un efecto duradero, el superadmin ajusta la cuota del Espacio o del usuario, o revoca el Dispositivo (backup.md §10, Q84).
- **Tamaño**: pasa de S a M con la cancelación por el superadmin; se queda aquí porque reutiliza `CancelRun` y `RunTerminator` de 0111 y la misma comprobación de rol que la lectura.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
