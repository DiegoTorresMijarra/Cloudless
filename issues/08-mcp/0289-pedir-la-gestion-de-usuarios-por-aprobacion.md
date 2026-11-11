---
id: 0289
titulo: Pedir la gestión de usuarios por aprobación con la tool manage_user
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0024, ADR-0036, ADR-0023, ADR-0025]
depende_de: [0027, 0033, 0080, 0272, 0275]
estado: pendiente
---

## Contexto
ADR-0024: `manage_user` solo por aprobación. El dueño de la IA tiene que ser `admin` o `superadmin` y la ejecución sigue las reglas de E1 y E3 en su Sesión `Pwa`. Operaciones limitadas a `create` (rol `user`), `deactivate`, `reactivate`, `unlock` y `update_profile`; sin cambio de rol ni restablecimiento de contraseña ([Q111](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), propuesta aplicada y confirmada por el usuario el 2026-11-11). **Cambio de Q117** ([ADR-0037](../../docs/adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)): aprobar `identity.manage_user` exige reautenticación; la marca `RequiresReauthentication` y su comprobación las añade [0304](0304-exigir-la-reautenticacion-al-aprobar-operaciones-sensibles.md), sin cambiar los escenarios de este issue. Ver [mcp.md §4.5](../../docs/modules/mcp.md#45-solo-con-aprobación-fuera-de-banda).

## Alcance
- Operación aprobable `identity.manage_user` (`ApprovalOnly`): `PrepareAsync` exige rol `admin` o `superadmin` del dueño (`user_management_not_allowed`), valida la operación y los campos y **no** comprueba si el usuario existe; `ExecuteAsync` llama a `CreateUser`, `DeactivateUser`, `ReactivateUser`, `UnlockUser` o `UpdateUserProfile` con el aprobador (`UserManagementPolicy`, `IAdministrationScope`). El enlace de la Invitación de `create` solo en `ShownOnce`. Huella: (`userName`, estado y versión del usuario si existe).
- Tool `manage_user(operation, userName, displayName?)`.

## Fuera de alcance
- Cambio de rol, restablecimiento de contraseña y grupos (no se exponen en E8).

## Criterios de aceptación
```gherkin
Escenario: un admin desactiva a un usuario asignado
  Dado "admin1" con "pepe" asignado y un Token de IA de "admin1"
  Cuando pide manage_user deactivate de "pepe" y "admin1" lo aprueba
  Entonces "pepe" queda desactivado, la auditoría identity.user.deactivated tiene principal "admin1" y Details.approvalId

Escenario: crear un usuario
  Cuando pide manage_user create "nuevo" con displayName "Nuevo" y lo aprueba
  Entonces "nuevo" existe con rol user y el enlace de activación aparece solo en shownOnce

Escenario: un user no puede pedirlo
  Dado un Token de IA de "ana" (rol user)
  Cuando pide manage_user
  Entonces devuelve user_management_not_allowed y no se crea solicitud

Escenario: usuario no asignado
  Dado "admin1" sin asignación sobre "luis"
  Cuando su IA pide deactivate de "luis" y "admin1" lo aprueba
  Entonces termina failed con user_not_manageable

Escenario: no se revela si existe
  Cuando la IA de "admin1" pide unlock de "noexiste"
  Entonces recibe approval_required; al aprobar termina failed con user_not_found

Escenario: operación no admitida
  Cuando pide operation change_role
  Entonces devuelve isError true con code invalid_arguments y no se crea solicitud

Escenario: desactivarse a sí mismo
  Cuando la IA de "admin1" pide deactivate de "admin1" y lo aprueba
  Entonces termina failed con cannot_deactivate_self
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Preparación por rol, ejecución con cada operación y cada error de E1/E3 |
| Integración | Aprobación de extremo a extremo con PostgreSQL |

## Notas de diseño
- No usa MRTR: depende de 0272 y 0275, no de 0284 (N18). Necesita la ejecución de 0300 (excepción de orden, ver 0272).
- El `userName` y el `displayName` que escribe la IA van en `aiText`, no en el resumen (N5); a la IA, `user_not_found` le llega como `execution_failed`.
- El superadmin que aprueba usa su Sesión `Pwa` con sus reglas de siempre; ningún Token ni Sesión `OAuthClient` gestiona usuarios directamente.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
