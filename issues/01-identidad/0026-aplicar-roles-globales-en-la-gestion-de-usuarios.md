---
id: 0026
titulo: Aplicar los roles globales en el listado, la edición y el cambio de rol de usuarios
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0008]
depende_de: [0025]
estado: pendiente
---

## Contexto
ADR-0007 y el usuario fijan tres roles globales: `superadmin` (todo; crea admins), `admin` (gestiona lo asignado) y `user` (según ACL, E3). En E1 no existe `AdminAssignment` (E3), así que el alcance del `admin` es provisional ([Q19](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)): gestiona usuarios con rol `user` y no cambia roles. Ver [identity.md §2.3 y §5](../../docs/modules/identity.md#5-casos-de-uso).

## Alcance
- Casos de uso `ListUsers`, `GetUser`, `UpdateUserProfile` y `ChangeUserRole`.
- Endpoints `GET /api/admin/users`, `GET /api/admin/users/{id}`, `PATCH /api/admin/users/{id}` y `PUT /api/admin/users/{id}/role`.
- `ChangeUserRole` (solo `superadmin`): permite asignar `superadmin` (solo un superadmin promueve a otro: [Q20](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta), protege al último superadmin, impide cambiarse el propio rol, regenera `SecurityStamp` y revoca las Sesiones `Pwa` y `OAuthClient` del usuario (los Dispositivos y Tokens se mantienen: no comprueban el stamp y su rol efectivo se lee del usuario en cada petición; ver tabla de §6.5 del módulo). El caso Dispositivo/Token tras un cambio de rol se prueba en 0039.
- Publicación de `UserRoleChanged` y auditoría `identity.user.role_changed`.
- `UserDetail` incluye estado de bloqueo y recuento de Dispositivos y Tokens activos.

## Fuera de alcance
- Asignación de espacios y usuarios a admins, grupos (E3).
- Desactivación (0033), contraseñas y desbloqueo (0027).

## Criterios de aceptación
```gherkin
Escenario: el superadmin promueve a admin
  Dado el superadmin y el usuario "lucia" con rol user
  Cuando llama a PUT /api/admin/users/{lucia}/role con "admin"
  Entonces responde 204, "lucia" es admin, sus Sesiones Pwa quedan revocadas y se audita identity.user.role_changed

Escenario: un admin intenta cambiar un rol
  Dado un usuario con rol admin
  Cuando llama a PUT /api/admin/users/{id}/role
  Entonces responde 403 y se audita identity.access.denied

Escenario: un admin edita a un admin
  Dado un admin y otro usuario con rol admin
  Cuando llama a PATCH /api/admin/users/{otro}
  Entonces responde 403 user_not_manageable

Escenario: cambiarse el propio rol
  Dado un único superadmin Active
  Cuando intenta degradarse a sí mismo
  Entonces responde 409 cannot_change_own_role y sigue siendo superadmin

Escenario: invariante del último superadmin
  Dado cualquier secuencia de cambios de rol aceptados
  Cuando se evalúa el estado final
  Entonces siempre queda al menos un superadmin Active (test de propiedades sobre UserManagementPolicy; last_superadmin actúa como defensa aunque la regla anterior ya lo impida por esta vía)

Escenario: un user lista usuarios
  Dado un usuario con rol user
  Cuando llama a GET /api/admin/users
  Entonces responde 403

Escenario: el admin lista usuarios
  Dado un usuario con rol admin
  Cuando llama a GET /api/admin/users
  Entonces obtiene todos los usuarios con su rol y estado, sin datos de credenciales
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tabla de verdad actor × objetivo × operación (ya en 0016), ampliada con cambio de rol |
| Aplicación | Casos de uso con fakes: revocación de Sesiones vía `IIdentityProvider`, evento y auditoría |
| Integración | Endpoints con PostgreSQL: 403 por rol, 409 por último superadmin, revocación efectiva de la Sesión del promovido |

## Notas de diseño
- El rol efectivo lo devuelve `ValidateSessionAsync`/`ValidateToken` leyendo el usuario en cada petición (el claim `dc_role` es informativo), así que un cambio de rol no espera a que caduque ningún access token. Las Sesiones `Pwa` y `OAuthClient` además se invalidan por el nuevo `SecurityStamp`.
- Cuando E3 introduzca `AdminAssignment`, `UserManagementPolicy` añadirá la condición "asignado"; los contratos REST no cambian.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
