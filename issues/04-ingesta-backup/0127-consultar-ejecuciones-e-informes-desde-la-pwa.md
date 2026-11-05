---
id: 0127
titulo: Consultar Ejecuciones, informes y el estado de los Dispositivos desde la PWA
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: S
adrs: [ADR-0007, ADR-0013, ADR-0023]
depende_de: [0079, 0119]
estado: pendiente
---

## Contexto
E5 necesitará la API para mostrar Jobs, Ejecuciones, informes y el panel de salud («últimos backups por dispositivo», arquitectura §7). Lectura para el propietario y, en sesión interactiva, para el `superadmin` o el `admin` que gestiona a ese usuario ([Q74](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). Ver [backup.md §5.1](../../docs/modules/backup.md#51-permisos) y [§7.1](../../docs/modules/backup.md#71-pwa-sesión-interactiva).

## Alcance
- `ListRuns` (`GET /api/backup/jobs/{id}/runs`, paginado), `GetRun` desde la PWA, `GetRunIssues` (`GET /api/backup/runs/{id}/issues`) y `GET /api/backup/devices/{deviceId}/status`.
- `ListJobs` y `GetJob` (0109) amplían la lectura a los admins gestores con `IAdministrationScope.CanManageUserAsync`; `?userId=` de un usuario no gestionado → `403 user_not_manageable`.
- Fachada `IBackupQueries` (`GetDeviceSummaryAsync`, `ListActiveRunIdsAsync`).
- Los admins gestores **no** pueden mutar (crear, editar, cancelar, confirmar borrados): `404` igual que cualquier otro usuario.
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
  Entonces responde 404 run_not_found y la Ejecución sigue activa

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
- Solo lectura para admins gestores: propuesta por defecto de Q74.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
