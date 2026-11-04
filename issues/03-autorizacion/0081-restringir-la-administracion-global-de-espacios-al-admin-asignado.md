---
id: 0081
titulo: Restringir la administración global de Espacios y cuotas al admin asignado
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0002, ADR-0023]
depende_de: [0056, 0068, 0069, 0079]
estado: pendiente
---

## Contexto
En E2, `StorageAdministrationPolicy` deja al `admin` las operaciones globales sobre Espacios y usuarios cuyo propietario tiene rol `user` ([storage.md §5.1](../../docs/modules/storage.md#51-autorización-en-e2-provisional)). E3 la pasa a `IAdministrationScope`: el admin solo administra los Espacios y usuarios que tiene asignados; sus Espacios asignados incluyen, de forma dinámica, los Espacios cuyo propietario actual es un usuario asignado, también el personal ([Q53](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Un admin que crea un Espacio queda asignado a él (decisión del usuario en [Q52](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Ver [authorization.md §12.2](../../docs/modules/authorization.md#122-storage-issues-0081-y-0082).

## Alcance
- `StorageAdministrationPolicy` usa `IAdministrationScope`:
  - `CreateSpace`: superadmin; admin si el propietario es él mismo o un usuario asignado (`403 space_not_manageable`).
  - `SetSpaceQuota` y `DeleteSpace`: `CanAdministerSpaceAsync` (`403 space_not_manageable`).
  - `SetUserQuota` y `GetUserStorage`: `CanManageUserAsync` (`403 user_not_manageable`).
  - `ReassignUserSpaces`, coherente con `ChangeSpaceOwner`: `CanManageUserAsync` sobre el origen y el destino (`403 user_not_manageable`) **y** `CanAdministerSpaceAsync` sobre cada Espacio que se reasigna (`403 space_not_manageable`); el destino nunca es el propio admin (`403 cannot_take_ownership`, Q58, resuelta), comprobado **antes** que `user_not_manageable` (el admin no está asignado a sí mismo, así que si no se mirara antes recibiría ese otro código).
- `SpaceCreated` añade `CreatedByUserId` (aditivo; storage.md §7.1).
- Manejador de `SpaceCreated` en Authorization: si el creador es admin, `AdminAssignment(admin, Space, SpaceId)` con `Origin = CreatedByAdmin` y auditoría `authorization.admin_assignment.created` (`Details.origin = created_by_admin`). Idempotente.
- Ningún llamante de `IAuthorizationService` cambia.

## Fuera de alcance
- Cambio de propietario (0082). Permisos sobre Nodos (0077, 0078).

## Criterios de aceptación
```gherkin
Escenario: el admin crea un Espacio para un usuario asignado y lo administra
  Dado "marta" con rol admin y "pablo" asignado
  Cuando crea el Espacio "Viajes" con propietario "pablo" con POST /api/spaces y después llama a PUT /api/spaces/{viajes}/quota
  Entonces ambas llamadas tienen éxito y se auditó authorization.admin_assignment.created con origin created_by_admin

Escenario: permiso denegado al crear para un usuario no asignado
  Dado "marta" con rol admin y "ana" sin asignar
  Cuando crea un Espacio con propietario "ana"
  Entonces responde 403 space_not_manageable y se audita storage.access.denied

Escenario: cuota de un Espacio no asignado
  Dado "marta" con rol admin y el Espacio "Lucía" sin asignar
  Cuando llama a PUT /api/spaces/{lucía}/quota
  Entonces responde 403 space_not_manageable

Escenario: cuota del Espacio de un usuario asignado (Q53)
  Dado "marta" con el usuario "lucia" asignado y sin asignación al Espacio "Lucía", cuya propietaria es "lucia"
  Cuando llama a PUT /api/spaces/{lucía}/quota
  Entonces responde 204; y si el superadmin cambia antes el propietario de "Lucía" a un usuario no asignado a "marta", responde 403 space_not_manageable

Escenario: eliminar un Espacio asignado
  Dado "marta" con el Espacio "Viajes" asignado
  Cuando llama a DELETE /api/spaces/{viajes} con confirmName "Viajes"
  Entonces responde 202

Escenario: reasignar hacia un usuario no asignado
  Dado "marta" con el usuario desactivado "pablo" asignado y "ana" sin asignar
  Cuando llama a POST /api/admin/users/{pablo}/spaces/reassign con toUserId "ana"
  Entonces responde 403 user_not_manageable y nada cambia

Escenario: reasignar los Espacios de un usuario asignado, incluido el personal (Q53, Q67)
  Dado "marta" con los usuarios "pablo" (desactivado) y "nuria" asignados, sin ninguna asignación de Espacio
  Cuando llama a POST /api/admin/users/{pablo}/spaces/reassign con toUserId "nuria"
  Entonces responde 200 con el Espacio personal de "pablo" y sus demás Espacios en reassignedSpaceIds: cuentan como asignados a "marta" porque su propietario "pablo" le está asignado

Escenario: reasignar a sí mismo
  Dado "marta" con rol admin y el usuario desactivado "pablo" asignado
  Cuando llama a POST /api/admin/users/{pablo}/spaces/reassign con toUserId "marta"
  Entonces responde 403 cannot_take_ownership y nada cambia

Escenario: cuota de usuario
  Dado "marta" con "pablo" asignado y "ana" sin asignar
  Cuando llama a PUT /api/admin/users/{pablo}/quota y a PUT /api/admin/users/{ana}/quota
  Entonces la primera responde 204 y la segunda 403 user_not_manageable

Escenario: sesión no interactiva
  Dado un Token vigente de "marta"
  Cuando llama a POST /api/spaces
  Entonces responde 403 interactive_session_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `StorageAdministrationPolicy` con un fake de `IAdministrationScope` (tabla de verdad de las operaciones globales); manejador de `SpaceCreated` idempotente |
| Integración | Endpoints de Storage con PostgreSQL y asignaciones reales |

## Notas de diseño
- Con Q53, el Espacio personal de un usuario cuenta como asignado a los admins que tienen asignado a ese usuario (sin filas en `AdminAssignment`), así que pueden reasignarlo o eliminarlo cuando el usuario está desactivado: propuesta por defecto de [Q67](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), pendiente de confirmar. Para un admin, `CanManageUserAsync` sobre el origen implica que todos sus Espacios están en su alcance, así que la comprobación `space_not_manageable` de `ReassignUserSpaces` queda como defensa en profundidad (también frente a una carrera con un cambio de propietario). El Espacio personal de un admin tampoco se le asigna automáticamente (lo crea el sistema, no él): no puede cambiarse su propia cuota (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
