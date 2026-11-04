---
id: 0024
titulo: Gestionar Sesiones con refresh rotatorio, detección de reutilización y cierre de sesión
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0017]
depende_de: [0023]
estado: pendiente
---

## Contexto
Decisión del usuario: access token corto (~15 min), refresh de la PWA con caducidad deslizante (~30 días), rotación con detección de reutilización que invalida toda la familia. Ver [identity.md §6.5](../../docs/modules/identity.md#65-sesiones-y-refresh-rotatorio-con-detección-de-reutilización).

## Alcance
- Rotación en cada `grant_type=refresh_token` con renovación de la caducidad (`PwaRefreshLifetime`).
- `ValidateSessionAsync`: al refrescar y al validar access tokens aplica la tabla de §6.5 del módulo según el tipo de Sesión (`Pwa` y `OAuthClient`: usuario `Active` y `SecurityStamp` igual; `Device`: usuario `Active` y Dispositivo no revocado, sin stamp) y devuelve el rol actual del usuario; si falla, revoca la Sesión y responde `invalid_grant` / 401. El adaptador sustituye el claim `dc_role` del access token por el rol que devuelve `ValidateSessionAsync` antes de construir el principal de la petición. En este issue se prueba con Sesiones `Pwa`; el caso `Device` se prueba en 0029.
- `SessionQuery` admite filtrar por usuario, tipos, Dispositivo, cliente y **excluir una Sesión** (lo usa 0027).
- Detección de reutilización: un refresh token ya canjeado (fuera de la ventana de gracia de su tipo de Sesión) revoca la familia entera, incluidos los access tokens vigentes; `OnRefreshTokenReuseDetectedAsync` audita `identity.session.reuse_detected`.
- Ventana de gracia por tipo de Sesión (decisión del usuario en [Q33](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta): `RefreshReuseLeeway` = 0 s para `Pwa` y `OAuthClient` (los falsos positivos de varias pestañas los evita la PWA con Web Locks, 0035) y `DeviceRefreshReuseLeeway` (10 s) para `Device`. Este issue deja el mecanismo por tipo de Sesión en el adaptador y lo prueba con `Pwa`; el caso `Device` (gracia y cadena única) lo implementa y prueba 0034. **Una sola cadena** (revisión del PR #8, mecanismo: decisión del agente; lo implementa y lo prueba 0034): cada canje de un refresh ya canjeado dentro de la gracia se serializa por familia y marca como canjeados todos los refresh emitidos antes desde él; si alguno ya se había canjeado de verdad, es reutilización y se revoca la familia (identity.md §6.5).
- Implementación en el adaptador de `ListSessionsAsync`, `RevokeSessionAsync` y `RevokeSessionsAsync` de `IIdentityProvider`.
- Endpoints `GET /api/me/sessions`, `DELETE /api/me/sessions/{id}`, `POST /api/auth/logout` y `POST /connect/revoke`.
- Auditoría `identity.session.revoked`.

## Fuera de alcance
- Sesiones de Dispositivos (0028, 0029) y de clientes OAuth (0032), aunque usan el mismo mecanismo.
- Revocación en cascada al desactivar (0033).

## Criterios de aceptación
```gherkin
Escenario: refresh rotatorio
  Dado una Sesión Pwa con refresh token R1
  Cuando se canjea R1
  Entonces se obtiene un access token nuevo y un refresh token R2 distinto, con caducidad a 30 días desde ahora

Escenario: reutilización de un refresh token
  Dado una Sesión con R1 canjeado y R2 vigente
  Cuando alguien vuelve a presentar R1
  Entonces responde invalid_grant, R2 deja de funcionar, el access token vigente de la Sesión recibe 401 y se audita identity.session.reuse_detected

Escenario: sin gracia para una Sesión Pwa (Q33)
  Dado una Sesión Pwa con RefreshReuseLeeway = 0 s y R1 canjeado hace 1 s
  Cuando se vuelve a presentar R1
  Entonces se trata como reutilización: responde invalid_grant y se revoca la familia

Escenario: caducidad deslizante
  Dado una Sesión cuyo refresh no se usa durante más de PwaRefreshLifetime
  Cuando se presenta el refresh token
  Entonces responde invalid_grant

Escenario: cierre de sesión
  Dado una Sesión Pwa activa
  Cuando se llama a POST /api/auth/logout
  Entonces la Sesión queda revocada, su refresh token falla y su access token recibe 401

Escenario: revocar otra Sesión propia
  Dado un usuario con dos Sesiones Pwa
  Cuando desde una llama a DELETE /api/me/sessions/{id} de la otra
  Entonces la otra queda revocada y la actual sigue funcionando

Escenario: revocar todas las Sesiones Pwa salvo una
  Dado un usuario con tres Sesiones Pwa
  Cuando se llama a RevokeSessionsAsync con tipo Pwa excluyendo la segunda
  Entonces la primera y la tercera quedan revocadas y la segunda sigue funcionando

Escenario: revocar una Sesión ajena
  Dado un usuario y el id de una Sesión de otro usuario
  Cuando llama a DELETE /api/me/sessions/{id}
  Entonces responde 404 session_not_found y la Sesión ajena sigue activa

Escenario: SecurityStamp cambiado en una Sesión Pwa
  Dado una Sesión Pwa emitida antes de un cambio de SecurityStamp del usuario (fixture)
  Cuando se usa su access token o su refresh token
  Entonces responde 401 / invalid_grant y la Sesión queda revocada
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `ValidateSessionAsync` con fakes (estado, stamp) y auditoría de reutilización |
| Integración | Rotación, reutilización, caducidad (con `TimeProvider` falso), logout, revocación ajena, con PostgreSQL |

## Notas de diseño
- "Familia" = autorización de OpenIddict; la detección de reutilización se apoya en la revocación de la cadena de OpenIddict y se verifica en la suite de contrato (0034).
- Sin caducidad absoluta de la Sesión PWA en E1 (decisión local).
- Gracia por tipo de Sesión (Q33): si OpenIddict solo admite una gracia global, el adaptador la fija a 0 y aplica la de `Device` con su propio manejador del canje (las Sesiones `Device` son las del cliente `devicecloud-agent`); la suite de contrato (0034) comprueba ambos tipos. El mecanismo concreto se anota en el PR de implementación.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
