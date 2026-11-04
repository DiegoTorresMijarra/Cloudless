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
En E2, `StorageAdministrationPolicy` deja al `admin` las operaciones globales sobre Espacios y usuarios cuyo propietario tiene rol `user` ([storage.md §5.1](../../docs/modules/storage.md#51-autorización-en-e2-provisional)). E3 la pasa a `IAdministrationScope`: el admin solo administra los Espacios y usuarios que tiene asignados; sus Espacios asignados incluyen, de forma dinámica, los Espacios cuyo propietario actual es un usuario asignado, también el personal ([Q53](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Eliminar o reasignar un Espacio personal lo hace solo el superadmin ([Q67](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta), y un admin no reasigna Espacios hacia un usuario que tiene asignado (revisión del PR #8, [ADR-0023](../../docs/adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md) regla 4). Un admin que crea un Espacio queda asignado a él (decisión del usuario en [Q52](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Ver [authorization.md §12.2](../../docs/modules/authorization.md#122-storage-issues-0081-y-0082).

## Alcance
- `StorageAdministrationPolicy` usa `IAdministrationScope`:
  - `CreateSpace`: superadmin; admin si el propietario es él mismo (permitido: crear no es un cambio de propietario) o un usuario asignado (`403 space_not_manageable`).
  - `SetSpaceQuota`: `CanAdministerSpaceAsync` (`403 space_not_manageable`).
  - `DeleteSpace`: `CanAdministerSpaceAsync`; un Espacio `Personal`, solo el superadmin (`403 space_not_manageable` para un admin, Q67).
  - `SetUserQuota` y `GetUserStorage`: `CanManageUserAsync` (`403 user_not_manageable`).
  - `ReassignUserSpaces`, coherente con `ChangeSpaceOwner`. Para un admin, en este orden (revisión del PR #8): (1) `CanManageUserAsync` sobre el origen (`403 user_not_manageable`); (2) reglas del destino: el propio admin → `403 cannot_take_ownership` (Q58), un usuario que tiene asignado → `403 owner_change_requires_superadmin`, otro usuario → `403 user_not_manageable`; (3) `CanAdministerSpaceAsync` sobre cada Espacio y Espacio personal en el origen → `403 space_not_manageable` (Q67); (4) después, las validaciones de E2 (`user_not_deactivated`, `target_not_active`, `same_user`). Así las reglas del destino van antes que `target_not_active` y el admin no puede enumerar usuarios. En la práctica, la reasignación la hace el superadmin.
  - **Escritura condicional** (revisión del PR #8): `DeleteSpace` y `ReassignUserSpaces` escriben con `WHERE OwnerUserId = @propietarioLeído` (o la versión del Espacio) y responden `409 space_owner_changed` si el propietario cambió entre la autorización y la transacción.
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

Escenario: reasignar hacia un usuario asignado exige al superadmin (blanqueo)
  Dado "marta" con los usuarios "pablo" (desactivado, sin Espacio personal) y "nuria" asignados
  Cuando "marta" llama a POST /api/admin/users/{pablo}/spaces/reassign con toUserId "nuria"
  Entonces responde 403 owner_change_requires_superadmin, se audita storage.access.denied y nada cambia; la misma llamada del superadmin responde 200

Escenario: el Espacio personal de un usuario asignado lo elimina solo el superadmin (Q67)
  Dado "marta" con el usuario desactivado "pablo" asignado
  Cuando "marta" llama a DELETE /api/spaces/{personal de pablo} con su nombre como confirmName
  Entonces responde 403 space_not_manageable aunque "marta" acceda a ese Espacio por Q53; la misma llamada del superadmin responde 202

Escenario: el propietario cambia entre la autorización y la eliminación
  Dado "marta" autorizada a eliminar "Viajes" porque su propietario "pablo" le está asignado
  Cuando el superadmin cambia el propietario de "Viajes" antes de que se confirme la transacción de DELETE /api/spaces/{viajes} (barrera en el test)
  Entonces la eliminación responde 409 space_owner_changed y "Viajes" no pasa a Deleting

Escenario: el admin crea un Espacio del que es propietario
  Dado "marta" con rol admin
  Cuando crea con POST /api/spaces el Espacio "Recetas" con propietario "marta"
  Entonces responde 201 y queda asignado a "marta" con origin created_by_admin

Escenario: un admin no puede enumerar usuarios con la reasignación
  Dado "marta" con el usuario desactivado "pablo" (con Espacio personal) asignado
  Cuando llama a POST /api/admin/users/{pablo}/spaces/reassign con un toUserId que no existe, o con el de un usuario desactivado no asignado
  Entonces ambas responden 403 user_not_manageable (no 404 ni 409 target_not_active, y antes que space_not_manageable) y nada cambia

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
- Con Q53, el Espacio personal de un usuario cuenta como asignado a los admins que tienen asignado a ese usuario (sin filas en `AdminAssignment`) para el acceso y la cuota, pero eliminarlo o reasignarlo lo hace solo el superadmin (Q67, resuelta). Para un admin, `CanManageUserAsync` sobre el origen implica que todos sus Espacios están en su alcance; la carrera con un cambio de propietario no la cubre esa comprobación, sino la escritura condicional (`409 space_owner_changed`; código: decisión local). El Espacio personal de un admin tampoco se le asigna automáticamente (lo crea el sistema, no él): no puede cambiarse su propia cuota (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
