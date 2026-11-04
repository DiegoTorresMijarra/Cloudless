---
id: 0080
titulo: Restringir la gestión de usuarios de un admin a sus usuarios asignados
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0008]
depende_de: [0027, 0029, 0031, 0033, 0079]
estado: pendiente
---

## Contexto
En E1 un `admin` gestiona a todos los usuarios con rol `user` (propuesta provisional de [Q19](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). E3 lo restringe a los usuarios asignados **sin cambiar los contratos REST**, y con ello cierra Q19. Para que un admin pueda gestionar a los usuarios que crea, el usuario decidió en [Q52](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta) la asignación automática, auditada. Con [Q53](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta), esa asignación le da también acceso a los Espacios del usuario creado, empezando por su Espacio personal (0079, 0077). Ver [authorization.md §7.5 y §12.1](../../docs/modules/authorization.md#121-identity-issues-0080-y-0088).

## Alcance
- `UserManagementPolicy` (Identity) añade la condición «asignado» con `IAdministrationScope.CanManageUserAsync` para el actor `admin` en: `ReissueActivationInvitation`, `IssuePasswordReset`, `UnlockUser`, `GetUser`, `UpdateUserProfile`, `DeactivateUser`, `ReactivateUser`, `ListDevices` y `ListTokens` de otro usuario, `RevokeDevice` y `RevokeToken` ajenos. Sin asignación → `403 user_not_manageable`.
- `ListUsers` (`GET /api/admin/users`) para un admin devuelve solo sus usuarios asignados.
- Manejador de `UserCreated` en Authorization: si `CreatedBy` es un admin y el rol del nuevo usuario es `user`, crea `AdminAssignment(admin, User, nuevo)` con `Origin = CreatedByAdmin` y audita `authorization.admin_assignment.created` con `Details.origin = created_by_admin`. Idempotente.
- `Identity.Application` referencia `Authorization.Contracts` (actualizar el test de arquitectura).

## Fuera de alcance
- Cambiar las reglas de rol de E1 (un admin no gestiona admins, último superadmin) o los contratos REST. Operaciones de Storage sobre usuarios (cuota, reasignación): 0081.

## Criterios de aceptación
```gherkin
Escenario: el admin solo lista sus usuarios asignados
  Dado "marta" con rol admin y "pablo" asignado, y "ana" con rol user sin asignar
  Cuando "marta" llama a GET /api/admin/users
  Entonces la respuesta incluye a "pablo" y no a "ana"

Escenario: permiso denegado sobre un usuario no asignado
  Dado "marta" con rol admin y "ana" sin asignar
  Cuando "marta" llama a POST /api/admin/users/{ana}/password-reset
  Entonces responde 403 user_not_manageable y se audita identity.access.denied

Escenario: el admin gestiona a un usuario asignado
  Dado "marta" con "pablo" asignado
  Cuando llama a POST /api/admin/users/{pablo}/deactivate
  Entonces responde 204

Escenario: el admin gestiona al usuario que crea
  Dado "marta" con rol admin
  Cuando crea "nuria" con rol user con POST /api/admin/users y después llama a POST /api/admin/users/{nuria}/invitation
  Entonces la segunda llamada responde 201 y se auditó authorization.admin_assignment.created con origin created_by_admin

Escenario: Tokens y Dispositivos de un usuario no asignado
  Dado "marta" con rol admin y "ana" sin asignar
  Cuando llama a GET /api/devices?userId={ana} o a POST /api/tokens/{id}/revoke sobre un Token de "ana"
  Entonces ambas responden 403 user_not_manageable

Escenario: la asignación queda inerte si el usuario pasa a admin
  Dado "pablo" asignado a "marta" y promovido a admin por el superadmin
  Cuando "marta" llama a POST /api/admin/users/{pablo}/deactivate
  Entonces responde 403 user_not_manageable

Escenario: el superadmin no cambia
  Dado el superadmin
  Cuando llama a GET /api/admin/users
  Entonces obtiene todos los usuarios
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tabla de verdad de `UserManagementPolicy` de E1 ampliada con «asignado» (actor × objetivo × operación × asignación) |
| Aplicación | Cada caso de uso afectado con un fake de `IAdministrationScope`; manejador de `UserCreated` idempotente |
| Integración | Endpoints de E1 con PostgreSQL y asignaciones reales |
| Arquitectura | `Identity.Application` solo usa `Authorization.Contracts` de Authorization |

## Notas de diseño
- Los contratos REST no cambian: solo cambian los resultados para un admin (Q19). La pantalla de 0036 no necesita cambios: muestra lo que devuelve la API.
- Si el evento `UserCreated` se pierde, la asignación automática no se repara por reconciliación (podría deshacer una retirada deliberada); el superadmin asigna a mano (authorization.md §7.5).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
