---
id: 0025
titulo: Dar de alta usuarios con un enlace de invitación de un solo uso
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0007]
depende_de: [0023]
estado: pendiente
---

## Contexto
Decisión del usuario: sin registro público; solo el admin o el superadmin crean usuarios y entregan un enlace de invitación de un solo uso para fijar la contraseña. No hay correo (requisitos), así que el enlace se muestra al admin. Ver [identity.md §6.3](../../docs/modules/identity.md#63-invitación-alta-de-usuario).

## Alcance
- Casos de uso `CreateUser`, `ReissueActivationInvitation`, `InspectInvitation` y `AcceptInvitation`.
- `POST /api/admin/users` (respuesta con `invitationUrl` y `expiresAt` una sola vez) y `POST /api/admin/users/{id}/invitation`.
- `POST /api/invitations/inspect` y `POST /api/invitations/accept` (anónimos, con límite de peticiones).
- Enlace `{PublicUrl}/invitation#<token>` (`{PublicUrl}` = primera entrada de `PublicUrls`, la canónica): token de 256 bits en el fragmento; se guarda solo su SHA-256; caduca en `InvitationLifetime`.
- Reglas de rol de la creación según `UserManagementPolicy`: `superadmin` crea cualquier rol; `admin` solo `user`.
- Auditoría `identity.user.created`, `identity.invitation.issued`, `identity.invitation.accepted`.
- Políticas de autorización de la API: reutiliza `InteractiveSession` (`dc_kind = pwa`), que nace en 0023, y crea `AdminOrAbove` y `Superadmin`, reutilizables por el resto de E1; todas responden `403` + `identity.access.denied` al fallar. Los issues 0028 y 0030 comprueban que Dispositivos y Tokens reales también son rechazados.

## Fuera de alcance
- Cambio de rol, edición y listado (0026). Restablecimiento de contraseña (0027). Pantallas (0035, 0036).

## Criterios de aceptación
```gherkin
Escenario: alta por el superadmin
  Dado el superadmin con Sesión interactiva
  Cuando crea el usuario "lucia" con rol user
  Entonces responde 201 con un invitationUrl, "lucia" queda PendingActivation y no puede iniciar sesión

Escenario: aceptar la invitación
  Dado el enlace de invitación vigente de "lucia"
  Cuando llama a POST /api/invitations/accept con una contraseña válida
  Entonces "lucia" queda Active, puede iniciar sesión y se audita identity.invitation.accepted

Escenario: enlace usado dos veces
  Dado un enlace ya aceptado
  Cuando se vuelve a usar en inspect o accept
  Entonces responde 404 invitation_invalid

Escenario: enlace caducado o regenerado
  Dado un enlace con más de InvitationLifetime o sustituido por uno nuevo
  Cuando se usa
  Entonces responde 404 invitation_invalid, igual que para un token inventado

Escenario: un admin intenta crear un admin
  Dado un usuario con rol admin
  Cuando crea un usuario con rol admin o superadmin
  Entonces responde 403 role_not_assignable y se audita identity.access.denied

Escenario: un user intenta crear usuarios
  Dado un usuario con rol user
  Cuando llama a POST /api/admin/users
  Entonces responde 403 y se audita identity.access.denied

Escenario: un principal no interactivo intenta crear usuarios
  Dado un access token de un superadmin con dc_kind de Token o de Sesión OAuthClient (emitido por el harness de tests; una Sesión Device recibiría session_kind_not_allowed, regla D2)
  Cuando llama a POST /api/admin/users
  Entonces responde 403 interactive_session_required

Escenario: nombre ya usado
  Dado un usuario "lucia"
  Cuando se crea otro "Lucia"
  Entonces responde 409 username_taken
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: reglas de rol, consumo único, caducidad, auditoría |
| Integración | Alta, inspección y aceptación por HTTP con PostgreSQL; ningún log ni entrada de auditoría contiene el token |

## Notas de diseño
- Token en el fragmento y endpoints POST para que no aparezca en logs, historial del servidor ni `Referer` (decisión local).
- Al regenerar, la Invitación anterior queda `InvalidatedAt`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
