---
id: 0027
titulo: Cambiar y restablecer contraseñas y desbloquear cuentas
epica: E1 Identidad
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0007]
depende_de: [0024, 0026]
estado: pendiente
---

## Contexto
Sin correo, un usuario que olvida su contraseña depende de un admin. Este issue añade el cambio de la propia contraseña, el restablecimiento por enlace (mismo mecanismo que la Invitación, `Purpose = PasswordReset`) y el desbloqueo manual. Ver [identity.md §5 y §6.3](../../docs/modules/identity.md#63-invitación-alta-de-usuario).

## Alcance
- `ChangeOwnPassword` (`POST /api/me/password`): exige la contraseña actual (un fallo cuenta para el bloqueo), aplica la política, regenera `SecurityStamp` y revoca las demás Sesiones `Pwa` del usuario (la actual se reemite).
- `IssuePasswordReset` (`POST /api/admin/users/{id}/password-reset`): enlace `{PublicUrl}/invitation#<token>` con `Purpose = PasswordReset`; al aceptarlo (0025) se revocan todas las Sesiones `Pwa` del usuario.
- `UnlockUser` (`POST /api/admin/users/{id}/unlock`).
- Auditoría `identity.password.changed`, `identity.password.reset_issued`, `identity.user.unlocked`.

## Fuera de alcance
- Recuperación sin admin (no hay correo). Segundo factor.

## Criterios de aceptación
```gherkin
Escenario: cambio de la propia contraseña
  Dado "lucia" con dos Sesiones Pwa
  Cuando desde una envía su contraseña actual y una nueva válida
  Entonces responde 204, la otra Sesión queda revocada, la actual sigue operativa y se audita identity.password.changed

Escenario: contraseña actual incorrecta
  Dado "lucia" con Sesión
  Cuando envía una contraseña actual incorrecta
  Entonces responde 400 invalid_current_password y su contador de fallos aumenta (cinco fallos la bloquean)

Escenario: restablecimiento por un admin
  Dado un admin y "lucia" (rol user, Active)
  Cuando el admin genera el enlace y "lucia" lo acepta con una contraseña nueva
  Entonces la contraseña antigua deja de valer y todas las Sesiones Pwa previas de "lucia" quedan revocadas

Escenario: un admin intenta restablecer a otro admin
  Dado un admin y un usuario objetivo con rol admin
  Cuando llama a POST /api/admin/users/{id}/password-reset
  Entonces responde 403 user_not_manageable y se audita identity.access.denied

Escenario: desbloqueo
  Dado "lucia" bloqueada
  Cuando un admin llama a POST /api/admin/users/{lucia}/unlock
  Entonces "lucia" puede iniciar sesión de inmediato y su contador vuelve a 0

Escenario: un user intenta desbloquear
  Dado un usuario con rol user
  Cuando llama a POST /api/admin/users/{id}/unlock
  Entonces responde 403
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: revocaciones pedidas a `IIdentityProvider`, bloqueo por contraseña actual errónea, auditoría |
| Integración | Endpoints con PostgreSQL y efecto real sobre las Sesiones |

## Notas de diseño
- Cambiar la contraseña no revoca Dispositivos ni Tokens: son credenciales independientes (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
