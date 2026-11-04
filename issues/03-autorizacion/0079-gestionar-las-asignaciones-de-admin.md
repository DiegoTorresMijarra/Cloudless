---
id: 0079
titulo: Gestionar las asignaciones de Espacios y usuarios a los admin
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0002, ADR-0023]
depende_de: [0048, 0050, 0076]
estado: pendiente
---

## Contexto
ADR-0007: el `admin` tiene «todo sobre sus espacios y usuarios asignados». Decisión del usuario: `AdminAssignment(AdminUserId, SpaceId | UserId)` la gestiona **solo el superadmin**; un admin no se asigna nada a sí mismo ni crea otros admins. Este issue crea los casos de uso, la API y la fachada `IAdministrationScope` que usarán Identity (0080) y Storage (0081). Ver [authorization.md §7.5 y §10.3](../../docs/modules/authorization.md#75-asignaciones-de-admin).

## Alcance
- Casos de uso `AssignToAdmin`, `UnassignFromAdmin`, `ListAdminAssignments` y `ListAdminsOf`, con los errores `user_not_found`, `space_not_found`, `not_an_admin`, `target_not_assignable`, `space_deleting` y `assignment_not_found`. Existencia y rol de usuarios con `IIdentityQueries`; existencia y estado del Espacio con `IStorageQueries`.
- Endpoints (política `Superadmin` de E1): `GET /api/admin/admins/{adminId}/assignments`, `PUT` y `DELETE /api/admin/admins/{adminId}/assignments/spaces/{spaceId}`, `PUT` y `DELETE /api/admin/admins/{adminId}/assignments/users/{userId}`, `GET /api/admin/assignments?spaceId=|userId=`. Para el propio admin: `GET /api/me/assignments` (`403` si no es admin).
- Fachada `IAdministrationScope` en `Authorization.Contracts` (`CanAdministerSpaceAsync`, `CanManageUserAsync`, `GetScopeAsync`) con su implementación: exige sesión interactiva; `superadmin` siempre; `admin` solo con la asignación y con el rol actual del objetivo (`user`); una asignación inerte no cuenta.
- **Espacios asignados dinámicos** (decisión del usuario en [Q53](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; [ADR-0023](../../docs/adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md)): para un admin cuentan como asignados, además de los de `(admin, Espacio)`, los Espacios cuyo **propietario actual** es un usuario que tiene asignado (con rol `user`), incluido su Espacio personal. `CanAdministerSpaceAsync` lo comprueba con el propietario de `IStorageQueries.GetNodeLocationAsync` (raíz del Espacio) y `GetScopeAsync` calcula esos Espacios en cada llamada con la consulta nueva `IStorageQueries.ListSpaceIdsOwnedByAsync(ownerUserIds)` (aditiva en `Storage.Contracts`, **decisión local**). No se crean filas: retirar la asignación del usuario o cambiar el propietario quita el acceso sin limpieza.
- `GET /api/admin/admins/{adminId}/assignments` y `GET /api/me/assignments` listan también esos Espacios con `origin: "owner_assigned"` y `viaUserId` (authorization.md §10.3); `DELETE …/spaces/{spaceId}` sobre un Espacio que el admin sigue alcanzando por su propietario responde `409 space_reachable_via_user` con `viaUserId`, exista o no la asignación explícita, y no borra nada (decisión del usuario en la revisión del PR #8).
- `IAdministrationScope.CanAdministerSpaceAsync` exige sesión interactiva (`Pwa`); el alcance del admin nunca se aplica a sus Tokens, Sesiones `OAuthClient` ni Dispositivos (ADR-0023).
- Auditoría `authorization.admin_assignment.created` / `authorization.admin_assignment.removed` (`Details.origin = manual`) y `authorization.access.denied` en los `403`; evento `AdminAssignmentChanged`.

## Fuera de alcance
- Aplicar el alcance en Identity (0080) y Storage (0081). Asignación automática al crear usuarios (0080) o Espacios (0081). Limpieza por cambio de rol o por eliminación del Espacio (0091). Pantallas (0095).

## Criterios de aceptación
```gherkin
Escenario: el superadmin asigna un Espacio a un admin
  Dado el superadmin, "marta" con rol admin y el Espacio "Lucía"
  Cuando llama a PUT /api/admin/admins/{marta}/assignments/spaces/{lucía}
  Entonces responde 204, GET /api/admin/admins/{marta}/assignments lo incluye con origin manual y se audita authorization.admin_assignment.created

Escenario: asignar dos veces es idempotente
  Dado la asignación anterior
  Cuando el superadmin repite el PUT
  Entonces responde 204 y no se crea otra fila ni otra entrada de auditoría

Escenario: un admin intenta asignarse un Espacio
  Dado "marta" con rol admin
  Cuando llama a PUT /api/admin/admins/{marta}/assignments/spaces/{lucía}
  Entonces responde 403, se audita authorization.access.denied y no se crea nada

Escenario: el objetivo no es asignable
  Dado el superadmin, "pablo" con rol user y "jorge" con rol admin
  Cuando asigna a "pablo" como admin de un Espacio, o asigna a "jorge" como usuario de "marta"
  Entonces responde 409 not_an_admin y 409 target_not_assignable

Escenario: Espacio inexistente o en eliminación
  Dado el superadmin
  Cuando asigna a "marta" un Espacio que no existe o que está en Deleting
  Entonces responde 404 space_not_found o 409 space_deleting

Escenario: el admin consulta su alcance
  Dado "marta" con el Espacio "Lucía" y el usuario "pablo" asignados
  Cuando llama a GET /api/me/assignments
  Entonces obtiene ambos (más los Espacios de "pablo", escenario siguiente), y un usuario con rol user recibe 403 en la misma ruta

Escenario: los Espacios de un usuario asignado cuentan como asignados (Q53)
  Dado "marta" con el usuario "pablo" asignado, y "pablo" propietario de su Espacio personal y del Espacio "Viajes"
  Cuando "marta" llama a GET /api/me/assignments y Storage pregunta CanAdministerSpaceAsync por "Viajes"
  Entonces la lista incluye el Espacio personal de "pablo" y "Viajes" con origin owner_assigned y viaUserId = "pablo", y CanAdministerSpaceAsync devuelve true

Escenario: el alcance dinámico desaparece con la asignación (Q53)
  Dado lo anterior
  Cuando el superadmin quita la asignación de "pablo" a "marta"
  Entonces GET /api/me/assignments ya no incluye esos Espacios y CanAdministerSpaceAsync devuelve false para "Viajes", sin que se haya borrado ninguna asignación de Espacio

Escenario: un Espacio alcanzable por su propietario no se quita como asignación de Espacio
  Dado "Viajes" en el alcance de "marta" por su propietario "pablo", con y sin una asignación explícita de "Viajes" a "marta"
  Cuando el superadmin llama a DELETE /api/admin/admins/{marta}/assignments/spaces/{viajes}
  Entonces en ambos casos responde 409 space_reachable_via_user con viaUserId = "pablo", la asignación explícita (si existía) sigue en BD y "marta" conserva el acceso

Escenario: quitar la asignación explícita cuando ya no se alcanza por el propietario
  Dado "Lucía" asignado explícitamente a "marta" y cuya propietaria no está asignada a "marta"
  Cuando el superadmin llama a DELETE /api/admin/admins/{marta}/assignments/spaces/{lucía}
  Entonces responde 204 y se audita authorization.admin_assignment.removed

Escenario: quitar una asignación inexistente
  Dado el superadmin
  Cuando llama a DELETE /api/admin/admins/{marta}/assignments/users/{pablo} sin que exista
  Entonces responde 404 assignment_not_found

Escenario: un Token no gestiona asignaciones
  Dado un Token vigente del superadmin
  Cuando llama a PUT /api/admin/admins/{marta}/assignments/spaces/{lucía}
  Entonces responde 403 interactive_session_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes; tabla de verdad de `IAdministrationScope` (rol del actor × tipo de Sesión × asignación de Espacio o de usuario propietario × rol actual del objetivo) |
| Integración | Endpoints con PostgreSQL; idempotencia; asignación inerte tras cambiar el rol del objetivo en BD; `ListSpaceIdsOwnedByAsync` y alcance dinámico tras cambiar el propietario en BD |

## Notas de diseño
- `IAdministrationScope` no sustituye las reglas de rol de Identity (un admin no gestiona admins, último superadmin): las complementa (authorization.md §12.1).
- La asignación de un usuario **sí** da acceso a sus Espacios, de forma dinámica (Q53, resuelta; cambia lo especificado inicialmente en E3). Eso incluye administrarlos con `CanAdministerSpaceAsync`, salvo eliminar o reasignar el Espacio personal del usuario desactivado, que hace solo el superadmin ([Q67](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; lo aplica Storage en 0081). Límite conocido y aceptado: con el restablecimiento de contraseña de E1 el admin puede tomar la cuenta de un usuario asignado ([Q62](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta).
- `origin: "owner_assigned"` y `viaUserId`: decisiones locales. `409 space_reachable_via_user`: decisión del usuario.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
