---
id: 0023
titulo: Iniciar sesión en la PWA con contraseña y Authorization Code + PKCE
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0018, ADR-0017]
depende_de: [0018, 0020, 0021, 0022]
estado: pendiente
---

## Contexto
ADR-0008: la PWA usa Authorization Code + PKCE. Este issue implementa el login con contraseña, el bloqueo tras 5 fallos y la emisión del código y de los tokens para el cliente `devicecloud-pwa`. Ver [identity.md §6.4](../../docs/modules/identity.md#64-login-de-la-pwa-authorization-code--pkce). La pantalla está en 0035.

## Alcance
- Caso de uso `AuthenticatePassword` (implementa `IIdentityGrantService.AuthenticatePasswordAsync`): búsqueda por nombre normalizado, verificación Argon2id (hash ficticio si no existe), bloqueo, estado, rehash si procede, auditoría.
- `POST /api/auth/login`: emite la cookie `__Host-dc.auth` (HttpOnly, Secure, SameSite=Strict, 10 min) si el login es correcto; `401 invalid_credentials` genérico en cualquier fallo; límite de peticiones.
- `/connect/authorize` en *passthrough*: sin cookie redirige a `/login?request=…`; con cookie construye el `SessionSubject` (Sesión `Pwa`) y emite el código.
- Canje del código en `/connect/token` con access token de `AccessTokenLifetime` y refresh token.
- `GET /api/me` y `GET /connect/userinfo`.
- Política de API `InteractiveSession` (`dc_kind = pwa`; si no, `403 interactive_session_required` a un Token o una Sesión `OAuthClient` y `403 session_kind_not_allowed` a una Sesión `Device`, y auditoría `identity.access.denied`), que reutilizan 0024 y siguientes. Las políticas de rol nacen en 0025.
- Auditoría: `identity.login.succeeded`, `identity.login.failed` (con motivo), `identity.user.locked`.
- **Política `InteractiveSession`** (regla D2 de la auditoría de coherencia del 2026-11-24, [authorization.md §15.1](../../docs/modules/authorization.md#151-error-por-tipo-de-sesión-d2)): exige `dc_kind = pwa`. Una Sesión `Device` recibe `403 session_kind_not_allowed`; un Token o una Sesión `OAuthClient`, `403 interactive_session_required`.

## Fuera de alcance
- Rotación, reutilización, listado y cierre de Sesiones (0024).
- Consentimiento de clientes de terceros (0032).
- Pantalla de login (0035).

## Criterios de aceptación
```gherkin
Escenario: login correcto con PKCE
  Dado un usuario Active "diego" con contraseña "caballo grapa batería"
  Cuando completa POST /api/auth/login, /connect/authorize con code_challenge S256 y /connect/token con el code_verifier
  Entonces recibe un access token de 15 minutos y un refresh token, y GET /api/me devuelve "diego"

Escenario: contraseña incorrecta
  Dado el usuario "diego"
  Cuando envía una contraseña incorrecta
  Entonces responde 401 invalid_credentials, aumenta su contador y se audita identity.login.failed con motivo bad_password

Escenario: bloqueo al quinto fallo
  Dado el usuario "diego" con 4 fallos
  Cuando envía otra contraseña incorrecta
  Entonces responde 401 invalid_credentials, se audita identity.user.locked y durante LockoutDuration incluso la contraseña correcta devuelve 401

Escenario: usuario inexistente, pendiente o desactivado
  Dado un nombre que no existe, un usuario PendingActivation o un usuario Deactivated (los dos últimos creados por fixture en BD)
  Cuando intenta iniciar sesión
  Entonces la respuesta es idéntica a la de contraseña incorrecta (código, cuerpo y orden de magnitud del tiempo)

Escenario: code_verifier incorrecto
  Dado un código de autorización válido
  Cuando se canjea con otro code_verifier
  Entonces /connect/token responde invalid_grant y el código queda inutilizado

Escenario: autorizar sin cookie
  Dado un navegador sin cookie de autorización
  Cuando abre /connect/authorize
  Entonces se redirige a /login conservando la solicitud

Escenario: sin credenciales por defecto
  Dado un servidor con el primer arranque completado por 0021
  Cuando se intenta iniciar sesión con combinaciones habituales (admin/admin, admin/password, root/root)
  Entonces todas responden 401 invalid_credentials

Escenario: principal no interactivo en un endpoint InteractiveSession
  Dado un endpoint de prueba protegido con InteractiveSession y access tokens con dc_kind "device", de un Token y de una Sesión OAuthClient emitidos por el harness de tests
  Cuando se llama al endpoint con cada uno
  Entonces el de dc_kind "device" recibe 403 session_kind_not_allowed, los otros dos 403 interactive_session_required, y se audita identity.access.denied

Escenario: abuso del login
  Dado más peticiones de las permitidas por minuto desde la misma dirección
  Cuando se envía otra a POST /api/auth/login
  Entonces responde 429 sin verificar la contraseña
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `AuthenticatePassword`: cada motivo de fallo, bloqueo, rehash, auditoría |
| Integración | Flujo completo con `WebApplicationFactory` y PostgreSQL: PKCE, verifier incorrecto, bloqueo, 429 |

## Notas de diseño
- La PWA se sirve en el mismo origen que la API: el Host sirve la salida de `ng build` ([Q30](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; issue 0035); la cookie no sirve para llamar a `/api`, solo para `/connect/authorize` y el consentimiento.
- El límite de peticiones por dirección usa la dirección que resuelve `ForwardedHeaders`: desactivado por defecto y, con el perfil `proxy`, activado solo para los proxies declarados en configuración ([Q35](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; issue 0012). El valor de 10 peticiones/min sigue siendo propuesta local.
- POST con cookie: SameSite=Strict + cabecera antiforgery.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
