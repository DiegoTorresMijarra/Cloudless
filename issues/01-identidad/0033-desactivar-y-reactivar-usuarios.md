---
id: 0033
titulo: Desactivar y reactivar usuarios revocando sus Sesiones, Dispositivos y Tokens
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0008]
depende_de: [0026, 0029, 0031]
estado: pendiente
---

## Contexto
Decisión del usuario: la baja desactiva sin borrar; se revocan sesiones, Dispositivos y Tokens; sus datos y Versiones se conservan; la reasignación de propiedad se especifica con E2. En el MVP no hay borrado definitivo de usuarios ([Q42](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). Ver [identity.md §6.9](../../docs/modules/identity.md#69-desactivación-de-usuario).

## Alcance
- `DeactivateUser` (`POST /api/admin/users/{id}/deactivate`): reglas de `UserManagementPolicy` (no al último superadmin, no a uno mismo, `admin` solo sobre `user`).
- En una transacción del módulo: `Status = Deactivated`, nuevo `SecurityStamp`, Tokens y Dispositivos revocados, Invitaciones y Códigos de vinculación invalidados.
- Después: `IIdentityProvider.RevokeSessionsAsync(usuario)` para todas sus Sesiones (`Pwa`, `Device`, `OAuthClient`). Si falla, la comprobación del estado del usuario (0024, todas las Sesiones y Tokens) impide operar igualmente. No depende de 0032: la revocación por usuario abarca cualquier tipo de Sesión; el caso concreto de una Sesión `OAuthClient` se prueba en 0039.
- `ReactivateUser` (`POST /api/admin/users/{id}/reactivate`): `Active` si tenía contraseña, `PendingActivation` si no; Dispositivos y Tokens siguen revocados.
- Eventos `UserDeactivated` y `UserReactivated`; auditoría `identity.user.deactivated` e `identity.user.reactivated`.

## Fuera de alcance
- Reasignación de los Espacios del usuario (E2, 0069). Borrado definitivo de usuarios (fuera del MVP, [Q42](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). Cancelación de Ejecuciones en curso (E4). Pantalla (0036).

## Criterios de aceptación
```gherkin
Escenario: desactivar un usuario
  Dado "lucia" con una Sesión Pwa, un Dispositivo y un Token
  Cuando el superadmin la desactiva
  Entonces todas sus credenciales reciben 401 / invalid_grant, no puede iniciar sesión, su Dispositivo y su Token aparecen revocados y se audita identity.user.deactivated

Escenario: los datos se conservan
  Dado "lucia" desactivada
  Cuando se consulta su usuario
  Entonces sigue existiendo con estado Deactivated y no se ha borrado ninguna fila asociada

Escenario: fallo del proveedor al revocar Sesiones
  Dado un IIdentityProvider que falla al revocar
  Cuando se desactiva a "lucia"
  Entonces la desactivación se confirma, se registra el error y cualquier access token o refresh token previo de "lucia" es rechazado por la validación de estado

Escenario: desactivarse a uno mismo
  Dado un admin
  Cuando intenta desactivarse
  Entonces responde 409 cannot_deactivate_self

Escenario: un admin desactiva a un admin
  Dado un admin y otro usuario admin
  Cuando intenta desactivarlo
  Entonces responde 403 user_not_manageable y se audita identity.access.denied

Escenario: un user intenta desactivar
  Dado un usuario con rol user
  Cuando llama a POST /api/admin/users/{id}/deactivate
  Entonces responde 403

Escenario: reactivar
  Dado "lucia" desactivada que tenía contraseña
  Cuando un admin la reactiva
  Entonces puede iniciar sesión con su contraseña, pero su Dispositivo y su Token siguen revocados
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: orden de operaciones, fallo de `IIdentityProvider`, evento y auditoría |
| Integración | Cascada completa con PostgreSQL y el adaptador OpenIddict: cada tipo de credencial rechazada tras la baja |

## Notas de diseño
- La revocación de Sesiones va fuera de la transacción del módulo porque las Sesiones son del adaptador; la comprobación del estado del usuario cubre la ventana intermedia (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
